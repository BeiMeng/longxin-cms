using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using SSCMS.Core.Utils;
using SSCMS.Models;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinBusinessTests
    {
        [Theory]
        [InlineData("business-news-home-only", false)]
        [InlineData("", true)]
        [InlineData(null, true)]
        [InlineData("manual-news-source", true)]
        public void OriginalRecommendationDoesNotLeakIntoPrimaryListButNewContentCanBePublished(string source, bool expected)
        {
            var importedKeys = new HashSet<string> { "business-news-home-only" };
            Assert.Equal(expected, LongxinBusiness.ShouldAppendToPrimaryList(new Content { Source = source }, importedKeys));
        }

        private static JObject Slot(string kind = "product") => JObject.FromObject(new {
            kind,
            html = "<article><a href=\"old.html\"><img src=\"old.webp\" data-src=\"old.webp\" srcset=\"old-large.webp 800w\"><h3>LX-OLD</h3></a><a href=\"#quote\">Quote</a></article>",
            images = new[] { "old.webp", "old-large.webp" },
            baseline = new { Title = "LX-OLD", ImageUrl = "old.webp" }
        });

        [Fact]
        public void PublishedBusinessCardUsesEditedFieldsAndKeepsQuoteAction()
        {
            var item = new Content { Id = 123, Title = "LX-NEW", Checked = true,
                ImageUrl = "new.webp", Body = "<p>Details</p>" };
            var html = LongxinBusiness.RenderSlot(Slot(), item);
            Assert.Contains("LX-NEW", html);
            Assert.Contains("href=\"longxin-123.html\"", html);
            Assert.Contains("href=\"#quote\"", html);
            Assert.Contains("data-src=\"new.webp\"", html);
            Assert.DoesNotContain("old.webp", html);
            Assert.DoesNotContain("srcset", html);
        }

        [Fact]
        public void UnpublishedRecordIsRemovedAndMissingBodyDoesNotMakeEmptyDetailLink()
        {
            var item = new Content { Checked = false };
            Assert.Empty(LongxinBusiness.RenderSlot(Slot(), item));
            item.Checked = true;
            var html = LongxinBusiness.RenderSlot(Slot(), item);
            Assert.DoesNotContain("old.html", html);
            Assert.Contains("aria-disabled=\"true\"", html);
            Assert.Contains("href=\"#quote\"", html);
        }

        [Fact]
        public void DownloadCardLinksToUploadedFileWithoutRequiringArticleBody()
        {
            var item = new Content { Checked = true, FileUrl = "/files/manual.pdf" };
            Assert.Contains("href=\"/files/manual.pdf\"", LongxinBusiness.RenderSlot(Slot("download"), item));
        }

        [Fact]
        public void OriginalFileNameDoesNotSelectDifferentLayoutForMigratedRecord()
        {
            var item = new Content { Id = 197, Body = "<p>Case</p>" };
            item.Set("LongxinDetailFile", "old-case.html");
            Assert.Equal("longxin-197.html", LongxinBusiness.DetailUrl(item));
        }

        [Theory]
        [InlineData("product")]
        [InlineData("news")]
        [InlineData("blog")]
        [InlineData("case")]
        public void AllArticleEditorsExposeNativeVideoAndAttachmentFields(string kind)
        {
            var styles = new[] { new TableStyle { AttributeName = "Body" },
                new TableStyle { AttributeName = "VideoUrl" }, new TableStyle { AttributeName = "FileUrl" } };
            Assert.Equal(3, LongxinEditing.GetBusinessStyles(kind, styles).Count);
        }

        [Fact]
        public void BusinessEditorExposesBodyAndHidesLegacyFragmentConfiguration()
        {
            var item = new Content();
            item.Set("LongxinBusinessRecord", true);
            item.Set("LongxinKind", "blog");
            var styles = new List<TableStyle> {
                new TableStyle { AttributeName = "Title" }, new TableStyle { AttributeName = "Body" },
                new TableStyle { AttributeName = "Text" }, new TableStyle { AttributeName = "LongxinDetail" },
                new TableStyle { AttributeName = "LongxinTags" }
            };
            var actual = LongxinEditing.GetStyles(item, styles);
            Assert.Contains(actual, x => x.AttributeName == "Body");
            Assert.DoesNotContain(actual, x => x.AttributeName == "Text" || x.AttributeName == "LongxinDetail");
            Assert.Equal(5, LongxinBusiness.Categories.Count);
        }
    }
}
