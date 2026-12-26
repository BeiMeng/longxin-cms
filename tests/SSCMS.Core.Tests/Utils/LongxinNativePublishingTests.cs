using System.Collections.Generic;
using Longxin.Migration;
using Longxin.Publishing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SSCMS.Services;
using SSCMS.Enums;
using Xunit;

namespace SSCMS.Core.Tests.Utils
{
    public class LongxinNativePublishingTests
    {
        private static readonly Dictionary<string, int> Channels = new()
        {
            ["product"] = 28, ["news"] = 30, ["blog"] = 31, ["case"] = 35, ["download"] = 40
        };

        [Fact]
        public void RecognizesVersion12BindingsAndExcludesRetiredDetail()
        {
            Assert.Equal(7, DisplayPages.ByKey.Count);
            foreach (var (key, _, page) in LongxinProductMenu.Categories)
            {
                Assert.Equal(page, DisplayPages.ByKey[key]);
                Assert.True(NativePublishing.IsManaged(page));
                Assert.Equal(TemplateType.ChannelTemplate, NativePublishing.TargetType(page));
            }
            Assert.True(NativePublishing.IsManaged("about-us.html"));
            Assert.True(NativePublishing.IsManaged("3d-tube-laser-cutting-machine.html"));
            Assert.False(NativePublishing.IsManaged("products-lx-f16.html"));
        }

        [Fact]
        public void PluginRegistersScopedPublisherAndOneStartupRecoveryService()
        {
            var services = new ServiceCollection();
            services.AddScoped<ICreateManager, SSCMS.Core.Services.CreateManager>();
            new PublishingPlugin().ConfigureServices(services);
            Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
            Assert.Single(services, d => d.ServiceType == typeof(ICreateManager)
                && d.Lifetime == ServiceLifetime.Scoped && d.ImplementationFactory != null);
        }

        [Theory]
        [InlineData("product", "30,31,35,40,17")]
        [InlineData("case", "28")]
        [InlineData("news", "17")]
        [InlineData("blog", "17")]
        [InlineData("download", "")]
        public void LinksUseCurrentSiteAndChannelIds(string kind, string expected)
        {
            var targets = NativePublishing.Targets(kind, 17, Channels, null);
            Assert.Equal(expected, targets);
            Assert.Equal(targets, NativePublishing.Targets(kind, 17, Channels, targets));
        }

        [Fact]
        public void KeepsExtraTargetsWithoutRepeatingSelfOrHome()
        {
            Assert.Equal("77,17", NativePublishing.Targets("news", 17, Channels, "77,30,17,77"));
        }

        [Theory]
        [InlineData("index.html", TemplateType.IndexPageTemplate)]
        [InlineData("product.html", TemplateType.ChannelTemplate)]
        [InlineData("news.html", TemplateType.ChannelTemplate)]
        [InlineData("customer-cases.html", TemplateType.ChannelTemplate)]
        [InlineData("blog.html", TemplateType.ChannelTemplate)]
        [InlineData("download-center.html", TemplateType.ChannelTemplate)]
        public void BindsHomeAndBusinessLists(string page, TemplateType type)
        {
            Assert.True(NativePublishing.IsManaged(page));
            Assert.Equal(type, NativePublishing.TargetType(page));
            Assert.False(NativePublishing.IsManaged("contact.html"));
        }
    }
}
