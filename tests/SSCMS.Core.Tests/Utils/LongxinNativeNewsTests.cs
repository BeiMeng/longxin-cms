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
        public void BuildsNativeListsWithoutDatabaseIdsOrRuntimeSlots()
        {
            var slots = new JObject { ["top"] = Group(First, Second), ["main"] = Group(Third) };
            var html = NativeNewsTemplate.Build(Shell, slots);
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
            Assert.Throws<InvalidOperationException>(() => NativeNewsTemplate.Build(Shell, slots));
        }

        [Fact]
        public void UnrecognizedShellIsNotSilentlyReplaced()
        {
            Assert.Throws<InvalidOperationException>(() =>
                NativeNewsTemplate.Build("<head></head>custom", new JObject()));
        }
    }
}
