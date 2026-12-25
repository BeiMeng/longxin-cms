using System;
using System.Linq;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using SSCMS.Models;

namespace Longxin.Migration
{
    // 仅用于迁移入库；日常编辑与发布使用 CMS 原生内容编解码。
    public static class LongxinContentMigration
    {
        public static string ResolveAssetUrls(string body, string siteUrl)
        {
            if (string.IsNullOrEmpty(body)) return body;
            var root = (siteUrl ?? string.Empty).TrimEnd('/') + "/";
            return Regex.Replace(body,
                @"(?<prefix>\b(?:src|data-src|srcset|data-srcset|href|poster|data-video)\s*=\s*)(?<quote>[""'])(?<value>.*?)\k<quote>",
                match => match.Groups["prefix"].Value + match.Groups["quote"].Value +
                    ResolveUrlList(match.Groups["value"].Value, root) +
                    match.Groups["quote"].Value,
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
        }

        private static string ResolveUrlList(string value, string root) => Regex.Replace(value,
            @"(?<![^\s,])(?:@/?|(?:\./)?sg-assets/)",
            path => path.Value.StartsWith("@", StringComparison.Ordinal) ? root : root + "sg-assets/");

        public static string PrepareBody(string body, string siteUrl)
        {
            if (string.IsNullOrWhiteSpace(body)) return body;
            var doc = new HtmlDocument();
            doc.LoadHtml(ResolveAssetUrls(body, siteUrl));
            foreach (var node in doc.DocumentNode.Descendants("noscript").ToArray())
                if (node.Descendants("img").Any()) node.Remove();
            foreach (var image in doc.DocumentNode.Descendants("img"))
            {
                var src = image.GetAttributeValue("src", "");
                var lazy = image.GetAttributeValue("data-src", "");
                if (!string.IsNullOrEmpty(lazy) && (string.IsNullOrEmpty(src) || src.StartsWith("data:")))
                    image.SetAttributeValue("src", lazy);
                // 原生编辑器只需真实图片地址，旧响应式候选不能覆盖用户随后修改的图片。
                foreach (var name in new[] { "data-src", "data-srcset", "data-sizes", "srcset", "sizes" })
                    image.Attributes.Remove(name);
                var classes = image.GetAttributeValue("class", "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(x => x != "perfmatters-lazy" && x != "lazyloaded" && x != "lazyload");
                image.SetAttributeValue("class", string.Join(" ", classes));
            }
            return doc.DocumentNode.OuterHtml;
        }

        public static void PrepareContent(Content content, string siteUrl)
        {
            content.Body = PrepareBody(content.Body, siteUrl);
            foreach (var name in new[] { "ImageUrl", "VideoUrl", "FileUrl" })
            {
                var value = content.Get<string>(name);
                if (string.IsNullOrEmpty(value)) continue;
                content.Set(name, ResolveUrlList(value, (siteUrl ?? string.Empty).TrimEnd('/') + "/"));
            }
        }

        private const string LegacyImage = "<stl:if type=\"ImageUrl\"><stl:yes><img src=\"{Content.ImageUrl}\" alt=\"\"></stl:yes></stl:if>";
        private const string ProductImage =
            "<stl:if type=\"ChannelIndex\" value=\"lx-business-product\"><stl:yes>" +
            LegacyImage + "</stl:yes></stl:if>";

        public static bool HasProductImageRule(string html) => html.Contains(ProductImage);

        public static string UpgradeDetailImage(string html)
        {
            var article = html.IndexOf("longxin-detail-article", StringComparison.Ordinal);
            if (article < 0 || HasProductImageRule(html)) return html;
            var image = html.IndexOf(LegacyImage, article, StringComparison.Ordinal);
            var body = html.IndexOf("post-content", article, StringComparison.Ordinal);
            if (image < 0 || image >= body) return html;
            return html.Remove(image, LegacyImage.Length).Insert(image, ProductImage);
        }

        public static string CreateDetailTemplate(string shell)
        {
            var doc = new HtmlDocument();
            doc.LoadHtml(shell);
            var main = doc.DocumentNode.SelectSingleNode("//main") ??
                throw new InvalidOperationException("详情外壳缺少 main 元素");
            main.InnerHtml = "<article class=\"longxin-detail-article\"><h1>{Content.Title}</h1>" +
                "<stl:if type=\"SubTitle\"><stl:yes><p>{Content.SubTitle}</p></stl:yes></stl:if>" +
                ProductImage +
                "<stl:if type=\"LongxinRange\"><stl:yes><p>{Content.LongxinRange}</p></stl:yes></stl:if>" +
                "<stl:if type=\"LongxinRange2\"><stl:yes><p>{Content.LongxinRange2}</p></stl:yes></stl:if>" +
                "<div class=\"post-content\"><stl:content type=\"Body\"></stl:content></div>" +
                "<stl:if type=\"VideoUrl\"><stl:yes><stl:video></stl:video></stl:yes></stl:if>" +
                "<stl:if type=\"FileUrl\"><stl:yes><p><stl:file>Download product information</stl:file></p></stl:yes></stl:if>" +
                "<a href=\"contact.html\">Request a quote</a></article>";
            var body = doc.DocumentNode.SelectSingleNode("//body");
            body.SetAttributeValue("class", body.GetAttributeValue("class", "") + " longxin-detail");
            doc.DocumentNode.SelectSingleNode("//title").InnerHtml = "{Content.Title} | LONX Laser";
            var data = HtmlNode.CreateNode("<script id=\"longxin-data\" type=\"application/json\">{\"siteId\":{Stl.SiteId}}</script>");
            doc.DocumentNode.SelectSingleNode("//head").AppendChild(data);
            return doc.DocumentNode.OuterHtml;
        }

        public static string BindDetailTemplate(string template, string source, string kind)
        {
            if (!Regex.IsMatch(source ?? "", @"^business-(product|news|blog|case)-[a-f0-9]{16}$") ||
                !new[] { "product", "news", "blog", "case" }.Contains(kind))
                throw new ArgumentException("旧详情必须绑定已知的业务来源和类型");
            // 使用原生内容列表定位记录，避免模板硬编码数据库 ID，恢复模板后仍可定位。
            return "<stl:contents channelIndex=\"lx-business-" + kind + "\" totalNum=\"1\" where=\"Source = '" +
                source + "' AND Body <> ''\">" + template + "</stl:contents>";
        }
    }
}
