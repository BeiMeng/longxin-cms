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
using SSCMS.Core.StlParser.Attributes;
using SSCMS.Models;
using SSCMS.Services;

namespace SSCMS.Core.StlParser.StlElement
{
    [StlElement(Title = "龙鑫站点页面", Description = "使用原生内容记录生成龙鑫站点页面")]
    public static class StlLongxin
    {
        public const string ElementName = "stl:longxin";

        public static string SetPageTitle(string html, string title)
        {
            return new Regex(@"<title>.*?</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                .Replace(html, _ => "<title>" + WebUtility.HtmlEncode(title) + "</title>", 1);
        }

        public static void ExpandMediaPaths(Content content, string siteUrl)
        {
            foreach (var pair in content.ToDictionary().ToArray())
            {
                var isMedia = pair.Key.StartsWith("ImageUrl", StringComparison.OrdinalIgnoreCase) ||
                    pair.Key.StartsWith("Media", StringComparison.OrdinalIgnoreCase) ||
                    pair.Key.StartsWith("LinkUrl", StringComparison.OrdinalIgnoreCase) ||
                    pair.Key.Equals("Body", StringComparison.OrdinalIgnoreCase) ||
                    pair.Key.Equals("LongxinDetail", StringComparison.OrdinalIgnoreCase);
                if (isMedia && pair.Value is string value && value.Contains("@/", StringComparison.Ordinal))
                    content.Set(pair.Key, value.Replace("@/", siteUrl.TrimEnd('/') + "/", StringComparison.Ordinal));
            }
        }

        public static string RenderRecord(Content record)
        {
            if (record == null || !record.Checked) return string.Empty;
            var html = Regex.Replace(record.Body ?? string.Empty, @"\{\{lx:(\w+)\}\}", match =>
            {
                var field = match.Groups[1].Value;
                var value = record.Get<bool>("LongxinProduct") && field.StartsWith("ImageUrl")
                    ? record.ImageUrl : record.Get<string>(field) ?? string.Empty;
                return WebUtility.HtmlEncode(value);
            });
            if (record.Get<bool>("LongxinProduct") && record.ImageUrl != record.Get<string>("LongxinOriginalImage"))
                html = Regex.Replace(html, "\\s(?:data-srcset|srcset)=[\"'][^\"']*[\"']", string.Empty);
            if (!string.IsNullOrWhiteSpace(record.Get<string>("LongxinDetail")))
            {
                var document = new HtmlDocument();
                document.LoadHtml(html);
                foreach (var link in document.DocumentNode.Descendants("a"))
                {
                    if (link.Attributes["data-lx-incomplete"] != null ||
                        link.GetAttributeValue("href", "").EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    {
                        link.SetAttributeValue("href", "longxin-" + record.Id + ".html");
                        link.Attributes.Remove("aria-disabled");
                        link.Attributes.Remove("data-lx-incomplete");
                    }
                }
                html = document.DocumentNode.OuterHtml;
            }
            return html;
        }

        public static async Task<object> ParseAsync(IParseManager manager)
        {
            var page = manager.ContextInfo.Attributes["page"];
            if (string.IsNullOrEmpty(page) || Path.GetFileName(page) != page ||
                !page.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("页面名称无效");

            var site = manager.PageInfo.Site;
            if (site.Get<bool>("LongxinBusinessOnly")) return await LongxinBusinessRenderer.RenderAsync(manager, page);
            var root = await manager.PathManager.GetSitePathAsync(site, "include", "longxin");
            var path = Path.Combine(root, "pages", page);
            var html = await File.ReadAllTextAsync(path);
            html = Regex.Replace(html, @"@@INCLUDE:([\w-]+\.html)@@", match =>
                File.ReadAllText(Path.Combine(root, "includes", match.Groups[1].Value)));
            var repository = await manager.DatabaseManager.ContentRepository.GetRepositoryAsync(site.TableName);
            var contents = await repository.GetAllAsync(Q.Where(nameof(Content.SiteId), site.Id)
                .Where(nameof(Content.Checked), true));
            var siteUrl = (await manager.PathManager.GetSiteUrlAsync(site, true)).TrimEnd('/') + "/";
            foreach (var content in contents)
            {
                // 后台上传和富文本保存使用 @/ 虚拟站点路径，发布时统一展开。
                ExpandMediaPaths(content, siteUrl);
            }
            var byKey = contents.Where(x => !string.IsNullOrEmpty(x.Source))
                .GroupBy(x => x.Source).ToDictionary(x => x.Key, x => x.First());
            var channels = await manager.DatabaseManager.ChannelRepository.GetChannelsAsync(site.Id);
            html = Regex.Replace(html, @"@@LIST:([\w-]+)@@", match =>
            {
                var channel = channels.FirstOrDefault(x => x.IndexName == "lx-" + match.Groups[1].Value);
                if (channel == null) return string.Empty;
                var items = contents.Where(x => x.ChannelId == channel.Id).OrderByDescending(x => x.Taxis).ToList();
                var fallback = items.FirstOrDefault(x => !string.IsNullOrEmpty(x.Body))?.Body;
                return string.Concat(items.Select(x => {
                    if (string.IsNullOrEmpty(x.Body)) x.Body = fallback;
                    return RenderRecord(x);
                }));
            });
            html = Regex.Replace(html, @"@@LX:([\w-]+)@@", match =>
                byKey.TryGetValue(match.Groups[1].Value, out var record) ? RenderRecord(record) : string.Empty);
            if (byKey.TryGetValue("seo-" + Path.GetFileNameWithoutExtension(page), out var seo))
            {
                html = SetPageTitle(html, seo.Title);
                html = Regex.Replace(html, "<meta[^>]+name=[\"'](?:description|keywords)[\"'][^>]*>", string.Empty,
                    RegexOptions.IgnoreCase);
                html = html.Replace("</head>", "<meta name=\"description\" content=\"" + WebUtility.HtmlEncode(seo.Summary) +
                    "\"><meta name=\"keywords\" content=\"" + WebUtility.HtmlEncode(seo.Get<string>("LongxinKeywords")) + "\"></head>");
            }
            if (manager.ContextInfo.Attributes["detail"] == "true")
            {
                var content = await manager.GetContentAsync();
                ExpandMediaPaths(content, siteUrl);
                var document = new HtmlDocument();
                document.LoadHtml(html);
                var main = document.DocumentNode.SelectSingleNode("//main");
                main.InnerHtml = "<article class=\"longxin-detail-article\"><h1>" + WebUtility.HtmlEncode(content.Title) +
                    "</h1>" + (!content.Get<bool>("LongxinProduct") || string.IsNullOrEmpty(content.ImageUrl) ? "" : "<img alt=\"\" src=\"" + WebUtility.HtmlEncode(content.ImageUrl) + "\">") +
                    "<div class=\"post-content\">" + content.Get<string>("LongxinDetail") +
                    "</div><a class=\"bricks-button\" href=\"contact.html\">Request a quote</a></article>";
                document.DocumentNode.SelectSingleNode("//title").InnerHtml = WebUtility.HtmlEncode(content.Title) + " | LONX Laser";
                var body = document.DocumentNode.SelectSingleNode("//body");
                body.SetAttributeValue("class", body.GetAttributeValue("class", "") + " longxin-detail");
                html = document.DocumentNode.OuterHtml;
            }

            // 发布时重建索引，前台筛选无需访问数据库或旧站接口。
            var blogChannel = channels.FirstOrDefault(x => x.IndexName == "lx-blog-catalog");
            var blogs = contents.Where(x => x.ChannelId == blogChannel?.Id)
                .OrderByDescending(x => x.Taxis).Select(x => new
                {
                    title = x.Title, image = x.ImageUrl,
                    href = string.IsNullOrWhiteSpace(x.Get<string>("LongxinDetail")) ? x.LinkUrl : "longxin-" + x.Id + ".html",
                    tags = (x.Get<string>("LongxinTags") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
                });
            var data = JsonConvert.SerializeObject(new { siteId = site.Id, blogs },
                new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeHtml });
            html = html.Replace("</head>", "<script id=\"longxin-data\" type=\"application/json\">" + data + "</script></head>");
            return html;
        }
    }
}
