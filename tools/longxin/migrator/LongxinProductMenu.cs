using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using HtmlAgilityPack;
using SSCMS.Models;

namespace Longxin.Migration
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
                    var url = LongxinProductPages.ProductUrl(item);
                    panels.Append($"<a class=\"brxe-div alpha-mega__card\" data-model-id=\"{item.Id}\" href=\"{url}\">")
                        .Append($"<div class=\"brxe-div alpha-mega__thumb\">{Image(item)}</div>")
                        .Append($"<div class=\"brxe-text-basic alpha-mega__name\">{title}</div></a>");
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
            return LongxinProductPages.Render(result.Replace("</head>", Styles + "</head>").ToString(),
                filePath, groups);
        }
    }
}
