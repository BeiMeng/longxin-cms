using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SSCMS.Enums;
using SSCMS.Models;
using SSCMS.Services;
using SSCMS.Utils;

namespace Longxin.Migration
{
    public static class NativePublishing
    {
        private const string Home = "index.html";
        private static readonly Dictionary<string, string> Lists = new()
        {
            ["product"] = "product.html",
            ["news"] = "news.html",
            ["blog"] = "blog.html",
            ["case"] = "customer-cases.html",
            ["download"] = "download-center.html"
        };

        // 展示栏目只绑定模板，产品仍由原产品栏目统一维护。
        private static readonly Dictionary<string, string> Displays = new()
        {
            ["tube"] = "管材", ["sheet"] = "板材", ["profile"] = "型材",
            ["combined"] = "板管一体", ["welding"] = "手持焊接",
            ["3d"] = "3D 管材", ["about"] = "关于我们"
        };

        private static readonly Dictionary<string, string> DisplayPages =
            LongxinProductMenu.Categories.ToDictionary(c => c.Key, c => c.Page);

        static NativePublishing()
        {
            DisplayPages.Add("3d", "3d-tube-laser-cutting-machine.html");
            DisplayPages.Add("about", "about-us.html");
        }

        public static bool IsManaged(string page) =>
            page == Home || Lists.ContainsValue(page) || DisplayPages.ContainsValue(page);

        public static TemplateType TargetType(string page) => page == Home
            ? TemplateType.IndexPageTemplate : TemplateType.ChannelTemplate;

        public static string Targets(string kind, int siteId, IReadOnlyDictionary<string, int> ids,
            string existing)
        {
            // 产品影响所有页头，新闻和博客影响首页推荐，案例影响产品总览。
            IEnumerable<int> linked = kind switch
            {
                "product" => ids.Values.Append(siteId),
                "news" or "blog" => new[] { siteId },
                "case" => new[] { ids["product"] },
                _ => Array.Empty<int>()
            };
            return ListUtils.ToString(ListUtils.GetIntList(existing).Concat(linked)
                .Where(id => id != ids[kind]).Distinct().ToList());
        }

        private static string Output(string path) => path?.TrimStart('@', '~', '/');

        public static async Task ApplyAsync(IDatabaseManager db, IPathManager paths, Site site,
            bool restoring)
        {
            var repo = db.TemplateRepository;
            var files = await repo.GetTemplatesByTypeAsync(site.Id, TemplateType.FileTemplate);
            var templates = files.Concat(await repo.GetTemplatesByTypeAsync(site.Id, TemplateType.ChannelTemplate))
                .Concat(await repo.GetTemplatesByTypeAsync(site.Id, TemplateType.IndexPageTemplate)).ToList();
            var all = await db.ChannelRepository.GetChannelsAsync(site.Id);
            var channels = Lists.Keys.ToDictionary(kind => kind,
                kind => all.Single(c => c.IndexName == "lx-business-" + kind));
            var ids = channels.ToDictionary(x => x.Key, x => x.Value.Id);
            var bindings = new Dictionary<string, Template>();
            // 先检查六个入口，避免覆盖其他栏目或文件页的输出。
            foreach (var page in Lists.Values.Concat(DisplayPages.Values).Prepend(Home))
            {
                var t = templates.SingleOrDefault(x => x.TemplateName == "LONX · " + page);
                var source = "longxin-" + page;
                if (t == null || (t.TemplateType != TemplateType.FileTemplate && t.TemplateType != TargetType(page))
                    || t.RelatedFileName != (t.TemplateType == TemplateType.IndexPageTemplate
                        ? "Template/" + source : source)
                    || (t.TemplateType == TemplateType.FileTemplate && Output(t.CreatedFileFullName) != page)
                    || files.Any(f => f.Id != t.Id && Output(f.CreatedFileFullName) == page)
                    || string.IsNullOrWhiteSpace(await paths.GetTemplateContentAsync(site, t)))
                    throw new InvalidDataException($"请核对模板绑定或重复输出路径 {page}");

                bindings.Add(page, t);
            }
            if (all.Any(c => c.Id != site.Id && Output(c.FilePath) == Home))
                throw new InvalidDataException("首页输出路径已被其他栏目使用");
            var home = bindings[Home];
            var current = await repo.GetDefaultTemplateAsync(site.Id, TemplateType.IndexPageTemplate);
            if (current.Id > 0 && current.Id != home.Id && current.RelatedFileName != "T_系统首页模板.html")
                throw new InvalidDataException("请先核对自定义默认首页模板");
            var defaultList = await repo.GetDefaultTemplateAsync(site.Id, TemplateType.ChannelTemplate);
            foreach (var (kind, page) in Lists)
            {
                var c = channels[kind];
                if ((!string.IsNullOrEmpty(c.FilePath) && Output(c.FilePath) != page)
                    || (c.ChannelTemplateId > 0 && c.ChannelTemplateId != defaultList.Id
                        && c.ChannelTemplateId != bindings[page].Id)
                    || all.Any(other => other.Id != c.Id && Output(other.FilePath) == page))
                    throw new InvalidDataException($"请核对栏目模板和生成路径 {c.IndexName}");
            }

            foreach (var (key, page) in DisplayPages)
            {
                var c = all.SingleOrDefault(x => x.IndexName == "lonx-display-" + key);
                if (all.Any(x => Output(x.FilePath) == page && x.Id != c?.Id) ||
                    (c != null && (c.ParentId != site.Id ||
                     (!string.IsNullOrEmpty(c.FilePath) && Output(c.FilePath) != page) ||
                     (c.ChannelTemplateId > 0 && c.ChannelTemplateId != defaultList.Id &&
                      c.ChannelTemplateId != bindings[page].Id))))
                    throw new InvalidDataException($"请核对展示栏目或重复输出路径 {page}");
            }

            // 沿用模板 ID、修订历史和磁盘文件。首页模板的路径相对于站点根目录。
            if (home.TemplateType == TemplateType.FileTemplate)
            {
                home.TemplateType = TemplateType.IndexPageTemplate;
                home.RelatedFileName = "Template/" + home.RelatedFileName;
                home.CreatedFileFullName = "@/" + Home;
                await repo.UpdateAsync(home);
            }
            if (!home.DefaultTemplate) await repo.SetDefaultAsync(home.Id);

            var linkedDisplays = new Dictionary<string, List<int>>();
            foreach (var (key, page) in DisplayPages)
            {
                var index = "lonx-display-" + key;
                var c = all.SingleOrDefault(x => x.IndexName == index);
                var template = bindings[page];
                if (template.TemplateType == TemplateType.FileTemplate)
                {
                    template.TemplateType = TemplateType.ChannelTemplate;
                    template.CreatedFileFullName = Home;
                    await repo.UpdateAsync(template);
                }
                if (c == null)
                {
                    var id = await db.ChannelRepository.InsertAsync(site.Id, site.Id,
                        "展示 · " + Displays[key], index, "", template.Id, 0);
                    c = await db.ChannelRepository.GetAsync(id);
                }
                c.ChannelTemplateId = template.Id;
                c.FilePath = page;
                await db.ChannelRepository.UpdateAsync(c);

                var html = await paths.GetTemplateContentAsync(site, template);
                foreach (var kind in Lists.Keys)
                {
                    if (kind != "product" && !html.Contains($"channelIndex=\"lx-business-{kind}\""))
                        continue;
                    if (!linkedDisplays.TryGetValue(kind, out var targets))
                        linkedDisplays[kind] = targets = new List<int>();
                    targets.Add(c.Id);
                }
            }

            foreach (var (kind, page) in Lists)
            {
                var t = bindings[page];
                if (t.TemplateType == TemplateType.FileTemplate)
                {
                    t.TemplateType = TemplateType.ChannelTemplate;
                    t.CreatedFileFullName = Home;
                    await repo.UpdateAsync(t);
                }
                var c = channels[kind];
                c.ChannelTemplateId = t.Id;
                c.FilePath = page;
                c.IsCreateChannelIfContentChanged = true;
                // 导入包记录的是源站栏目 ID，恢复时只使用新站实际 ID。
                c.CreateChannelIdsIfContentChanged = Targets(kind, site.Id, ids,
                    restoring ? null : c.CreateChannelIdsIfContentChanged);
                if (linkedDisplays.TryGetValue(kind, out var displays))
                    c.CreateChannelIdsIfContentChanged = ListUtils.ToString(
                        ListUtils.GetIntList(c.CreateChannelIdsIfContentChanged)
                            .Concat(displays).Distinct().ToList());
                await db.ChannelRepository.UpdateAsync(c);
            }
        }
    }
}
