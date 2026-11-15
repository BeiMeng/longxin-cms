using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SSCMS.Models;

namespace SSCMS.Core.Utils
{
    public static class LongxinEditing
    {
        public static List<TableStyle> GetBusinessStyles(string kind, IEnumerable<TableStyle> styles)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Title", "ImageUrl", "Summary" };
            if (kind != "download") names.UnionWith(new[] { "Body", "VideoUrl", "FileUrl" });
            if (kind == "product") names.UnionWith(new[] { "SubTitle", "LongxinRange", "LongxinRange2", "VideoUrl", "FileUrl", "LongxinCategory" });
            if (kind == "download") names.UnionWith(new[] { "FileUrl", "LongxinCategory" });
            if (kind == "blog") names.Add("LongxinTags");
            return styles.Where(x => names.Contains(x.AttributeName)).ToList();
        }
        public static List<TableStyle> GetStyles(Content content, IEnumerable<TableStyle> styles)
        {
            var kind = content.Get<string>("LongxinKind");
            if (content.Get<bool>("LongxinBusinessRecord")) return GetBusinessStyles(kind, styles);
            if (string.IsNullOrEmpty(kind)) return styles.ToList();
            var names = Regex.Matches(content.Body ?? string.Empty, @"\{\{lx:(\w+)\}\}")
                .Select(x => x.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            names.Add("Title");
            if (kind == "seo") names.UnionWith(new[] { "Summary", "LongxinKeywords" });
            if (kind == "blog") names.UnionWith(new[] { "ImageUrl", "Summary", "LongxinTags", "LongxinDetail" });
            if (kind == "card") names.Add("LongxinDetail");
            if (content.Get<bool>("LongxinProduct"))
                names.ExceptWith(new[] { "ImageUrl2", "ImageUrl3", "Media", "Media2" });
            return styles.Where(x => names.Contains(x.AttributeName)).Select(style =>
            {
                var copy = style.Clone<TableStyle>();
                copy.DisplayName = Label(copy.AttributeName, kind, content.Get<bool>("LongxinProduct"));
                return copy;
            }).ToList();
        }

        public static string Label(string name, string kind, bool product)
        {
            if (name == "Title") return product ? "产品型号" : kind == "seo" ? "页面标题" : kind == "text" ? "显示文案" : "标题";
            if (name == "Summary") return kind == "seo" ? "页面描述" : "内容摘要";
            if (name == "ImageUrl") return product ? "产品图片" : "封面或展示图片";
            if (name == "LongxinDetail") return "详情正文";
            if (name == "LongxinKeywords") return "SEO 关键词";
            if (name == "LongxinTags") return "分类标签（逗号分隔）";
            if (name == "Text" && product) return "圆管加工范围";
            if (name == "Text2" && product) return "方管或其他加工范围";
            if (name == "Text3" && product) return "详情按钮文字";
            if (name.StartsWith("Text")) return "补充文案 " + name.Substring(4);
            if (name.StartsWith("ImageUrl")) return "配图 " + name.Substring(8);
            if (name.StartsWith("Media")) return "媒体资源或响应式图片地址 " + name.Substring(5);
            if (name.StartsWith("LinkUrl")) return "链接地址 " + name.Substring(7);
            return name;
        }
    }
}
