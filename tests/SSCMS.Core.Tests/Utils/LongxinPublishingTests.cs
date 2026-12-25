using System;
using Newtonsoft.Json.Linq;
using SSCMS.Core.Services;
using Longxin.Migration;
using SSCMS.Dto;
using SSCMS.Enums;
using SSCMS.Models;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinPublishingTests
    {
        [Fact]
        public void NewsDateUsesCurrentValueOrDisappears()
        {
            var slot = new JObject
            {
                ["kind"] = "news", ["baseline"] = new JObject(),
                ["html"] = "<span class='news-date'>10/20/2026</span>"
            };
            var news = new Content { Checked = true, AddDate = new DateTime(2026, 12, 20) };
            Assert.Contains("12/20/2026", LongxinBusiness.RenderSlot(slot, news));
            news.AddDate = null;
            Assert.DoesNotContain("news-date", LongxinBusiness.RenderSlot(slot, news));
        }

        [Fact]
        public void MissingBlogCoverUsesEmbeddedImage()
        {
            Assert.StartsWith("data:image/svg+xml;base64,", LongxinBusiness.BlogCover(null));
            Assert.Equal("cover.jpg", LongxinBusiness.BlogCover("cover.jpg"));
        }

        [Fact]
        public void ContactLinksPreserveCustomAddresses()
        {
            var link = """<a class="lx-btn-wa" href="contact.html">WhatsApp</a>""";
            Assert.Contains("https://wa.me/8619928257516", LongxinPublishing.ContactLinks(link));
            var custom = link.Replace("contact.html", "https://example.org");
            Assert.Equal(custom, LongxinPublishing.ContactLinks(custom));
        }

        [Fact]
        public void OnlyImportedDetailsAreBound()
        {
            const string template = """
                <stl:contents channelIndex="lx-business-news" totalNum="1" where="Source = 'business-news-d97976eeab6bcec6' AND Body <> ''">
                """;
            Assert.Equal("business-news-d97976eeab6bcec6", LongxinPublishing.BoundSource(template));
            Assert.Null(LongxinPublishing.BoundSource("<main>" + template));
            Assert.False(LongxinPublishing.IsHistoricalMetalex("<h1>Other content</h1>"));
        }

        [Fact]
        public void OfficialQueueCombinesDuplicateFilesAndPendingChannelContents()
        {
            const int site = 987654;
            var manager = new CreateManager(null, null, new TaskManager(), null, null, null, null, null, null);
            CreateTask TaskFor(CreateType type) =>
                new CreateTask(0, "test", type, site, 10, type == CreateType.Content ? 11 : 0, 0, 0, 1);
            var count = manager.PendingTaskCount;
            try
            {
                var first = TaskFor(CreateType.File);
                manager.AddPendingTask(first);
                first.Executing = true;
                manager.AddPendingTask(TaskFor(CreateType.File));
                manager.AddPendingTask(TaskFor(CreateType.File));
                manager.AddPendingTask(TaskFor(CreateType.AllContent));
                manager.AddPendingTask(TaskFor(CreateType.Content));
                Assert.Equal(count + 2, manager.PendingTaskCount);
            }
            finally
            {
                manager.ClearAllTask(site);
            }
        }
    }
}
