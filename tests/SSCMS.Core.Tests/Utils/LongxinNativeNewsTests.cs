using System;
using Longxin.Migration;
using Newtonsoft.Json.Linq;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinNativeNewsTests
    {
        private const string Shell = "<head></head>@@BUSINESS:top@@@@BUSINESS:main@@";
        private const string First = "business-news-0000000000000001";
        private const string Second = "business-news-0000000000000002";
        private const string Third = "business-news-0000000000000003";

        private static JObject Group(params string[] keys) => new JObject
        {
            ["page"] = "news.html", ["mode"] = "list", ["kind"] = "news",
            ["keys"] = new JArray(keys)
        };

        [Fact]
        public void SharedMenuUsesNativeProductsAndFallbackAnchors()
        {
            var panels = NativeListTemplates.MenuPanels();
            Assert.Equal(5, panels.Split("<stl:contents ").Length - 1);
            Assert.Contains("#lx-model-{Content.Id}", panels);
            Assert.Contains("longxin-{Content.Id}.html", panels);
            Assert.DoesNotContain("__CATEGORY__", panels);
            Assert.DoesNotContain("__PAGE__", panels);
            Assert.DoesNotContain("__ITEM__", panels);
        }

        [Fact]
        public void LayoutIncludesMenuOnceAndRejectsUnrecognizedLegacyMarkup()
        {
            const string shell = """
                <head></head><header><ul><li class="menu-item-69">
                <div class="alpha-mega"><div class="alpha-mega__tabs">old</div>
                <div class="alpha-mega__panels">old</div></div><ul class="sub-menu"></ul>
                </li></ul></header><main></main></body>
                """;
            var html = NativeListTemplates.Layout(shell, "contact.html");
            Assert.Contains(NativeListTemplates.MenuFile, html);
            Assert.Contains("Please send me a quote for", html);
            Assert.Equal(html, NativeListTemplates.Layout(html, "contact.html"));
            Assert.Throws<System.IO.InvalidDataException>(() =>
                NativeListTemplates.Layout(shell + "<stl:longxin />", "contact.html"));
        }

        [Theory]
        [InlineData("<stl:longxin />")]
        [InlineData("<STL:Longxin page='news.html'/>")]
        [InlineData("</stl:longxin>")]
        public void RejectsLegacyMarkupEvenWhenMenuIsAlreadyNative(string legacy)
        {
            var html = "<stl:include file=\"@/" + NativeListTemplates.MenuFile + "\"></stl:include>";
            Assert.Throws<System.IO.InvalidDataException>(() =>
                NativeListTemplates.Layout(html + legacy, "news.html"));
        }

        private static JObject Manifest() => new JObject
        {
            ["details"] = new JObject { ["old.html"] = First },
            ["records"] = new JArray(new JObject { ["key"] = First, ["kind"] = "news" })
        };

        [Fact]
        public void NativeAliasRequiresAnExistingSource()
        {
            var manifest = Manifest();
            Assert.Equal(First, NativeListTemplates.DetailSource(manifest, "old.html"));
            Assert.Throws<ArgumentException>(() => NativeListTemplates.DetailSource(manifest, "unknown.html"));
            manifest["records"] = new JArray();
            Assert.Throws<ArgumentException>(() => NativeListTemplates.DetailSource(manifest, "old.html"));
        }

        [Fact]
        public void NativeAliasRejectsDuplicateOrMismatchedSources()
        {
            var manifest = Manifest();
            var records = (JArray)manifest["records"];
            records.Add(records[0].DeepClone());
            Assert.Throws<ArgumentException>(() => NativeListTemplates.DetailSource(manifest, "old.html"));
            records.RemoveAt(1);
            records[0]["kind"] = "case";
            Assert.Throws<ArgumentException>(() => NativeListTemplates.DetailSource(manifest, "old.html"));
        }

        [Fact]
        public void BuildsNativeListsWithoutDatabaseIdsOrRuntimeSlots()
        {
            var slots = new JObject { ["top"] = Group(First, Second), ["main"] = Group(Third) };
            var html = NativeListTemplates.Build("news.html", Shell, slots);
            Assert.Contains("{Stl.SiteId}", html);
            Assert.Contains("longxin-{Content.Id}.html", html);
            Assert.Contains($"Source IN ('{First}','{Second}')", html);
            Assert.Contains($"Source IN ('{Third}')", html);
            Assert.Contains($"Source IS NULL OR Source NOT IN ('{First}','{Second}','{Third}')", html);
            Assert.DoesNotContain("stl:longxin", html);
            Assert.DoesNotContain("@@BUSINESS", html);
            Assert.DoesNotContain("__FILTER__", html);
        }

        [Theory]
        [InlineData(First)]
        [InlineData("business-news-invalid")]
        [InlineData("business-news-0000000000000003'")]
        public void RejectsDuplicateAndInvalidSources(string key)
        {
            var slots = new JObject { ["top"] = Group(First, Second), ["main"] = Group(key) };
            Assert.Throws<InvalidOperationException>(() => NativeListTemplates.Build("news.html", Shell, slots));
        }

        [Fact]
        public void UnrecognizedShellIsNotSilentlyReplaced()
        {
            Assert.Throws<InvalidOperationException>(() =>
                NativeListTemplates.Build("news.html", "<head></head>custom", new JObject()));
        }

        [Fact]
        public void DownloadTabsUseLiveCategoryAndFileFields()
        {
            JObject Download(string category) => new JObject
            {
                ["page"] = "download-center.html", ["mode"] = "list", ["kind"] = "download",
                ["keys"] = new JArray(), ["category"] = category
            };
            var slots = new JObject { ["top"] = Download("sheet"), ["main"] = Download("catalog") };
            var html = NativeListTemplates.Build("download-center.html", Shell, slots);
            Assert.Contains("value=\"sheet\"", html);
            Assert.Contains("value=\"catalog\"", html);
            Assert.Contains("{Content.FileUrl}", html);
            slots["main"] = Download("sheet");
            Assert.Throws<InvalidOperationException>(() =>
                NativeListTemplates.Build("download-center.html", Shell, slots));
        }

        [Fact]
        public void BlogUsesNativeContentAndPreservesFilterData()
        {
            var slot = new JObject
            {
                ["page"] = "blog.html", ["mode"] = "list", ["kind"] = "blog", ["keys"] = new JArray()
            };
            var html = NativeListTemplates.Build("blog.html", "<head></head>@@BUSINESS:main@@",
                new JObject { ["main"] = slot });
            Assert.Contains("LongxinTags", html);
            Assert.Contains("data.blogs", html);
            Assert.DoesNotContain("__COVER__", html);
        }
    }
}
