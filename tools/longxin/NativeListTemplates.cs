using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Newtonsoft.Json.Linq;
using SSCMS.Core.Utils;

namespace Longxin.Migration
{
    public static partial class NativeListTemplates
    {
        private static readonly string[] StaticPages =
        {
            "index.html", "3d-tube-laser-cutting-machine.html", "about-us.html", "contact.html",
            "distributor.html", "faq.html", "industry-sheet-metal-laser.html",
            "industry-tube-laser-furniture.html", "industry-tube-laser.html", "industry.html",
            "oem-odm.html", "privacy-policy.html", "reference-6860776e5611.html", "samples.html",
            "service.html", "terms-and-conditions.html"
        };

        public static readonly string[] Pages =
            new[] { "news.html", "customer-cases.html", "download-center.html", "blog.html", "product.html" }
                .Concat(LongxinProductMenu.Categories.Select(c => c.Page)).Concat(StaticPages).ToArray();

        // 只识别旧模板以便转换，不再向运行站点写入旧标签。
        public static string Legacy(string page) => $"<stl:longxin page=\"{page}\"></stl:longxin>";

        public static string DetailSource(JObject manifest, string file)
        {
            var source = (string)manifest["details"]?[file];
            var match = Regex.Match(source ?? "", @"^business-(product|news|blog|case)-[a-f0-9]{16}\z");
            if (!match.Success || manifest["records"] is not JArray records ||
                records.Count(r => (string)r["key"] == source) != 1 ||
                !records.Any(r => (string)r["key"] == source && (string)r["kind"] == match.Groups[1].Value))
                throw new ArgumentException($"详情页面 {file} 缺少唯一且有效的业务来源绑定");
            return source;
        }

        private const string Metalex = "business-news-d97976eeab6bcec6";

        private static string Fragment(string name)
        {
            using var stream = typeof(NativeListTemplates).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"缺少列表模板 {name}");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        public static async Task<string> LoadAsync(string root, string page)
        {
            var dir = Path.Combine(root, "include", "longxin-business");
            var shell = await File.ReadAllTextAsync(Path.Combine(dir, "pages", page));
            var model = JObject.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "business.json")));
            return Build(page, shell, (JObject)model["slots"]);
        }

        private static string Sources(string[] keys) => "('" + string.Join("','", keys) + "')";

        public static string Build(string page, string shell, JObject slots)
        {
            if (!shell.Contains("</head>") || shell.Contains("longxin-data"))
                throw new InvalidOperationException($"请核对 {page} 的站点标识");
            shell = shell.Replace("</head>",
                """<script id="longxin-data" type="application/json">{"siteId":{Stl.SiteId}}</script></head>""");
            if (IsCatalog(page)) return Catalog(shell, page, slots);
            if (StaticPages.Contains(page))
                return Recommendations(page == "index.html" ? HomeLinks(shell) : shell, slots);

            var matches = Regex.Matches(shell, @"@@BUSINESS:([\w-]+)@@");
            var kind = page switch
            {
                "news.html" => "news",
                "customer-cases.html" => "case",
                "download-center.html" => "download",
                "blog.html" => "blog",
                _ => throw new ArgumentException("不支持的列表页", nameof(page))
            };
            var expected = kind is "news" or "download" ? 2 : 1;
            if (matches.Count != expected || matches.Select(m => m.Value).Distinct().Count() != expected)
                throw new InvalidOperationException($"请核对 {page} 列表区域和站点标识");

            JObject Group(int index)
            {
                var slot = slots?[matches[index].Groups[1].Value] as JObject;
                if (slot == null || (string)slot["page"] != page || (string)slot["kind"] != kind ||
                    (string)slot["mode"] != "list" || slot["keys"] is not JArray)
                    throw new InvalidOperationException($"无法识别 {page} 列表分组");
                return slot;
            }

            string[] Keys(int index)
            {
                var keys = Group(index)["keys"].Values<string>().ToArray();
                if (keys.Length == 0 || keys.Distinct().Count() != keys.Length ||
                    keys.Any(k => k == null || !Regex.IsMatch(k, @"\Abusiness-" + kind + "-[a-f0-9]{16}\\z")))
                    throw new InvalidOperationException($"请核对 {page} 的来源标识");
                return keys;
            }

            if (kind == "download")
            {
                foreach (var i in new[] { 0, 1 })
                {
                    var category = (string)Group(i)["category"];
                    if (category is not ("sheet" or "catalog") ||
                        (i == 1 && category == (string)Group(0)["category"]))
                        throw new InvalidOperationException("下载分组无效");
                    shell = shell.Replace(matches[i].Value,
                        Fragment("download-card.html").Replace("__CATEGORY__", category));
                }
                return LongxinPublishing.FixLinks(shell, page,
                    new System.Collections.Generic.Dictionary<string, SSCMS.Models.Content>());
            }

            if (kind == "blog")
            {
                Group(0);
                var cardHtml = Fragment("blog-card.html").Replace("__COVER__", LongxinBusiness.BlogCover(""));
                return shell.Replace(matches[0].Value, cardHtml + Fragment("blog-data.html"));
            }

            if (kind == "case")
            {
                var keys = Keys(0);
                var variants = Group(0)["variants"];
                string Cards(string[] group, string filter)
                {
                    var flags = new System.Text.StringBuilder();
                    foreach (var key in group)
                    {
                        var doc = new HtmlDocument();
                        doc.LoadHtml((string)variants?[key]?["html"] ?? "");
                        var flag = doc.DocumentNode.Descendants("img").FirstOrDefault(n => n.HasClass("country-flag"));
                        if (flag == null) continue;
                        var path = flag.GetAttributeValue("src", "");
                        if (!Regex.IsMatch(path, @"\Asg-assets/sg-images/[a-z0-9-]+\.svg\z"))
                            throw new InvalidOperationException("请核对案例国旗路径");
                        flags.Append(Fragment("case-flag.html").Replace("__SOURCE__", key).Replace("__FLAG__", path));
                    }
                    return Fragment("case-card.html").Replace("__FLAGS__", flags.ToString())
                        .Replace("__FILTER__", filter);
                }

                // 韩国案例迁移自推荐区，原始排序值比首条更高，保留它在后半组的首位。
                var boundary = Array.IndexOf(keys, "business-case-b1de452502c6125f");
                var groups = boundary > 0 ? new[] { keys[..boundary], keys[boundary..] } : new[] { keys };
                var original = string.Concat(groups.Select(g => Cards(g, "Source IN " + Sources(g))));
                var added = Cards(Array.Empty<string>(), "(Source IS NULL OR Source NOT IN " + Sources(keys) + ")");
                return shell.Replace(matches[0].Value, original + added);
            }

            var featured = Keys(0);
            var ordinary = Keys(1);
            var all = featured.Concat(ordinary).ToArray();
            if (featured.Length != 2 || all.Distinct().Count() != all.Length)
                throw new InvalidOperationException("新闻来源无效或重复");

            var top = Fragment("news-featured.html");
            var card = Fragment("news-card.html");
            string List(string[] keys, string fragment) => keys.Length == 0 ? "" :
                fragment.Replace("__FILTER__", "Source IN " + Sources(keys));

            // 原站的首页独有新闻补入普通列表末尾，新稿在迁移记录之后按原生排序展示。
            var main = List(ordinary.Where(x => x != Metalex).ToArray(), card)
                + List(ordinary.Where(x => x == Metalex).ToArray(), card)
                + card.Replace("__FILTER__", "(Source IS NULL OR Source NOT IN " + Sources(all) + ")");
            return shell.Replace(matches[0].Value, List(featured, top))
                .Replace(matches[1].Value, main);
        }
    }
}
