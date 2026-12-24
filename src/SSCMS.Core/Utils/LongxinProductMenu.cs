using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using HtmlAgilityPack;
using SSCMS.Models;

namespace SSCMS.Core.Utils
{
    public static class LongxinProductMenu
    {
        public static readonly (string Key, string Label, string Page)[] Categories =
        {
            ("sheet", "Sheet metal laser cutting machines", "sheet-metal-laser-cutting-machine.html"),
            ("tube", "Tube laser cutting machines", "tube-metal-laser-cutting-machine.html"),
            ("profile", "Profile laser cutting machines",
                "category-tube-metal-laser-cutting-machine-profile-laser-cutting-machines.html"),
            ("combined", "Sheet and tube laser cutting machines", "sheet-and-tube-laser-cutting-machine.html"),
            ("welding", "Handheld laser welding machine", "handheld-laser-welding-machine.html")
        };

        private const string Styles = """
            <style>
            body:has(.bricks-nav-menu .menu-item-69.open) .lx-float-pc{visibility:hidden}
            .alpha-mega .alpha-mega__grid{max-height:min(55vh,calc(100vh - 260px));overflow-y:auto;
              overscroll-behavior:contain;scrollbar-gutter:stable}
            .alpha-mega .alpha-mega__name{overflow-wrap:anywhere}
            .bricks-nav-menu .menu-item-69>.brx-megamenu{max-height:calc(100vh - 72px);overflow-y:auto}
            .alpha-mega .alpha-mega__thumb img{width:100%;height:100%;object-fit:contain}
            .lx-model{display:none;scroll-margin-top:110px}
            .lx-model:target{display:flex;align-items:center;gap:4vw;padding:32px 6vw;background:#f5f7fa}
            .lx-model img{width:40%;max-width:430px;max-height:280px;object-fit:contain}
            .lx-model h2{font-size:clamp(22px,3vw,42px);overflow-wrap:anywhere}
            .lx-model a{display:inline-block;margin-top:18px;background:#0055be;color:white;
              font-size:15px;padding:10px 20px;border-radius:24px}
            @media(max-width:600px){.lx-model:target{flex-direction:column}.lx-model img{width:75%}}
            </style>
            """;

        private static string Image(Content item) => string.IsNullOrWhiteSpace(item.ImageUrl)
            ? ""
            : $"<img loading=\"lazy\" src=\"{WebUtility.HtmlEncode(item.ImageUrl)}\" alt=\"\">";

        public static string Render(string html, string filePath, IEnumerable<Content> products)
        {
            var start = html.IndexOf("<header", StringComparison.OrdinalIgnoreCase);
            var end = html.IndexOf("</header>", StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end <= start) return html;
            var doc = new HtmlDocument();
            doc.LoadHtml(html.Substring(start, end + 9 - start));
            var menus = doc.DocumentNode.Descendants("li").Where(x => x.HasClass("menu-item-69"))
                .Where(x => x.Descendants().Any(n => n.HasClass("alpha-mega"))).ToList();
            if (menus.Count == 0) return html;

            var groups = products.Where(x => x.Checked).OrderByDescending(x => x.Taxis)
                .ThenByDescending(x => x.Id).ToLookup(x => x.Get<string>("LongxinCategory"));
            var tabs = new StringBuilder("<a class=\"brxe-text-link alpha-mega__all\" href=\"product.html\">All Products</a>");
            var panels = new StringBuilder();
            var mobile = new StringBuilder();
            var selected = new StringBuilder();
            foreach (var (key, label, page) in Categories)
            {
                tabs.Append($"<a class=\"brxe-text-link alpha-mega__tab\" href=\"{page}\">{label}</a>");
                mobile.Append($"<li class=\"menu-item bricks-menu-item\"><a href=\"{page}\">{label}</a></li>");
                panels.Append("<div class=\"brxe-div alpha-mega__panel\"><div class=\"brxe-div alpha-mega__head\">")
                    .Append($"<a class=\"brxe-text-link alpha-mega__viewall\" href=\"{page}\">View all</a></div>")
                    .Append("<div class=\"brxe-div alpha-mega__grid\">");
                foreach (var item in groups[key])
                {
                    var title = WebUtility.HtmlEncode(item.Title);
                    var id = $"lx-model-{item.Id}";
                    var detail = LongxinBusiness.DetailUrl(item);
                    var url = detail.Length > 0 ? detail : $"{page}#{id}";
                    panels.Append($"<a class=\"brxe-div alpha-mega__card\" href=\"{url}\">")
                        .Append($"<div class=\"brxe-div alpha-mega__thumb\">{Image(item)}</div>")
                        .Append($"<div class=\"brxe-text-basic alpha-mega__name\">{title}</div></a>");
                    // 无正文时仅在对应分类页命中锚点后展示该型号，不生成空白详情页。
                    if (detail.Length > 0 || Path.GetFileName(filePath) != page) continue;
                    selected.Append($"<section class=\"lx-model\" id=\"{id}\">{Image(item)}<div><h2>{title}</h2>");
                    foreach (var text in new[] { item.SubTitle, item.Get<string>("LongxinRange"),
                                 item.Get<string>("LongxinRange2"), item.Summary })
                        if (!string.IsNullOrWhiteSpace(text)) selected.Append($"<p>{WebUtility.HtmlEncode(text)}</p>");
                    selected.Append("<a href=\"contact.html\">Request a quote</a></div></section>");
                }
                panels.Append("</div></div>");
            }

            // 只替换菜单内部，避免重新序列化其余模板和内联脚本。
            var result = new StringBuilder(html);
            foreach (var node in menus.SelectMany(x => x.Descendants().Where(n =>
                         n.HasClass("alpha-mega__tabs") || n.HasClass("alpha-mega__panels") ||
                         (n.ParentNode == x && n.HasClass("sub-menu")))).OrderByDescending(n => n.StreamPosition))
            {
                var content = node.HasClass("alpha-mega__tabs") ? tabs :
                    node.HasClass("alpha-mega__panels") ? panels : mobile;
                if (node.EndNode == null || node.EndNode.StreamPosition < node.InnerStartIndex) continue;
                result.Remove(start + node.InnerStartIndex, node.EndNode.StreamPosition - node.InnerStartIndex)
                    .Insert(start + node.InnerStartIndex, content.ToString());
            }
            if (selected.Length > 0)
            {
                // 保留首屏横幅，避免透明页头与型号信息重叠。
                var pageHtml = result.ToString();
                var main = pageHtml.IndexOf("<main", StringComparison.OrdinalIgnoreCase);
                if (main >= 0)
                {
                    var section = pageHtml.IndexOf("</section>", main, StringComparison.OrdinalIgnoreCase);
                    var offset = section >= 0 ? section + "</section>".Length : pageHtml.IndexOf('>', main) + 1;
                    result.Insert(offset, selected.ToString());
                }
            }
            return result.Replace("</head>", Styles + "</head>").ToString();
        }
    }
}
