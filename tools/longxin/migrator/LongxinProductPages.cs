using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using SSCMS.Models;

namespace Longxin.Migration
{
    public static class LongxinProductPages
    {
        public static string ProductUrl(Content item)
        {
            if (LongxinBusiness.HasDetail(item)) return LongxinBusiness.DetailUrl(item);
            var category = LongxinProductMenu.Categories.FirstOrDefault(x =>
                x.Key == item.Get<string>("LongxinCategory"));
            return category.Page == null ? "" : $"{category.Page}#lx-model-{item.Id}";
        }

        private const string All = "product.html";

        // 仅替换原站的产品列表，保留页面横幅、下载、应用案例和询价表单。
        public static string PrepareCatalog(string html, string page, ILookup<string, Content> groups)
        {
            var category = LongxinProductMenu.Categories.FirstOrDefault(x => x.Page == page);
            if (page != All && category.Key == null) return html;
            var doc = new HtmlDocument();
            doc.LoadHtml(html);
            var node = category.Key switch
            {
                "sheet" => doc.GetElementbyId("brxe-jhxhnx"),
                "tube" => doc.GetElementbyId("brxe-sdpqto")?.Elements("div").FirstOrDefault(),
                "combined" or "profile" or "welding" => doc.GetElementbyId("products"),
                _ => doc.DocumentNode.Descendants("section").FirstOrDefault(x => x.HasClass("product-archieve-section"))
            };
            if (node?.EndNode == null)
                throw new InvalidDataException($"未找到产品列表区域：{page}");
            var end = node.EndNode.StreamPosition + node.Name.Length + 3;
            html = html.Remove(node.StreamPosition, end - node.StreamPosition)
                .Insert(node.StreamPosition, RenderCatalog(page, groups));
            return Regex.Replace(html, @"@@NEWPRODUCTS:(\w+)@@", "").Replace("</head>", ListStyles + "</head>");
        }

        private static string Encode(string text) => WebUtility.HtmlEncode(text ?? "");

        private static string Picture(Content product, bool lazy)
        {
            if (string.IsNullOrWhiteSpace(product.ImageUrl)) return "";
            var loading = lazy ? " loading=\"lazy\"" : "";
            return $"<img{loading} src=\"{Encode(product.ImageUrl)}\" alt=\"{Encode(product.Title)}\">";
        }

        private static string Ranges(Content item) => string.Join(" · ", new[] {
            item.Get<string>("LongxinRange"), item.Get<string>("LongxinRange2")
        }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(Encode));

        private static string RenderCatalog(string page, ILookup<string, Content> groups)
        {
            var html = new StringBuilder("<section id=\"products\" class=\"lx-catalog\">");
            html.Append("<nav aria-label=\"Product categories\">");
            void Link(string url, string text)
            {
                var active = url == page ? " aria-current=\"page\"" : "";
                html.Append($"<a href=\"{url}#products\"{active}>{text}</a>");
            }
            Link(All, "All products");
            foreach (var category in LongxinProductMenu.Categories)
                Link(category.Page, category.Key switch
                {
                    "sheet" => "Sheet metal",
                    "tube" => "Tube",
                    "profile" => "Profile",
                    "combined" => "Sheet and tube",
                    "welding" => "Handheld welding",
                    _ => category.Label
                });
            html.Append("</nav>");
            foreach (var (key, label, url) in LongxinProductMenu.Categories)
            {
                if (page != All && page != url) continue;
                html.Append($"<h2>{label}</h2>");
                if (!groups.Contains(key))
                {
                    html.Append("<p>No models are currently listed in this category.</p>");
                    continue;
                }
                html.Append("<div class=\"lx-grid\">");
                foreach (var item in groups[key])
                {
                    var target = ProductUrl(item);
                    html.Append($"<article id=\"lx-model-{item.Id}\" class=\"lx-card\">")
                        .Append($"<a href=\"{target}\">")
                        .Append(string.IsNullOrWhiteSpace(item.ImageUrl) ? "" : $"<figure>{Picture(item, true)}</figure>")
                        .Append($"<h3>{Encode(item.Title)}</h3>");
                    if (!string.IsNullOrWhiteSpace(item.SubTitle)) html.Append($"<p>{Encode(item.SubTitle)}</p>");
                    var range = Ranges(item);
                    if (range.Length > 0) html.Append($"<p>{range}</p>");
                    if (string.IsNullOrWhiteSpace(item.SubTitle) && !string.IsNullOrWhiteSpace(item.Summary))
                        html.Append($"<p>{Encode(item.Summary)}</p>");
                    html.Append("</a><div class=\"lx-actions\">");
                    if (LongxinBusiness.HasDetail(item))
                        html.Append($"<a href=\"{target}\">View details</a>");
                    html.Append(Quote(item)).Append("</div></article>");
                }
                html.Append("</div>");
            }
            return html.Append("</section>").ToString();
        }

        private const string ListStyles = """
            <style>
            .lx-catalog{width:min(1260px,88%);margin:0 auto;padding:40px 0 72px;scroll-margin-top:80px}
            .lx-catalog nav{display:flex;flex-wrap:wrap;gap:10px 26px;border-bottom:1px solid #dce2e9}
            .lx-catalog nav a{font-weight:500;font-size:16px;color:#435467;padding:10px 0;border-bottom:3px solid transparent}
            .lx-catalog nav a:is(:hover,[aria-current]){color:#0057bf;border-color:currentColor}
            .lx-catalog h2{font-size:clamp(24px,2.6vw,38px);margin:40px 0 24px;line-height:1.2}
            .lx-grid{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:36px 26px}
            .lx-grid .lx-card{display:flex;flex-direction:column;color:#132436;scroll-margin-top:100px;overflow-wrap:anywhere}
            .lx-card>a{color:inherit;flex:1}
            .lx-actions{display:flex;gap:18px;margin-top:12px;color:#0057bf;font-size:15px;font-weight:600}
            .lx-actions a:hover{text-decoration:underline}
            .lx-card figure{display:grid;place-items:center;aspect-ratio:4/3;background:#f3f6f9;margin:0;overflow:hidden}
            .lx-card img{width:100%;height:100%;min-height:0;object-fit:contain;mix-blend-mode:multiply}
            .lx-card h3{margin:16px 0 6px;font-size:23px;line-height:1.3;color:inherit}
            .lx-card p{font-size:15px;line-height:1.5;color:#54667a;margin:3px 0}
            .lx-card:is(:hover,:target,:focus-within) h3{color:#0057bf}
            .lx-card:is(:target,:focus-within) figure{outline:2px solid #0057bf}
            @media(max-width:960px){.lx-grid{grid-template-columns:repeat(2,minmax(0,1fr))}}
            @media(max-width:600px){.lx-grid{grid-template-columns:1fr}.lx-catalog nav{gap:2px 16px}}
            </style>
            """;

        private static string Quote(Content item) =>
            $"<a class=\"lx-quote\" href=\"contact.html?product={item.Id}#fluentform_3\">Request a quote</a>";

        private const string ContactScript = """
            <style>#fluentform_3{scroll-margin-top:100px}</style>
            <script>
            (() => {
              const id = new URLSearchParams(location.search).get('product');
              if (!id || !/^\d+$/.test(id)) return;
              const model = document.querySelector('[data-model-id="' + id + '"] .alpha-mega__name');
              const form = document.querySelector('main #fluentform_3');
              if (!model || !form) return;
              form.dataset.product = model.textContent.trim();
              const field = form.querySelector('textarea[name="message"]');
              if (field && !field.value) field.value = 'Please send me a quote for ' + form.dataset.product + '.';
            })();
            </script>
            """;

        public static string Render(string html, string filePath, ILookup<string, Content> groups)
        {
            var file = Path.GetFileName(filePath);
            if (file == "contact.html") return html.Replace("</body>", ContactScript + "</body>");
            const string article = "<article class=\"longxin-detail-article\">";
            var start = html.IndexOf(article, StringComparison.Ordinal);
            if (start < 0) return html;
            var product = groups.SelectMany(x => x).FirstOrDefault(x => LongxinBusiness.HasDetail(x) &&
                (LongxinBusiness.DetailUrl(x) == file || x.Get<string>("LongxinDetailFile") == file));
            if (product == null) return html;
            var body = html.IndexOf("<div class=\"post-content\">", start, StringComparison.Ordinal);
            if (body < 0) return html;

            var category = LongxinProductMenu.Categories.FirstOrDefault(x =>
                x.Key == product.Get<string>("LongxinCategory"));
            var hero = new StringBuilder("<nav class=\"lx-trail\" aria-label=\"Breadcrumb\">")
                .Append("<a href=\"product.html#products\">Products</a>");
            if (category.Key != null)
                hero.Append($" / <a href=\"{category.Page}#lx-model-{product.Id}\">{category.Label}</a>");
            hero.Append("</nav><div class=\"lx-intro\">")
                .Append(Picture(product, false)).Append($"<div><h1>{Encode(product.Title)}</h1>");
            if (!string.IsNullOrWhiteSpace(product.SubTitle))
                hero.Append($"<h2>{Encode(product.SubTitle)}</h2>");
            if (!string.IsNullOrWhiteSpace(product.Summary))
                hero.Append($"<p>{Encode(product.Summary)}</p>");
            var ranges = Ranges(product);
            if (ranges.Length > 0) hero.Append($"<p>{ranges}</p>");
            hero.Append(Quote(product)).Append("</div></div>");

            // 正文、视频播放器及附件下载链接保留 SSCMS 的原生输出。
            start += article.Length;
            return html.Remove(start, body - start).Insert(start, hero.ToString())
                .Replace("<a href=\"contact.html\">Request a quote</a></article>", Quote(product) + "</article>")
                .Replace("</head>", DetailStyles + "</head>");
        }

        private const string DetailStyles = """
            <style>
            .lx-trail{color:#526379;font-size:15px;margin-bottom:30px}
            .lx-trail a:hover{text-decoration:underline}
            .lx-intro{display:grid;grid-template-columns:55% 1fr;gap:5%;align-items:center;margin-bottom:64px}
            .lx-intro>img{width:100%;max-height:460px;object-fit:contain;background:#f3f6f9}
            .lx-intro>div:only-child{grid-column:1/-1}
            .lx-intro h1{font-size:clamp(34px,4.4vw,62px);line-height:1.13;color:#132436}
            .lx-intro h2{font-size:clamp(20px,2vw,28px);line-height:1.28;margin-top:16px}
            .lx-intro p{margin:18px 0;color:#465971;line-height:1.6}
            .longxin-detail-article a.lx-quote{display:inline-block;color:#fff;background:#0057bf;
              margin-top:20px;padding:12px 26px;border-radius:32px;font-weight:600}
            .longxin-detail-article a.lx-quote:hover{background:#003d86}
            @media(max-width:760px){.lx-intro{grid-template-columns:1fr;gap:24px;margin-bottom:40px}}
            </style>
            """;
    }
}
