using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using SSCMS.Models;

namespace Longxin.Migration
{
    public static class LongxinPublishing
    {
        public const string MetalexPage = "news-lonx-global-tour-metalex-2026.html";
        private const string MetalexSource = "business-news-d97976eeab6bcec6";
        private const string TubePage = "tube-metal-laser-cutting-machine.html";
        private const string ProfilePage = "category-tube-metal-laser-cutting-machine-profile-laser-cutting-machines.html";
        private const string F16 = "business-product-56a006b2a588ee04";

        // 只识别迁移工具生成的来源绑定，普通单页模板不参与下线清理。
        public static string BoundSource(string template)
        {
            var match = Regex.Match(template, """
                ^\s*<stl:contents channelIndex="lx-business-(?:product|news|blog|case)" totalNum="1" where="Source = '(business-(?:product|news|blog|case)-[a-f0-9]{16})' AND Body <> ''">
                """);
            return match.Success ? match.Groups[1].Value : null;
        }

        public static bool IsHistoricalMetalex(string html) =>
            html.Contains("<!--longxin-metalex-alias-->") ||
            (html.Contains("longxin-detail-article") && html.Contains("<h1>LONX Global Tour | METALEX 2026</h1>"));

        public static string ContactLinks(string html)
        {
            // 只改迁移时丢失的链接，保留运营人员后续自行填写的地址。
            return Regex.Replace(html, """<a\b[^>]*\bhref="(?:contact\.html|reference-6860776e5611\.html)"[^>]*>""", m =>
            {
                var tag = m.Value;
                var text = html.AsSpan(m.Index + m.Length).TrimStart();
                string target;
                if (tag.Contains("lx-btn-wa") || tag.Contains("whatsapp link") || tag.Contains("brxe-ewopak"))
                    target = "https://wa.me/8619928257516";
                else if (tag.Contains("lx-btn-email") || text.StartsWith("info@longxinlaser.com") ||
                         text.StartsWith("Email: info@longxinlaser.com"))
                    target = "mailto:info@longxinlaser.com";
                else if (text.StartsWith("+86 19928257516") || text.StartsWith("Phone: +86 19928257516"))
                    target = "tel:+8619928257516";
                else return tag;
                return Regex.Replace(tag, @"\bhref=""[^""]*""", $"href=\"{target}\"");
            });
        }

        public static string FixLinks(string html, string page, IDictionary<string, Content> byKey)
        {
            if (page != "index.html" && page != ProfilePage && page != "download-center.html") return html;
            var doc = new HtmlDocument();
            doc.LoadHtml(html);
            var main = doc.DocumentNode.Descendants("main").FirstOrDefault();
            if (main == null) return html;

            // 仅替换目标标签，避免 HTML 解析器重写内联脚本和响应式图片。
            var edits = new List<(int Start, int Length, string Value)>();
            void ChangeTag(HtmlNode node, string url)
            {
                if (node == null) return;
                var tag = html.Substring(node.StreamPosition, node.InnerStartIndex - node.StreamPosition);
                tag = Regex.Replace(tag, @"\s(?:href|aria-disabled|data-lx-incomplete)=""[^""]*""", "");
                edits.Add((node.StreamPosition, node.InnerStartIndex - node.StreamPosition,
                    tag.Replace(" js-open-quote-popup", "").TrimEnd('>') + $" href=\"{url}\">"));
            }
            string Product(string source, string fallback)
            {
                if (!byKey.TryGetValue(source, out var product)) return fallback;
                var url = LongxinProductPages.ProductUrl(product);
                return string.IsNullOrEmpty(url) ? fallback : url;
            }

            if (page == "download-center.html")
            {
                foreach (var tab in main.Descendants().Where(x => x.HasClass("download-tab-title")))
                {
                    var label = tab.Descendants().FirstOrDefault(x => x.HasClass("brxe-text-basic"));
                    if (label == null) continue;
                    var title = label.InnerText.Trim() switch
                    {
                        "Sheet Metal Laser Cutting Machine" => "Sheet metal product literature",
                        "Tube Laser Cutting Machine" => "Product catalogs and other resources",
                        _ => null
                    };
                    if (title != null) edits.Add((label.InnerStartIndex, label.EndNode.StreamPosition - label.InnerStartIndex, title));
                }
            }
            else if (page == ProfilePage)
            {
                foreach (var link in main.Descendants("a").Where(x => x.HasClass("product-card-hover") &&
                             x.GetAttributeValue("href", "") == ProfilePage))
                {
                    var source = LongxinBusiness.Normalize(link.InnerText) switch
                    {
                        "bevellasertubecuttingmachines" => "business-product-6f23dbeb6c0dd1d7",
                        "dualchucktubelasercuttingmachines" => "business-product-7833ba908e969a1e",
                        "multifunctionallaserpipecuttingmachines" => F16,
                        _ => null
                    };
                    if (source != null) ChangeTag(link, Product(source, TubePage + "#products"));
                }
            }
            else
            {
                foreach (var slide in main.Descendants("div").Where(x => x.HasClass("slide-promo")))
                {
                    var button = slide.Descendants("a").FirstOrDefault(x => x.HasClass("cta-button"));
                    if (button == null) continue;
                    if (button.GetAttributeValue("href", "") == MetalexPage)
                    {
                        if (!byKey.TryGetValue(MetalexSource, out var news) || !LongxinBusiness.HasDetail(news))
                            edits.Add((slide.StreamPosition, slide.EndNode.StreamPosition + 6 - slide.StreamPosition, ""));
                        else ChangeTag(button, LongxinBusiness.DetailUrl(news));
                        continue;
                    }
                    if (slide.InnerText.Contains("MACTECH"))
                    {
                        var card = main.Descendants("a").FirstOrDefault(x => x.HasClass("news-card") &&
                            x.InnerText.Contains("MACTECH"));
                        if (card == null) continue;
                        edits.Add((card.InnerStartIndex - 1, 0, " id=\"lx-mactech\""));
                        ChangeTag(button, "#lx-mactech");
                        continue;
                    }
                    var key = slide.InnerText.Contains("K19") ? "business-product-b7841c75db806172" :
                        slide.InnerText.Contains("H100") ? "business-product-c38648ce5d775f29" : null;
                    if (key == null) continue;
                    if (!byKey.TryGetValue(key, out var product))
                    {
                        edits.Add((slide.StreamPosition, slide.EndNode.StreamPosition + 6 - slide.StreamPosition, ""));
                        continue;
                    }
                    ChangeTag(slide.Descendants("a").FirstOrDefault(x => x.HasClass("cta-button--secondary")),
                        Product(key, "product.html#products"));
                    ChangeTag(button, $"contact.html?product={product.Id}#fluentform_3");
                }
                foreach (var link in main.Descendants("a").Where(x => x.HasClass("home-product-block") &&
                             x.Attributes["href"] == null))
                {
                    var label = LongxinBusiness.Normalize(link.InnerText);
                    if (label.StartsWith("multifunctionallasertube"))
                        ChangeTag(link, Product(F16, TubePage + "#products"));
                    else if (label.StartsWith("laserweldingmachine"))
                        ChangeTag(link, "handheld-laser-welding-machine.html#products");
                }
            }
            var result = new StringBuilder(html);
            foreach (var edit in edits.OrderByDescending(x => x.Start))
                result.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Value);
            if (page == "index.html" && result.ToString().Contains("id=\"lx-mactech\""))
                result.Replace("</body>", """
                    <script>
                    (() => {
                      function showEvent() {
                        const card = document.getElementById('lx-mactech');
                        if (!card || location.hash !== '#lx-mactech') return;
                        const swiper = card.closest('.news-swiper')?.swiper;
                        if (swiper) {
                          const i = Number(card.dataset.swiperSlideIndex ?? [...swiper.slides].indexOf(card));
                          if (swiper.params.loop) swiper.slideToLoop(i, 0); else swiper.slideTo(i, 0);
                        }
                        card.scrollIntoView({block:'center',inline:'nearest'});
                      }
                      window.addEventListener('hashchange', showEvent);
                      window.addEventListener('load', showEvent);
                    })();
                    </script></body>
                    """);
            return result.ToString();
        }
    }
}
