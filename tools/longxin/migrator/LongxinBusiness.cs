using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Newtonsoft.Json.Linq;
using SSCMS.Models;

namespace Longxin.Migration
{
    public static class LongxinBusiness
    {
        public static readonly Dictionary<string, string> Categories = new Dictionary<string, string> {
            ["product"] = "产品", ["news"] = "新闻", ["blog"] = "博客",
            ["case"] = "客户案例", ["download"] = "下载资料"
        };

        public static string Kind(Channel channel) => channel.Get<string>("LongxinBusinessKind");
        public static string Normalize(string value) => Regex.Replace(HtmlEntity.DeEntitize(value ?? ""), @"\s+", "").ToLowerInvariant();
        public static bool HasDetail(Content content) => !string.IsNullOrWhiteSpace(content.Body);
        public static bool ShouldAppendToPrimaryList(Content content, ISet<string> importedKeys) =>
            string.IsNullOrEmpty(content.Source) || !importedKeys.Contains(content.Source);
        public static string DetailUrl(Content content) => HasDetail(content)
            ? "longxin-" + content.Id + ".html" : string.Empty;

        // 由发布时提供缺省图，已持久化的旧前端脚本也能直接使用。
        private static readonly string DefaultCover = "data:image/svg+xml;base64," +
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 800 480">
                  <rect width="800" height="480" fill="#102941"/>
                  <path d="M0 430L420 230 800 320M0 460L420 260 800 350" fill="none" stroke="#27577d" stroke-width="3"/>
                  <text x="400" y="220" fill="white" font-family="Arial,sans-serif" font-size="56" font-weight="bold" text-anchor="middle">LONX LASER</text>
                </svg>
                """));

        public static string BlogCover(string url) => string.IsNullOrWhiteSpace(url) ? DefaultCover : url;

        public static string RenderSlot(JObject slot, Content content)
        {
            if (content == null || !content.Checked) return string.Empty;
            var variant = slot["variants"]?[content.Source ?? ""] as JObject;
            if (variant != null) slot = variant;
            var doc = new HtmlDocument();
            doc.LoadHtml((string)slot["html"]);
            var baseline = (JObject)slot["baseline"];
            foreach (var field in new[] { "Title", "SubTitle", "LongxinRange", "LongxinRange2" })
            {
                var before = (string)baseline[field] ?? "";
                var after = content.Get<string>(field) ?? "";
                if (string.IsNullOrWhiteSpace(before) || before == after) continue;
                foreach (var text in doc.DocumentNode.Descendants().Where(x => x.NodeType == HtmlNodeType.Text).ToArray())
                    if (Normalize(text.InnerText) == Normalize(before)) text.InnerHtml = WebUtility.HtmlEncode(after);
            }
            var kind = (string)slot["kind"];
            var imageUrl = kind == "blog" ? BlogCover(content.ImageUrl) : content.ImageUrl ?? "";
            var imageChanged = (string)baseline["ImageUrl"] != imageUrl;
            if (imageChanged)
            {
                var references = slot["images"]?.ToObject<HashSet<string>>() ?? new HashSet<string>();
                foreach (var image in doc.DocumentNode.Descendants("img"))
                {
                    if (!references.Contains(image.GetAttributeValue("src", "")) && !references.Contains(image.GetAttributeValue("data-src", ""))) continue;
                    image.SetAttributeValue("src", imageUrl);
                    if (image.Attributes["data-src"] != null) image.SetAttributeValue("data-src", imageUrl);
                    image.Attributes.Remove("srcset"); image.Attributes.Remove("data-srcset");
                }
            }
            var target = kind == "download" ? content.FileUrl :
                kind == "product" ? LongxinProductPages.ProductUrl(content) : DetailUrl(content);
            foreach (var link in doc.DocumentNode.Descendants("a"))
            {
                var href = link.GetAttributeValue("href", "");
                if (href.StartsWith("#") || href.StartsWith("mailto:") || href.StartsWith("tel:")) continue;
                if (href.Length == 0 && link.Attributes["data-lx-incomplete"] == null && link.ParentNode != doc.DocumentNode) continue;
                if (string.IsNullOrEmpty(target))
                {
                    link.Attributes.Remove("href"); link.SetAttributeValue("aria-disabled", "true");
                }
                else
                {
                    link.SetAttributeValue("href", target);
                    link.Attributes.Remove("aria-disabled"); link.Attributes.Remove("data-lx-incomplete");
                }
            }
            if (kind == "news")
            {
                foreach (var date in doc.DocumentNode.Descendants().Where(x => x.HasClass("news-date")).ToArray())
                {
                    if (content.AddDate.HasValue)
                        date.InnerHtml = content.AddDate.Value.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
                    else date.Remove();
                }
            }
            if (content.Summary != (string)baseline["Summary"])
                foreach (var node in doc.DocumentNode.Descendants().Where(x => x.GetAttributeValue("class", "").Split(' ').Contains("news-card__excerpt")))
                    node.InnerHtml = WebUtility.HtmlEncode(content.Summary ?? "");
            return doc.DocumentNode.OuterHtml;
        }
    }
}
