using HtmlAgilityPack;
using SSCMS.Core.Utils;
using SSCMS.Models;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinProductMenuTests
    {
        private const string Menu = """
            <li class="menu-item-69">
              <div class="alpha-mega">
                <div class="alpha-mega__tabs">old</div>
                <div class="alpha-mega__panels"><noscript><img src="old.jpg"/></noscript>old</div>
              </div>
              <ul class="sub-menu">old</ul>
            </li>
            """;
        private const string Page = "<head></head><header><ul>" + Menu + Menu +
            "</ul></header><main><section>Banner</section></main>";

        private static Content Product(int id, string category, bool published = true)
        {
            var item = new Content
            {
                Id = id, Title = "LX-" + id, Checked = published, Taxis = id, ImageUrl = "/image.jpg"
            };
            item.Set("LongxinCategory", category);
            return item;
        }

        [Fact]
        public void BothMenusUsePublishedModelsAndEscapeTheirTitles()
        {
            var model = Product(8, "tube");
            model.Title = "A & <B>";
            model.Body = "<p>Detail</p>";
            var html = LongxinProductMenu.Render(Page, "index.html",
                new[] { Product(7, "tube"), model, Product(9, "tube", false) });
            Assert.DoesNotContain("LX-9", html);
            Assert.DoesNotContain("old", html);
            Assert.Contains("A &amp; &lt;B&gt;", html);
            Assert.Contains("</ul></header><main><section>Banner</section></main>", html);
            var doc = new HtmlDocument();
            doc.LoadHtml(html);
            var menus = doc.DocumentNode.SelectNodes("//div[@class='alpha-mega']");
            Assert.Equal(2, menus.Count);
            foreach (var menu in menus)
            {
                Assert.Equal(5, menu.SelectNodes(".//a[contains(@class,'alpha-mega__tab')]").Count);
                var links = menu.SelectNodes(".//a[contains(@class,'alpha-mega__card')]");
                Assert.Equal(2, links.Count);
                Assert.Equal("longxin-8.html", links[0].GetAttributeValue("href", ""));
                Assert.Equal("tube-metal-laser-cutting-machine.html#lx-model-7", links[1].GetAttributeValue("href", ""));
            }
        }

        [Fact]
        public void ChangingCategoryMovesTheModelAndItsPreview()
        {
            var model = Product(42, "sheet");
            const string sheet = "sheet-metal-laser-cutting-machine.html";
            const string welding = "handheld-laser-welding-machine.html";
            string Render(string file) => LongxinProductMenu.Render(Page, file, new[] { model });
            Assert.Contains("id=\"lx-model-42\"", Render(sheet));
            model.Set("LongxinCategory", "welding");
            Assert.DoesNotContain("id=\"lx-model-42\"", Render(sheet));
            Assert.Contains(welding + "#lx-model-42", Render(sheet));
            Assert.Contains("id=\"lx-model-42\"", Render(welding));
            model.Body = "Details";
            Assert.DoesNotContain("lx-model-42", Render(welding));
            Assert.Contains("longxin-42.html", Render(welding));
        }
    }
}
