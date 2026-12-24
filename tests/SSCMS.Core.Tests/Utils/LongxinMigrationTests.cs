using System;
using System.Collections.Generic;
using SSCMS.Enums;
using SSCMS.Core.StlParser.StlElement;
using SSCMS.Core.Utils;
using SSCMS.Models;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinMigrationTests
    {
        [Theory]
        [InlineData("index", "首页管理", false)]
        [InlineData("tube-metal-laser-cutting-machine--list-9", "产品管理", true)]
        [InlineData("news--list-2", "新闻管理", true)]
        [InlineData("blog-catalog", "博客管理", false)]
        [InlineData("customer-cases--list-1", "客户案例", false)]
        [InlineData("download-center--list-1", "服务与资料", false)]
        [InlineData("shared", "公共设置", false)]
        [InlineData("seo", "SEO与法律", false)]
        public void NavigationGroupsContentByBusinessPurpose(string group, string category, bool internalNode)
        {
            var actual = LongxinNavigation.Describe(group);
            Assert.Equal(category, actual.Category);
            Assert.Equal(internalNode, actual.Internal);
            Assert.DoesNotContain("--list-", actual.Label);
        }

        [Fact]
        public void ProductEditorHidesMarkupAndUnusedFieldsWithoutMutatingSharedStyles()
        {
            var content = new Content { Body = "{{lx:Title}}{{lx:Text}}{{lx:ImageUrl2}}" };
            content.Set("LongxinKind", "card");
            content.Set("LongxinProduct", true);
            var styles = new List<TableStyle> {
                new TableStyle { AttributeName = "Title", DisplayName = "标题" },
                new TableStyle { AttributeName = "Text", DisplayName = "Text · 原文字" },
                new TableStyle { AttributeName = "ImageUrl2" },
                new TableStyle { AttributeName = "Body" },
                new TableStyle { AttributeName = "LongxinKeywords" },
                new TableStyle { AttributeName = "LongxinDetail", InputType = InputType.TextEditor }
            };
            var actual = LongxinEditing.GetStyles(content, styles);
            Assert.Contains(actual, x => x.AttributeName == "Title" && x.DisplayName == "产品型号");
            Assert.Contains(actual, x => x.AttributeName == "Text" && x.DisplayName == "圆管加工范围");
            Assert.Contains(actual, x => x.AttributeName == "LongxinDetail");
            Assert.DoesNotContain(actual, x => x.AttributeName == "Body" || x.AttributeName == "ImageUrl2");
            Assert.Equal("标题", styles[0].DisplayName);
        }

        [Fact]
        public void EditingProductImageUpdatesLazyImageAndDropsObsoleteResponsiveSources()
        {
            var content = new Content { Checked = true, ImageUrl = "new.webp",
                Body = "<img src=\"{{lx:ImageUrl}}\" data-src=\"{{lx:ImageUrl2}}\" srcset=\"old.webp 800w\">" };
            content.Set("LongxinProduct", true);
            content.Set("LongxinOriginalImage", "old.webp");
            content.Set("ImageUrl2", "old.webp");
            var html = StlLongxin.RenderRecord(content);
            Assert.Contains("data-src=\"new.webp\"", html);
            Assert.DoesNotContain("old.webp", html);
        }
        [Fact]
        public void SeoTitleDoesNotOverwriteSvgAccessibleNames()
        {
            var html = "<head><title>Old</title></head><body><svg><title>Expand FAQ</title></svg></body>";
            var result = StlLongxin.SetPageTitle(html, "New & $1");
            Assert.Contains("<title>New &amp; $1</title>", result);
            Assert.Contains("<svg><title>Expand FAQ</title></svg>", result);
        }
        [Fact]
        public void RenderRecordEncodesFieldsWithoutChangingLayout()
        {
            var record = new Content { Checked = true, Title = "A & B <script>",
                Body = "<h1 class=\"hero\">{{lx:Title}}</h1><img src=\"{{lx:ImageUrl}}\">",
                ImageUrl = "photo.webp\" onerror=\"alert(1)" };
            var result = StlLongxin.RenderRecord(record);
            Assert.Contains("<h1 class=\"hero\">A &amp; B &lt;script&gt;</h1>", result);
            Assert.Contains("&quot; onerror=&quot;", result);
            Assert.DoesNotContain("src=\"photo.webp\" onerror", result);
        }

        [Fact]
        public void RenderRecordOmitsUnpublishedContent()
        {
            Assert.Equal(string.Empty, StlLongxin.RenderRecord(new Content { Checked = false, Body = "secret" }));
        }

        [Fact]
        public void UploadedMediaPathsExpandForRootAndSubdirectorySites()
        {
            var content = new Content { ImageUrl = "@/upload/photo.webp", Title = "literal @/ remains" };
            content.Set("Media", "@/upload/a.webp 400w, @/upload/b.webp 800w");
            content.Set("LongxinDetail", "<img src=\"@/upload/detail.webp\">");
            StlLongxin.ExpandMediaPaths(content, "/catalog/");
            Assert.Equal("/catalog/upload/photo.webp", content.ImageUrl);
            Assert.Equal("/catalog/upload/a.webp 400w, /catalog/upload/b.webp 800w", content.Get<string>("Media"));
            Assert.Contains("/catalog/upload/detail.webp", content.Get<string>("LongxinDetail"));
            Assert.Equal("literal @/ remains", content.Title);
        }

        [Theory]
        [InlineData("/", "/sg-assets/")]
        [InlineData("/catalog/", "/catalog/sg-assets/")]
        public void MigrationResolvesArchivedBodyAssetsBeforeNativeEncoding(string siteUrl, string root)
        {
            var body = "<img src=\"sg-assets/a.webp\" data-src='sg-assets/a.webp' " +
                "srcset=\"sg-assets/a.webp 400w, ./sg-assets/b.webp 800w\">" +
                "<noscript><img src='sg-assets/a.webp'></noscript>" +
                "<video poster='sg-assets/poster.webp'><source src='sg-assets/demo.mp4'></video>" +
                "<a href='sg-assets/catalog.pdf'>Download</a>";
            var result = LongxinContentMigration.ResolveAssetUrls(body, siteUrl);
            Assert.Contains("src=\"" + root + "a.webp\"", result);
            Assert.Contains("data-src='" + root + "a.webp'", result);
            Assert.Contains("srcset=\"" + root + "a.webp 400w, " + root + "b.webp 800w\"", result);
            Assert.Contains("<noscript><img src='" + root + "a.webp'></noscript>", result);
            Assert.Contains("poster='" + root + "poster.webp'", result);
            Assert.Contains("src='" + root + "demo.mp4'", result);
            Assert.Contains("href='" + root + "catalog.pdf'", result);
            Assert.Equal(result, LongxinContentMigration.ResolveAssetUrls(result, siteUrl));
        }

        [Fact]
        public void MigrationKeepsExternalAndAlreadyResolvedBodyUrls()
        {
            var body = "<p>sg-assets/example.webp</p><img src='https://cdn.example/sg-assets/a.webp' " +
                "srcset='//cdn.example/sg-assets/b.webp 800w, /catalog/sg-assets/c.webp 400w'>" +
                "<img src='/upload/photo.webp'><a href='#details'>Details</a>";
            Assert.Equal(body, LongxinContentMigration.ResolveAssetUrls(body, "/catalog/"));
        }

        [Fact]
        public void MigrationResolvesBothArchivedAndUploadedImages()
        {
            var content = new Content { Body = "<img src='sg-assets/a.webp'><img src='@/upload/b.webp'>" +
                "<img src='@sg-assets/c.webp' srcset='@sg-assets/c.webp 400w, @/sg-assets/d.webp 800w'>" +
                "<video poster='@upload/poster.webp'></video>" };
            content.Body = LongxinContentMigration.ResolveAssetUrls(content.Body, "/catalog/");
            Assert.Equal("<img src='/catalog/sg-assets/a.webp'><img src='/catalog/upload/b.webp'>" +
                "<img src='/catalog/sg-assets/c.webp' srcset='/catalog/sg-assets/c.webp 400w, /catalog/sg-assets/d.webp 800w'>" +
                "<video poster='/catalog/upload/poster.webp'></video>", content.Body);
        }

        [Fact]
        public void MigrationRemovesSnapshotImageFallbacksWithoutChangingArticleText()
        {
            var body = "<p>Article &amp; details</p><img class='feature perfmatters-lazy' src='data:image/gif;base64,AA' " +
                "data-src='sg-assets/real.webp' data-srcset='sg-assets/old.webp 800w'>" +
                "<noscript><img src='sg-assets/real.webp'></noscript>";
            var result = LongxinContentMigration.PrepareBody(body, "/");
            Assert.Contains("<p>Article &amp; details</p>", result);
            Assert.Contains("src='/sg-assets/real.webp'", result);
            Assert.DoesNotContain("noscript", result);
            Assert.DoesNotContain("data-src", result);
            Assert.DoesNotContain("perfmatters-lazy", result);
            Assert.DoesNotContain("old.webp", result);
        }

        [Fact]
        public void DetailCoverUpgradeOnlyShowsProductImagesAndPreservesBody()
        {
            const string cover = "<stl:if type=\"ImageUrl\"><stl:yes><img src=\"{Content.ImageUrl}\" alt=\"\"></stl:yes></stl:if>";
            const string start = "<article class=\"longxin-detail-article\">";
            const string end = "<div class=\"post-content\"><img src=\"body.jpg\"></div></article>";
            var upgraded = LongxinContentMigration.UpgradeDetailImage(start + cover + end);
            Assert.True(LongxinContentMigration.HasProductImageRule(upgraded));
            Assert.False(LongxinContentMigration.HasProductImageRule(start + cover + end));
            Assert.Equal(start + "<stl:if type=\"ChannelIndex\" value=\"lx-business-product\"><stl:yes>" +
                cover + "</stl:yes></stl:if>" + end, upgraded);
            Assert.Equal(upgraded, LongxinContentMigration.UpgradeDetailImage(upgraded));
            Assert.Equal(cover, LongxinContentMigration.UpgradeDetailImage(cover));
            Assert.Equal(start + end + cover, LongxinContentMigration.UpgradeDetailImage(start + end + cover));
        }

        [Fact]
        public void CustomDetailCoverIsPreservedForManualReview()
        {
            const string html = "<article class=\"longxin-detail-article\">" +
                "<img src=\"{Content.CustomImage}\"><div class=\"post-content\"></div></article>";
            Assert.Equal(html, LongxinContentMigration.UpgradeDetailImage(html));
            Assert.False(LongxinContentMigration.HasProductImageRule(html));
        }

        [Fact]
        public void MigratedDetailsUseNativeContentTagsInsteadOfMigrationRenderer()
        {
            var result = LongxinContentMigration.CreateDetailTemplate(
                "<html><head><title>Old</title></head><body><header>Menu</header><main>@@BUSINESS:old@@</main><footer>Footer</footer></body></html>");
            Assert.Contains("<stl:content type=\"Body\"></stl:content>", result);
            Assert.Contains("type=\"ChannelIndex\" value=\"lx-business-product\"", result);
            Assert.Contains("{Content.Title}", result);
            Assert.Contains("{Stl.SiteId}", result);
            Assert.Contains("<stl:file>", result);
            Assert.Contains("<header>Menu</header>", result);
            Assert.DoesNotContain("@@BUSINESS:", result);
            Assert.DoesNotContain("stl:longxin", result);
        }

        [Theory]
        [InlineData("product")]
        [InlineData("news")]
        [InlineData("blog")]
        [InlineData("case")]
        public void OriginalDetailAddressesUseSameNativeTemplateAndStableSource(string kind)
        {
            var source = "business-" + kind + "-0123456789abcdef";
            var html = LongxinContentMigration.BindDetailTemplate("<stl:content type=\"Body\"></stl:content>", source, kind);
            Assert.Contains("channelIndex=\"lx-business-" + kind + "\"", html);
            Assert.Contains("Source = '" + source + "'", html);
            Assert.Contains("<stl:content type=\"Body\"></stl:content>", html);
            Assert.DoesNotContain("contentId=", html);
        }

        [Fact]
        public void DetailBindingRejectsUnexpectedSourceExpressions()
        {
            Assert.Throws<ArgumentException>(() => LongxinContentMigration.BindDetailTemplate("", "' OR 1=1", "news"));
        }

        [Fact]
        public void CompletedDetailEnablesCorrectCardLink()
        {
            var content = new Content { Id = 42, Checked = true,
                Body = "<a data-lx-incomplete=\"true\" aria-disabled=\"true\">Details</a>" };
            content.Set("LongxinDetail", "<p>Product details</p>");
            var html = StlLongxin.RenderRecord(content);
            Assert.Contains("longxin-42.html", html);
            Assert.DoesNotContain("aria-disabled", html);
        }

        private static Form Definition() => new Form {
            IsPrivate = true, Title = "Longxin-contact",
        };

        private static FormData Submission(string email)
        {
            var input = new FormData { Id = 999, SiteId = 999, FormId = 999 };
            input.Set("RequestId", Guid.NewGuid().ToString());
            input.Set("email", email);
            input.Set("Unexpected", "discard");
            return input;
        }

        [Theory]
        [InlineData("")]
        [InlineData("invalid-address")]
        public void InquiryRejectsMissingOrInvalidEmail(string email)
        {
            var form = Definition();
            form.Set("LongxinFields", "[{\"name\":\"email\",\"type\":\"email\",\"required\":true}]");
            Assert.NotNull(LongxinInquiryValidator.Validate(form, Submission(email)).Error);
        }

        [Fact]
        public void InquiryCopiesOnlyAllowedFieldsAndResetsIdentifiers()
        {
            var form = Definition();
            form.Set("LongxinFields", "[{\"name\":\"email\",\"type\":\"email\",\"required\":true}]");
            var (data, error) = LongxinInquiryValidator.Validate(form, Submission("test@example.invalid"));
            Assert.Null(error);
            Assert.Equal("test@example.invalid", data.Get<string>("email"));
            Assert.True(string.IsNullOrEmpty(data.Get<string>("Unexpected")));
            Assert.Equal(0, data.Id);
            Assert.Equal(0, data.SiteId);
            Assert.Equal(0, data.FormId);
        }

        [Fact]
        public void InquiryRejectsHoneypotAndUnknownOption()
        {
            var form = Definition();
            form.Set("LongxinFields", "[{\"name\":\"machine\",\"options\":[\"LX-F16\"]}]");
            var input = Submission("test@example.invalid");
            input.Set("machine", "unknown");
            Assert.NotNull(LongxinInquiryValidator.Validate(form, input).Error);
            input.Set("machine", "LX-F16");
            input.Set("Website", "spam");
            Assert.NotNull(LongxinInquiryValidator.Validate(form, input).Error);
        }
    }
}
