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
