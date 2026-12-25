using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Longxin.Migration
{
    public static class NativeNewsTemplate
    {
        public const string Legacy = "<stl:longxin page=\"news.html\"></stl:longxin>";
        private const string Metalex = "business-news-d97976eeab6bcec6";

        private static string Fragment(string name)
        {
            using var stream = typeof(NativeNewsTemplate).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"缺少新闻模板 {name}");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        public static async Task<string> LoadAsync(string root)
        {
            var dir = Path.Combine(root, "include", "longxin-business");
            var shell = await File.ReadAllTextAsync(Path.Combine(dir, "pages", "news.html"));
            var model = JObject.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "business.json")));
            return Build(shell, (JObject)model["slots"]);
        }

        public static string Build(string shell, JObject slots)
        {
            var matches = Regex.Matches(shell, @"@@BUSINESS:([\w-]+)@@");
            if (matches.Count != 2 || !shell.Contains("</head>") || shell.Contains("longxin-data"))
                throw new InvalidOperationException("新闻页外壳已定制，请核对列表区域和站点标识");

            string[] Keys(int index)
            {
                var slot = slots[matches[index].Groups[1].Value];
                if ((string)slot?["page"] != "news.html" || (string)slot["kind"] != "news" ||
                    (string)slot["mode"] != "list" || slot["keys"] is not JArray keys)
                    throw new InvalidOperationException("无法识别新闻列表分组");
                return keys.Values<string>().ToArray();
            }

            var featured = Keys(0);
            var ordinary = Keys(1);
            var all = featured.Concat(ordinary).ToArray();
            if (featured.Length != 2 || ordinary.Length == 0 || all.Distinct().Count() != all.Length ||
                all.Any(key => key == null || !Regex.IsMatch(key, @"\Abusiness-news-[a-f0-9]{16}\z")))
                throw new InvalidOperationException("新闻来源无效或重复");

            static string Sources(string[] keys) => "('" + string.Join("','", keys) + "')";
            var top = Fragment("news-featured.html");
            var card = Fragment("news-card.html");
            string List(string[] keys, string fragment) => keys.Length == 0 ? "" :
                fragment.Replace("__FILTER__", "Source IN " + Sources(keys));

            // 原站的首页独有新闻补入普通列表末尾，新稿在迁移记录之后按原生排序展示。
            var main = List(ordinary.Where(x => x != Metalex).ToArray(), card)
                + List(ordinary.Where(x => x == Metalex).ToArray(), card)
                + card.Replace("__FILTER__", "(Source IS NULL OR Source NOT IN " + Sources(all) + ")");
            return shell.Replace(matches[0].Value, List(featured, top))
                .Replace(matches[1].Value, main)
                .Replace("</head>", """<script id="longxin-data" type="application/json">{"siteId":{Stl.SiteId}}</script></head>""");
        }
    }
}
