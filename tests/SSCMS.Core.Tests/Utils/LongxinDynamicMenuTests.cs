using System.IO;
using Longxin.Migration;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinDynamicMenuTests
    {
        private const string Include =
            """<stl:include file="@/include/longxin-business/product-menu.html"></stl:include>""";
        private const string Layout = "<header>" + Include + Include + "</header><main>保留</main></body>";

        [Theory]
        [InlineData("faq.html")]
        [InlineData("detail.html")]
        [InlineData("service.html")]
        public void SharesOneDynamicRequestAndPreservesStaticNavigation(string page)
        {
            var result = NativeListTemplates.DynamicMenu(Layout, page);
            Assert.Equal(2, result.Split("lx-fallback").Length - 1);
            Assert.Equal(1, result.Split(Include).Length - 1);
            Assert.Equal(1, result.Split("<stl:dynamic ").Length - 1);
            Assert.Contains("var $ = window.jQuery;", result);
            Assert.Contains("<noscript>", result);
            Assert.Contains("<main>保留</main>", result);
            Assert.DoesNotContain("__MENU__", result);
            Assert.Equal(result, NativeListTemplates.DynamicMenu(result, page));
        }

        [Theory]
        [InlineData("index.html")]
        [InlineData("product.html")]
        [InlineData("tube-metal-laser-cutting-machine.html")]
        [InlineData("products-lx-f16.html")]
        [InlineData("3d-tube-laser-cutting-machine.html")]
        [InlineData("about-us.html")]
        [InlineData("reference-6860776e5611.html")]
        [InlineData("custom.html")]
        public void DoesNotChangeOtherPages(string page)
        {
            Assert.Equal(Layout, NativeListTemplates.DynamicMenu(Layout, page));
        }

        [Fact]
        public void RejectsUnknownHeaderAndQuoteScripts()
        {
            Assert.Throws<InvalidDataException>(() =>
                NativeListTemplates.DynamicMenu(Layout.Replace(Include, ""), "detail.html"));
            Assert.Throws<InvalidDataException>(() =>
                NativeListTemplates.DynamicMenu(Layout, "contact.html"));
        }
    }
}
