using Microsoft.Extensions.DependencyInjection;
using SSCMS.Enums;
using SSCMS.Models;
using SSCMS.Services;
using SSCMS.Utils;

namespace Longxin.Publishing;

internal record Change(int ChannelId, int ContentId, bool Delete = false);

internal static class PublishPlan
{
    internal static readonly HashSet<string> Business = new()
    {
        "lx-business-product", "lx-business-news", "lx-business-case",
        "lx-business-blog", "lx-business-download"
    };

    internal static bool Supports(Site site) => site != null && site.Get<bool>("LongxinManaged")
        && site.Get<int>("LongxinTemplateVersion") >= 13;

    internal static async Task Execute(IServiceProvider services, int siteId, Change[] changes,
        CancellationToken token)
    {
        var db = services.GetRequiredService<IDatabaseManager>();
        var create = services.GetRequiredService<PublishingManager>().Native;
        var site = await db.SiteRepository.GetAsync(siteId);
        if (!Supports(site)) return;
        var all = (await db.ChannelRepository.GetChannelsAsync(siteId)).ToDictionary(c => c.Id);
        var targets = new HashSet<int>();
        var kinds = new HashSet<string>();
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            if (!all.TryGetValue(change.ChannelId, out var channel) || !Business.Contains(channel.IndexName))
                continue;
            if (change.ContentId > 0)
            {
                // 原生查询按内容 ID 取记录。已转移或进回收站的内容不能再按旧栏目生成。
                var item = await db.ContentRepository.GetAsync(site, channel, change.ContentId);
                if (item?.SiteId == siteId && item.ChannelId == channel.Id)
                {
                    if (!change.Delete)
                        await create.ExecuteAsync(siteId, CreateType.Content, channel.Id, change.ContentId);
                }
                else if (change.Delete && (item == null ||
                    (item.SiteId == siteId && item.ChannelId == -channel.Id)))
                {
                    await create.DeleteContentAsync(site, channel.Id, change.ContentId);
                }
                if (change.Delete) continue;
            }
            kinds.Add(channel.IndexName);
            if (channel.IsCreateChannelIfContentChanged) targets.Add(channel.Id);
            targets.UnionWith(ListUtils.GetIntList(channel.CreateChannelIdsIfContentChanged).Where(all.ContainsKey));
        }
        foreach (var id in targets)
        {
            token.ThrowIfCancellationRequested();
            await create.ExecuteAsync(siteId, CreateType.Channel, id);
        }
        if (kinds.Count == 0) return;
        var files = await db.TemplateRepository.GetTemplatesByTypeAsync(siteId, TemplateType.FileTemplate);
        var paths = services.GetRequiredService<IPathManager>();
        // 七个页面的页头包含静态产品菜单，其他推荐依赖按当前模板识别。
        foreach (var page in DisplayPages.ByKey.Values)
        {
            token.ThrowIfCancellationRequested();
            var template = files.SingleOrDefault(t => t.RelatedFileName == "longxin-" + page &&
                t.CreatedFileFullName?.TrimStart('@', '~', '/') == page);
            if (template == null) throw new InvalidDataException($"缺少关联文件模板 {page}");
            var html = await paths.GetTemplateContentAsync(site, template);
            if (string.IsNullOrWhiteSpace(html)) throw new InvalidDataException($"关联模板为空 {page}");
            if (kinds.Contains("lx-business-product") ||
                kinds.Any(kind => html.Contains($"channelIndex=\"{kind}\"")))
                await create.ExecuteAsync(siteId, CreateType.File, fileTemplateId: template.Id);
        }
    }
}
