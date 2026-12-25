using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SSCMS.Models;
using SSCMS.Services;

namespace Longxin.Migration
{
    public static class LongxinNavigation
    {
        public static readonly string[] Categories = {
            "首页管理", "产品管理", "新闻管理", "博客管理", "客户案例", "行业应用",
            "关于与合作", "服务与资料", "联系我们", "公共设置", "SEO与法律"
        };

        private static readonly Dictionary<string, string> PageNames = new Dictionary<string, string> {
            ["index"] = "首页", ["product"] = "产品总览", ["tube-metal-laser-cutting-machine"] = "管材切割机",
            ["sheet-metal-laser-cutting-machine"] = "板材切割机", ["sheet-and-tube-laser-cutting-machine"] = "板管一体机",
            ["3d-tube-laser-cutting-machine"] = "三维管材切割机", ["handheld-laser-welding-machine"] = "手持焊接机",
            ["category-tube-metal-laser-cutting-machine-profile-laser-cutting-machines"] = "型材切割机",
            ["products-lx-f16"] = "LX-F16 产品详情", ["about-us"] = "关于我们",
            ["distributor"] = "经销商合作", ["oem-odm"] = "OEM/ODM 合作",
            ["industry"] = "行业应用总览", ["industry-tube-laser"] = "管材行业应用",
            ["industry-sheet-metal-laser"] = "板材行业应用", ["industry-tube-laser-furniture"] = "家具行业方案",
            ["news"] = "新闻列表页", ["news-lonx-global-tour-metalex-2026"] = "METALEX 2026 新闻详情",
            ["blog"] = "博客列表页", ["reduce-dross-inside-laser-cut-tubes"] = "管材水喷淋技术文章",
            ["customer-cases"] = "案例列表页",
            ["customer-case-oval-tube-laser-cutting-furniture-lx-k12max"] = "椭圆管家具客户案例详情",
            ["download-center"] = "下载中心", ["faq"] = "常见问题", ["service"] = "售后服务",
            ["samples"] = "切割样品", ["contact"] = "联系方式", ["privacy-policy"] = "隐私政策",
            ["terms-and-conditions"] = "使用条款", ["reference-6860776e5611"] = "视频兼容说明"
        };

        public static (string Category, string Folder, string Label, bool Internal) Describe(string group)
        {
            if (group == "shared") return ("公共设置", "", "导航、页脚与公共联系信息", false);
            if (group == "seo") return ("SEO与法律", "", "页面标题、描述与关键词", false);
            if (group == "blog-catalog") return ("博客管理", "", "博客文章", false);
            var match = Regex.Match(group, @"^(.*)--list-(\d+)$");
            var page = match.Success ? match.Groups[1].Value : group;
            var number = match.Success ? int.Parse(match.Groups[2].Value) : 0;
            var label = PageNames.TryGetValue(page, out var name) ? name : page;
            if (page == "index") return ("首页管理", "", number == 1 ? "首页新闻推荐" : number == 2 ? "首页博客推荐" : "横幅、介绍与首页文案", false);
            if (page == "news") return ("新闻管理", number > 0 ? "新闻列表" : "", number > 0 ? "新闻展示分组 " + number : "新闻页介绍与询盘文案", number > 0);
            if (page.StartsWith("news-")) return ("新闻管理", "新闻正文", label, false);
            if (page == "blog") return ("博客管理", "页面展示设置", number > 0 ? "博客卡片样式与初始展示" : "博客页介绍与筛选文案", false);
            if (page == "reduce-dross-inside-laser-cut-tubes") return ("博客管理", "已有文章正文", label, false);
            if (page == "customer-cases") return ("客户案例", "", number > 0 ? "客户案例列表" : "案例页介绍与询盘文案", false);
            if (page.StartsWith("customer-case-")) return ("客户案例", number > 0 ? "相关推荐" : "已有案例正文", number > 0 ? label + " · 推荐案例" : label, false);
            if (page.StartsWith("industry")) return ("行业应用", "", label + (number > 0 ? " · 应用分类卡片" : " · 页面内容"), false);
            if (page == "about-us" || page == "distributor" || page == "oem-odm")
                return ("关于与合作", "", label + (number > 0 ? " · 推荐案例" : " · 页面内容"), false);
            if (page == "contact") return ("联系我们", "", "邮箱、电话、地址与联系文案", false);
            if (page == "privacy-policy" || page == "terms-and-conditions" || page.StartsWith("reference-"))
                return ("SEO与法律", "", label, false);
            if (page == "download-center") return ("服务与资料", "下载资料", number == 1 ? "板材切割机资料" : number == 2 ? "综合产品手册" : "下载页介绍", false);
            if (page == "faq" || page == "service" || page == "samples") return ("服务与资料", "", label, false);
            if (page == "tube-metal-laser-cutting-machine" && number >= 1 && number <= 26)
                return ("产品管理", "管材产品列表", "产品展示分组 " + number, true);
            if (number > 0)
                return ("产品管理", "相关推荐", label + (group == "products-lx-f16--list-2" ? " · 推荐产品" : number == 28 ? " · 技术文章" : " · 推荐案例"), false);
            return ("产品管理", "产品页面内容", label, false);
        }

        public static async Task OrganizeAsync(IDatabaseManager db, Site site)
        {
            if (!site.Get<bool>("LongxinManaged")) return;
            if (site.Get<bool>("LongxinBusinessOnly"))
            {
                var businessChannels = await db.ChannelRepository.GetChannelsAsync(site.Id);
                site.Set("LongxinDefaultChannelId", businessChannels.First(x => x.IndexName == "lx-business-product").Id);
                await db.SiteRepository.UpdateAsync(site);
                return;
            }
            var channels = await db.ChannelRepository.GetChannelsAsync(site.Id);
            var repository = await db.ContentRepository.GetRepositoryAsync(site.TableName);
            var contents = await repository.GetAllAsync(Datory.Q.Where(nameof(Content.SiteId), site.Id));
            var root = channels.First(x => x.Id == site.Id);
            root.ChannelName = "网站内容";
            root.IsAllContents = true;
            var parents = new Dictionary<string, Channel>();
            async Task<Channel> Folder(string path, Channel parent, string label)
            {
                if (parents.TryGetValue(path, out var cached)) return cached;
                var index = "lx-admin-" + path;
                var folder = channels.FirstOrDefault(x => x.IndexName == index);
                if (folder == null)
                {
                    var id = await db.ChannelRepository.InsertAsync(site.Id, parent.Id, label, index, string.Empty, 0, 0);
                    folder = await db.ChannelRepository.GetAsync(id);
                    channels.Add(folder);
                }
                folder.ParentId = parent.Id;
                folder.ChannelName = label;
                folder.IsCreateBanned = true;
                folder.IsAllContents = true;
                folder.Set("LongxinFolder", true);
                parents[path] = folder;
                return folder;
            }
            for (var i = 0; i < Categories.Length; i++)
                await Folder(i.ToString(), root, Categories[i]);
            foreach (var channel in channels.Where(x => x.IndexName?.StartsWith("lx-") == true && !x.IndexName.StartsWith("lx-admin-")).ToArray())
            {
                var group = channel.IndexName.Substring(3);
                var placement = Describe(group);
                var categoryIndex = Array.IndexOf(Categories, placement.Category);
                var parent = parents[categoryIndex.ToString()];
                if (!string.IsNullOrEmpty(placement.Folder))
                    parent = await Folder(categoryIndex + "/" + placement.Folder, parent, placement.Folder);
                channel.ParentId = parent.Id;
                channel.ChannelName = placement.Label;
                channel.Set("LongxinInternal", placement.Internal);
                if (placement.Folder == "管材产品列表")
                {
                    channel.ChannelName = contents.FirstOrDefault(x => x.ChannelId == channel.Id)?.Title ?? channel.ChannelName;
                    foreach (var product in contents.Where(x => x.ChannelId == channel.Id))
                    {
                        if (!product.Get<bool>("LongxinProduct"))
                        {
                            product.Set("LongxinProduct", true);
                            product.Set("LongxinOriginalImage", product.ImageUrl);
                            await db.ContentRepository.UpdateAsync(site, channel, product);
                        }
                    }
                }
            }
            // 路径、子栏目计数和排序一起重建，保证原生栏目树与聚合查询一致。
            var order = 0;
            void Walk(Channel channel, List<int> ancestors)
            {
                channel.ParentsPath = ancestors;
                channel.ParentsCount = ancestors.Count;
                channel.Taxis = ++order;
                var children = channels.Where(x => x.ParentId == channel.Id && x.Id != channel.Id)
                    .OrderBy(x => x.Get<bool>("LongxinFolder") ? 0 : 1).ThenBy(x => x.Taxis).ToList();
                channel.ChildrenCount = children.Count;
                foreach (var child in children) Walk(child, new List<int>(ancestors) { channel.Id });
            }
            Walk(root, new List<int>());
            foreach (var channel in channels) await db.ChannelRepository.UpdateAsync(channel);
            var landingIndexes = new[] {
                "lx-index", "lx-admin-1/管材产品列表", "lx-admin-2/新闻列表", "lx-blog-catalog",
                "lx-customer-cases--list-1", "lx-industry", "lx-about-us", "lx-admin-7/下载资料",
                "lx-contact", "lx-shared", "lx-seo"
            };
            for (var i = 0; i < Categories.Length; i++)
            {
                var folder = parents[i.ToString()];
                var landing = channels.FirstOrDefault(x => x.IndexName == landingIndexes[i]);
                folder.Set("LongxinLandingChannelId", landing?.Id ?? folder.Id);
                await db.ChannelRepository.UpdateAsync(folder);
            }
            site.Set("LongxinDefaultChannelId", channels.First(x => x.IndexName == "lx-index").Id);
            await db.SiteRepository.UpdateAsync(site);
        }
    }
}
