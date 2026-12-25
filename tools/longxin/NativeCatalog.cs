using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Newtonsoft.Json.Linq;
using SSCMS.Core.Utils;
using SSCMS.Models;

namespace Longxin.Migration
{
    public static partial class NativeListTemplates
    {
        public static bool IsCatalog(string page) => page == "product.html" ||
            LongxinProductMenu.Categories.Any(c => c.Page == page);

        public const string MenuFile = "include/longxin-business/product-menu.html";
        private const string Menu = "<stl:include file=\"@/" + MenuFile + "\"></stl:include>";

        public static string MenuPanels()
        {
            var panel = Fragment("menu-panel.html").Replace("__ITEM__", Fragment("menu-item.html"));
            return string.Concat(LongxinProductMenu.Categories.Select(c => panel
                .Replace("__CATEGORY__", c.Key).Replace("__PAGE__", c.Page)));
        }

        public static string DynamicMenu(string html, string page)
        {
            if (page != "detail.html" && (!StaticPages.Contains(page) ||
                page is "index.html" or "about-us.html" or "3d-tube-laser-cutting-machine.html"
                    or "reference-6860776e5611.html")) return html;

            const string marker = "id=\"lx-source\"";
            if (html.Contains(marker) && html.Contains("<stl:dynamic") && html.Contains(Menu))
                return html;

            // 只处理标准页头，避免误改正文中的包含标签或手工定制的导航。
            var start = html.IndexOf("<header", StringComparison.OrdinalIgnoreCase);
            var end = html.IndexOf("</header>", StringComparison.OrdinalIgnoreCase);
            var body = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end <= start || body <= end ||
                html[start..end].Split(Menu).Length != 3 || html.Contains(marker))
                throw new InvalidDataException($"请核对动态菜单模板 {page} 的页头和公共包含");

            const string fallback = """<a class="lx-fallback" href="product.html">All Products</a>""";
            const string noScript = """<noscript><a href="product.html">All Products</a></noscript>""";
            var header = html[start..end].Replace(Menu, fallback);
            var footer = Fragment("dynamic-menu.html").Replace("__MENU__", Menu);
            html = html.Insert(body, footer).Insert(end + "</header>".Length, noScript)
                .Remove(start, end - start).Insert(start, header);

            if (page == "contact.html")
            {
                // 等待两套菜单就绪后再预填。保留已输入的留言，不触发表单提交。
                var quote = Fragment("contact-quote.html").Trim().ReplaceLineEndings("\n");
                if (!html.Contains(quote)) quote = quote.ReplaceLineEndings("\r\n");
                if (!html.Contains(quote))
                    throw new InvalidDataException("请核对联系页的自定义询价预填脚本");
                var delayed = quote.Replace("(() => {", "document.addEventListener('lx-products', () => {")
                    .Replace("})();", "}, {once: true});");
                html = html.Replace(quote, delayed);
            }
            return html;
        }

        public static void RequireNative(string html, string page)
        {
            if (Regex.IsMatch(html, @"</?stl:longxin\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new InvalidDataException($"请先核对旧版自定义模板 {page}，仍含 stl:longxin");
        }

        public static string Layout(string html, string page)
        {
            RequireNative(html, page);
            if (html.Contains(Menu)) return html;

            html = LongxinPublishing.ContactLinks(html);
            // 仅在迁移时提取分类导航和样式，后续页面生成直接解析公共包含文件。
            html = LongxinProductMenu.Render(html, "", Array.Empty<Content>());
            var start = html.IndexOf("<header", StringComparison.OrdinalIgnoreCase);
            var end = html.IndexOf("</header>", StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end <= start) return html;
            var doc = new HtmlDocument();
            doc.LoadHtml(html.Substring(start, end + 9 - start));
            var panels = doc.DocumentNode.Descendants().Where(n => n.HasClass("alpha-mega__panels"))
                .OrderByDescending(n => n.InnerStartIndex).ToList();
            foreach (var node in panels)
            {
                html = html.Remove(start + node.InnerStartIndex, node.EndNode.StreamPosition - node.InnerStartIndex)
                    .Insert(start + node.InnerStartIndex, Menu);
            }
            if (page == "contact.html")
                html = html.Replace("</body>", Fragment("contact-quote.html") + "</body>");

            const string article = "<article class=\"longxin-detail-article\">";
            var intro = html.IndexOf(article, StringComparison.Ordinal);
            if (intro < 0) return html;
            intro += article.Length;
            var body = html.IndexOf("<div class=\"post-content\">", intro, StringComparison.Ordinal);
            if (body < 0) throw new InvalidDataException($"详情模板未找到正文 {page}");
            var trail = Fragment("product-trail.html");
            var links = string.Concat(LongxinProductMenu.Categories.Select(c => trail
                .Replace("__CATEGORY__", c.Key).Replace("__PAGE__", c.Page).Replace("__LABEL__", c.Label)));
            var hero = Fragment("product-intro.html").Replace("__BREADCRUMBS__", links);
            const string product = "<stl:if type=\"ChannelIndex\" value=\"lx-business-product\"><stl:yes>";
            const string endIf = "</stl:no></stl:if>";
            const string quote = "<a href=\"contact.html\">Request a quote</a>";
            var button = "<a class=\"lx-quote\" href=\"contact.html?product={Content.Id}#fluentform_3\">Request a quote</a>";
            var original = html.Substring(intro, body - intro);
            return html.Remove(intro, body - intro)
                .Insert(intro, product + hero + "</stl:yes><stl:no>" + original + endIf)
                .Replace(quote + "</article>", product + button + "</stl:yes><stl:no>" + quote + endIf + "</article>")
                .Replace("</head>", Fragment("product-detail-style.html") + "</head>");
        }

        private static string Catalog(string shell, string page, JObject slots)
        {
            // 迁移时沿用原有列表区域定位、导航与样式，实际型号由原生模板读取。
            var empty = Array.Empty<Content>().ToLookup(_ => string.Empty);
            shell = LongxinProductPages.PrepareCatalog(shell, page, empty);
            const string placeholder = "<p>No models are currently listed in this category.</p>";
            var card = Fragment("product-card.html")
                .Replace("__DESCRIPTION__", Fragment("product-description.html"));
            foreach (var (key, label, url) in LongxinProductMenu.Categories)
            {
                if (page != "product.html" && url != page) continue;
                var heading = $"<h2>{label}</h2>";
                if (!shell.Contains(heading + placeholder))
                    throw new InvalidDataException($"未找到分类区域 {key}");
                var list = card.Replace("__CATEGORY__", key).Replace("__PAGE__", url);
                shell = shell.Replace(heading + placeholder,
                    heading + "<div class=\"lx-grid\">" + list + "</div>");
            }
            shell = shell.Replace("</head>",
                "<style>.lx-grid:not(:has(.lx-card))::before{content:\"No models are currently listed in this category.\"}</style></head>");
            if (LongxinProductMenu.Categories.Any(c => c.Page == page && c.Key == "profile"))
                shell = ProfileLinks(shell);
            return Recommendations(shell, slots);
        }

        private static string ProfileLinks(string html)
        {
            var doc = new HtmlDocument();
            doc.LoadHtml(html);
            var links = doc.DocumentNode.Descendants("main").SelectMany(m => m.Descendants("a"))
                .Where(n => n.HasClass("product-card-hover")).OrderByDescending(n => n.StreamPosition);
            foreach (var link in links)
            {
                var key = LongxinBusiness.Normalize(link.InnerText) switch
                {
                    "bevellasertubecuttingmachines" => "business-product-6f23dbeb6c0dd1d7",
                    "dualchucktubelasercuttingmachines" => "business-product-7833ba908e969a1e",
                    "multifunctionallaserpipecuttingmachines" => "business-product-56a006b2a588ee04",
                    _ => null
                };
                if (key == null) continue;
                var original = html.Substring(link.StreamPosition,
                    link.EndNode.StreamPosition + 4 - link.StreamPosition);
                string Link(string href) => Regex.Replace(original, "href=\"[^\"]+\"", $"href=\"{href}\"");
                var card = ProductSwitch(Link);
                html = html.Remove(link.StreamPosition, original.Length)
                    .Insert(link.StreamPosition, Bound("product", key, card));
            }
            return html;
        }

        private static string ProductSwitch(Func<string, string> link)
        {
            var categories = string.Concat(LongxinProductMenu.Categories.Select(c =>
                $"<stl:if type=\"LongxinCategory\" value=\"{c.Key}\"><stl:yes>" +
                link(c.Page + "#lx-model-{Content.Id}") + "</stl:yes></stl:if>"));
            return "<stl:if type=\"Body\"><stl:yes>" + link("longxin-{Content.Id}.html") +
                "</stl:yes><stl:no>" + categories + "</stl:no></stl:if>";
        }

        private static string Bound(string kind, string source, string content)
        {
            if (kind is not ("news" or "case" or "blog" or "product") ||
                !Regex.IsMatch(source, @"\Abusiness-" + kind + "-[a-f0-9]{16}\\z"))
                throw new InvalidDataException("推荐来源无效");
            return $"<stl:contents channelIndex=\"lx-business-{kind}\" where=\"Source = '{source}'\" totalNum=\"1\">" +
                content + "</stl:contents>";
        }

        private static string WithUrl(HtmlNode link, string href)
        {
            var copy = link.CloneNode(true);
            copy.Attributes.Remove("data-lx-incomplete");
            copy.Attributes.Remove("aria-disabled");
            copy.RemoveClass("js-open-quote-popup");
            copy.SetAttributeValue("href", href);
            return copy.OuterHtml;
        }

        private static string HomeLinks(string shell)
        {
            var doc = new HtmlDocument();
            doc.LoadHtml(shell);
            var main = doc.DocumentNode.Descendants("main").First();
            var edits = new List<(int Start, int Length, string Html)>();
            void Replace(HtmlNode node, string html) =>
                edits.Add((node.StreamPosition, node.EndNode.StreamPosition + node.Name.Length + 3 - node.StreamPosition, html));

            foreach (var slide in main.Descendants("div").Where(x => x.HasClass("slide-promo")))
            {
                var primary = slide.Descendants("a").FirstOrDefault(x => x.HasClass("cta-button"));
                if (primary == null) continue;
                if (primary.GetAttributeValue("href", "") == LongxinPublishing.MetalexPage)
                {
                    var banner = slide.OuterHtml.Replace(primary.OuterHtml,
                        WithUrl(primary, "longxin-{Content.Id}.html"));
                    Replace(slide, Bound("news", Metalex, "<stl:if type=\"Body\"><stl:yes>" +
                        banner + "</stl:yes></stl:if>"));
                }
                else if (slide.InnerText.Contains("MACTECH"))
                {
                    var card = main.Descendants("a").FirstOrDefault(x =>
                        x.HasClass("news-card") && x.InnerText.Contains("MACTECH"));
                    if (card == null) continue;
                    edits.Add((card.InnerStartIndex - 1, 0, " id=\"lx-mactech\""));
                    Replace(primary, WithUrl(primary, "#lx-mactech"));
                    shell = shell.Replace("</body>", Fragment("home-event.html") + "</body>");
                }
                else
                {
                    var source = slide.InnerText.Contains("K19") ? "business-product-b7841c75db806172" :
                        slide.InnerText.Contains("H100") ? "business-product-c38648ce5d775f29" : null;
                    if (source == null) continue;
                    var more = slide.Descendants("a").First(n => n.HasClass("cta-button--secondary"));
                    var banner = slide.OuterHtml.Replace(primary.OuterHtml,
                        WithUrl(primary, "contact.html?product={Content.Id}#fluentform_3"))
                        .Replace(more.OuterHtml, ProductSwitch(href => WithUrl(more, href)));
                    Replace(slide, Bound("product", source, banner));
                }
            }
            foreach (var link in main.Descendants("a").Where(n => n.HasClass("home-product-block")
                         && n.Attributes["href"] == null))
            {
                var label = LongxinBusiness.Normalize(link.InnerText);
                if (label.StartsWith("multifunctionallasertube"))
                    Replace(link, Bound("product", "business-product-56a006b2a588ee04",
                        ProductSwitch(href => WithUrl(link, href))));
                if (label.StartsWith("laserweldingmachine"))
                    Replace(link, WithUrl(link, "handheld-laser-welding-machine.html#products"));
            }
            foreach (var (start, length, html) in edits.OrderByDescending(x => x.Start))
                shell = shell.Remove(start, length).Insert(start, html);
            return shell;
        }

        private static string Recommendations(string shell, JObject slots)
        {
            return Regex.Replace(shell, @"@@BUSINESS:([\w-]+)@@", match =>
            {
                var slot = (JObject)slots[match.Groups[1].Value];
                var kind = (string)slot["kind"];
                return string.Concat(slot["keys"].Values<string>().Select(key =>
                {
                    var variant = slot["variants"]?[key] ?? slot;
                    var doc = new HtmlDocument();
                    doc.LoadHtml((string)variant["html"]);
                    var link = doc.DocumentNode.Descendants("a").First();
                    var title = link.Descendants().First(n => n.HasClass("product-customer-case-heading") ||
                        n.HasClass("fr-article-card-alpha__title") || n.HasClass("fr-article-card-india__heading") ||
                        n.HasClass("news-card__title") || n.HasClass("product-grid__model"));
                    var summary = link.Descendants().FirstOrDefault(n => n.HasClass("news-card__excerpt"));
                    if (summary != null) summary.InnerHtml = "{Content.Summary}";
                    title.InnerHtml = "<stl:content type=\"Title\" isClearTags=\"true\"></stl:content>";
                    foreach (var node in link.Descendants("noscript").ToList()) node.Remove();
                    var image = link.Descendants("img").FirstOrDefault();
                    if (image != null)
                    {
                        var classes = image.GetAttributeValue("class", "").Replace("perfmatters-lazy", "");
                        var tag = $"<img class=\"{classes}\" src=\"{{Content.ImageUrl}}\" loading=\"lazy\" alt=\"\">";
                        image.ParentNode.ReplaceChild(HtmlNode.CreateNode("<span>__COVER__</span>"), image);
                        link.InnerHtml = link.InnerHtml.Replace("<span>__COVER__</span>",
                            "<stl:if type=\"ImageUrl\"><stl:yes>" + tag + "</stl:yes></stl:if>");
                    }
                    link.Attributes.Remove("data-lx-incomplete");
                    link.Attributes.Remove("aria-disabled");
                    if (kind == "product")
                        return Bound(kind, key, ProductSwitch(href => WithUrl(link, href)));
                    link.SetAttributeValue("href", "longxin-{Content.Id}.html");
                    var active = link.OuterHtml;
                    link.Attributes.Remove("href");
                    link.SetAttributeValue("aria-disabled", "true");
                    link.SetAttributeValue("data-lx-incomplete", "true");
                    return Bound(kind, key, "<stl:if type=\"Body\"><stl:yes>" + active +
                        "</stl:yes><stl:no>" + link.OuterHtml + "</stl:no></stl:if>");
                }));
            });
        }
    }
}
