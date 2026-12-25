using System.Linq;
using Longxin.Migration;
using SSCMS.Models;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinNativeEditorTests
    {
        [Theory]
        [InlineData("product", "Author,Source")]
        [InlineData("news", "SubTitle,Author,Source")]
        [InlineData("blog", "SubTitle,Author,Source")]
        [InlineData("case", "SubTitle,Author,Source")]
        [InlineData("download", "SubTitle,Author,Source,VideoUrl,Body")]
        [InlineData("other", "")]
        public void OnlyUnwantedDefaultsAreHidden(string kind, string expected)
        {
            var names = new[] { "Title", "SubTitle", "Author", "Source", "ImageUrl", "Summary",
                "VideoUrl", "Body", "FileUrl", "LongxinCategory", "LongxinTags", "Custom" };
            var hidden = names.Where(name => NativeEditorFields.ShouldHide(kind,
                new TableStyle { AttributeName = name, DisplayName = name }));
            Assert.Equal(expected, string.Join(",", hidden));
        }

        [Theory]
        [InlineData(42, "自定义来源")]
        [InlineData(0, "")]
        [InlineData(0, null)]
        public void PersistedOrAlreadyHiddenStylesArePreserved(int id, string label)
        {
            var style = new TableStyle { Id = id, AttributeName = "Source", DisplayName = label };
            Assert.False(NativeEditorFields.ShouldHide("news", style));
        }
    }
}
