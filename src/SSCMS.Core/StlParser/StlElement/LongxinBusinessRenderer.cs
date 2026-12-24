using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Datory;
using HtmlAgilityPack;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSCMS.Core.Utils;
using SSCMS.Models;
using SSCMS.Services;

namespace SSCMS.Core.StlParser.StlElement
{
    public static class LongxinBusinessRenderer
    {
        public static async Task<string> RenderAsync(IParseManager manager, string page)
        {
            var site = manager.PageInfo.Site;
            var root = await manager.PathManager.GetSitePathAsync(site, "include", "longxin-business");
            var model = JObject.Parse(await File.ReadAllTextAsync(Path.Combine(root, "business.json")));
            var channels = await manager.DatabaseManager.ChannelRepository.GetChannelsAsync(site.Id);
            var kinds = channels.Where(x => !string.IsNullOrEmpty(LongxinBusiness.Kind(x))).ToDictionary(x => x.Id, LongxinBusiness.Kind);
            var repo = await manager.DatabaseManager.ContentRepository.GetRepositoryAsync(site.TableName);
            var storedRecords = await repo.GetAllAsync(Q.Where(nameof(Content.SiteId), site.Id).Where(nameof(Content.Checked), true));
            var records = new List<Content>();
            foreach (var content in storedRecords)
            {
                var channel = channels.First(x => x.Id == content.ChannelId);
                records.Add(await manager.PathManager.DecodeContentAsync(site, channel, content));
            }
            var byKey = records.Where(x => !string.IsNullOrEmpty(x.Source)).GroupBy(x => x.Source).ToDictionary(x => x.Key, x => x.First());
            var html = await File.ReadAllTextAsync(Path.Combine(root, "pages", page));
            var importedKeys = ((JObject)model["baseline"]).Properties().Select(x => x.Name).ToHashSet();
            var productCategory = new Dictionary<string, string> {
                ["tube-metal-laser-cutting-machine.html"] = "tube",
                ["sheet-metal-laser-cutting-machine.html"] = "sheet",
                ["sheet-and-tube-laser-cutting-machine.html"] = "combined",
                ["handheld-laser-welding-machine.html"] = "welding",
                ["category-tube-metal-laser-cutting-machine-profile-laser-cutting-machines.html"] = "profile"
            };
            html = Regex.Replace(html, @"@@BUSINESS:([\w-]+)@@", match => {
                var slot = (JObject)model["slots"][match.Groups[1].Value];
                if ((string)slot["mode"] == "entry")
                {
                    if (!byKey.TryGetValue((string)slot["key"], out var item)) return "";
                    if ((string)slot["kind"] == "product" && productCategory.TryGetValue(page, out var expected) &&
                        item.Get<string>("LongxinCategory") != (string)slot["baseline"]["LongxinCategory"] &&
                        item.Get<string>("LongxinCategory") != expected) return "";
                    return LongxinBusiness.RenderSlot(slot, item);
                }
                var keys = slot["keys"].ToObject<List<string>>();
                var items = keys.Where(byKey.ContainsKey).Select(x => byKey[x]).ToList();
                if ((bool?)slot["primary"] == true)
                {
                    var kind = (string)slot["kind"];
                    var category = (string)slot["category"];
                    var added = records.Where(x => kinds.TryGetValue(x.ChannelId, out var current) && current == kind &&
                        (string.IsNullOrEmpty(category) || x.Get<string>("LongxinCategory") == category) && !items.Any(y => y.Id == x.Id) &&
                        LongxinBusiness.ShouldAppendToPrimaryList(x, importedKeys));
                    // 原站推荐区的独立内容保持原展示位置，只有后台新增内容自动进入主列表。
                    // 同页其他独立列表（如置顶新闻）不重复追加。
                    var otherKeys = model["slots"].Children<JProperty>().Select(x => (JObject)x.Value)
                        .Where(x => (string)x["page"] == page && (string)x["kind"] == kind && (string)x["mode"] == "list" &&
                            !ReferenceEquals(x, slot) && ((JArray)x["keys"]).Count < keys.Count)
                        .SelectMany(x => x["keys"].Values<string>()).ToHashSet();
                    items.AddRange(added.Where(x => string.IsNullOrEmpty(x.Source) || !otherKeys.Contains(x.Source)).OrderByDescending(x => x.Taxis));
                }
                return string.Concat(items.Select(x => LongxinBusiness.RenderSlot(slot, x)));
            });
            html = Regex.Replace(html, @"@@BODY:([\w-]+)@@", match =>
                byKey.TryGetValue(match.Groups[1].Value, out var item) ? item.Body ?? "" : "");
            var originalDetailKey = (string)model["details"]?[page];
            if (!string.IsNullOrEmpty(originalDetailKey) && byKey.TryGetValue(originalDetailKey, out var originalDetail))
            {
                var doc = new HtmlDocument(); doc.LoadHtml(html);
                var heading = doc.DocumentNode.SelectSingleNode("//main//h1");
                var subtitle = originalDetail.Get<string>("SubTitle");
                if (heading != null) heading.InnerHtml = WebUtility.HtmlEncode(string.IsNullOrEmpty(subtitle) ? originalDetail.Title : subtitle);
                html = StlLongxin.SetPageTitle(doc.DocumentNode.OuterHtml, originalDetail.Title + " | LONX Laser");
            }
            html = Regex.Replace(html, @"@@NEWPRODUCTS:(\w+)@@", match => {
                var baseline = (JObject)model["baseline"];
                var category = match.Groups[1].Value;
                var cards = string.Concat(records.Where(x => kinds.TryGetValue(x.ChannelId, out var kind) && kind == "product" &&
                    (category == "all" || x.Get<string>("LongxinCategory") == category) &&
                    (string.IsNullOrEmpty(x.Source) || baseline[x.Source] == null ||
                        category != "all" && (string)baseline[x.Source]["LongxinCategory"] != x.Get<string>("LongxinCategory")))
                    .Select(x => "<li class=\"splide__slide product-card-slide\"><div class=\"slider-product-card\"><img src=\"" + WebUtility.HtmlEncode(x.ImageUrl) +
                        "\" alt=\"\"><h4>" + WebUtility.HtmlEncode(x.Title) + "</h4><p>" + WebUtility.HtmlEncode(x.Summary) + "</p>" +
                        (LongxinBusiness.HasDetail(x) ? "<a href=\"" + LongxinBusiness.DetailUrl(x) + "\">View Details</a>" : "") + "</div></li>"));
                return string.IsNullOrEmpty(cards) || category == "tube" ? cards : "<section class=\"longxin-product-section\"><ul class=\"longxin-product-grid\">" + cards + "</ul></section>";
            });
            // 内容模板使用同一套固定外壳，详情由一条业务记录的正文提供。
            if (manager.ContextInfo.Attributes["detail"] == "true")
            {
                var content = await manager.GetContentAsync();
                var channel = channels.First(x => x.Id == content.ChannelId);
                content = await manager.PathManager.DecodeContentAsync(site, channel, content);
                var doc = new HtmlDocument(); doc.LoadHtml(html);
                doc.DocumentNode.SelectSingleNode("//main").InnerHtml = "<article class=\"longxin-detail-article\"><h1>" + WebUtility.HtmlEncode(content.Title) +
                    "</h1>" + (LongxinBusiness.Kind(channel) != "product" || string.IsNullOrEmpty(content.ImageUrl) ? "" : "<img src=\"" + WebUtility.HtmlEncode(content.ImageUrl) + "\" alt=\"\">") +
                    "<div class=\"post-content\">" + content.Body + "</div>" +
                    (string.IsNullOrEmpty(content.VideoUrl) ? "" : "<video controls preload=\"metadata\" src=\"" + WebUtility.HtmlEncode(content.VideoUrl) + "\"></video>") +
                    (string.IsNullOrEmpty(content.FileUrl) ? "" : "<p><a href=\"" + WebUtility.HtmlEncode(content.FileUrl) + "\">Download product information</a></p>") +
                    "<a href=\"contact.html\">Request a quote</a></article>";
                var body = doc.DocumentNode.SelectSingleNode("//body"); body.SetAttributeValue("class", body.GetAttributeValue("class", "") + " longxin-detail");
                html = StlLongxin.SetPageTitle(doc.DocumentNode.OuterHtml, content.Title + " | LONX Laser");
            }
            var blogs = records.Where(x => kinds.TryGetValue(x.ChannelId, out var kind) && kind == "blog").OrderByDescending(x => x.Taxis)
                .Select(x => new { title = x.Title, image = x.ImageUrl, href = LongxinBusiness.DetailUrl(x),
                    tags = (x.Get<string>("LongxinTags") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries) });
            var data = JsonConvert.SerializeObject(new { siteId = site.Id, blogs }, new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeHtml });
            return html.Replace("</head>", "<script id=\"longxin-data\" type=\"application/json\">" + data + "</script></head>");
        }
    }
}
