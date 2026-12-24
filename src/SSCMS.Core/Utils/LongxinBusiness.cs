using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Newtonsoft.Json.Linq;
using SSCMS.Models;

namespace SSCMS.Core.Utils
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
            var imageChanged = (string)baseline["ImageUrl"] != (content.ImageUrl ?? "");
            if (imageChanged)
            {
                var references = slot["images"]?.ToObject<HashSet<string>>() ?? new HashSet<string>();
                foreach (var image in doc.DocumentNode.Descendants("img"))
                {
                    if (!references.Contains(image.GetAttributeValue("src", "")) && !references.Contains(image.GetAttributeValue("data-src", ""))) continue;
                    image.SetAttributeValue("src", content.ImageUrl ?? "");
                    if (image.Attributes["data-src"] != null) image.SetAttributeValue("data-src", content.ImageUrl ?? "");
                    image.Attributes.Remove("srcset"); image.Attributes.Remove("data-srcset");
                }
            }
            var kind = (string)slot["kind"];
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
            if (kind == "news" && content.AddDate.HasValue && !string.IsNullOrEmpty((string)baseline["AddDate"]))
            {
                var original = (string)baseline["AddDate"];
                foreach (var text in doc.DocumentNode.Descendants().Where(x => x.NodeType == HtmlNodeType.Text).ToArray())
                    if (Normalize(text.InnerText) == Normalize(original)) text.InnerHtml = content.AddDate.Value.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
            }
            if (content.Summary != (string)baseline["Summary"])
                foreach (var node in doc.DocumentNode.Descendants().Where(x => x.GetAttributeValue("class", "").Split(' ').Contains("news-card__excerpt")))
                    node.InnerHtml = WebUtility.HtmlEncode(content.Summary ?? "");
            return doc.DocumentNode.OuterHtml;
        }
    }
}
