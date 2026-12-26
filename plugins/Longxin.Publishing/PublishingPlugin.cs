using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SSCMS.Dto;
using SSCMS.Enums;
using SSCMS.Models;
using SSCMS.Plugins;
using SSCMS.Services;

namespace Longxin.Publishing;

public sealed class PublishingPlugin : IPluginConfigureServices
{
    public void ConfigureServices(IServiceCollection services)
    {
        // 保留宿主注册的原生生成器，所有实际渲染仍交给它执行。
        var original = services.Last(s => s.ServiceType == typeof(ICreateManager) && !s.IsKeyedService);
        services.AddSingleton<PublishQueue>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<PublishQueue>());
        services.AddScoped<PublishingManager>(sp =>
        {
            var inner = original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!);
            return new PublishingManager((ICreateManager)inner, sp.GetRequiredService<IDatabaseManager>(),
                sp.GetRequiredService<PublishQueue>());
        });
        services.AddScoped<ICreateManager>(sp => sp.GetRequiredService<PublishingManager>());
    }
}

internal sealed class PublishingManager(ICreateManager inner, IDatabaseManager db, PublishQueue queue)
    : ICreateManager
{
    internal ICreateManager Native => inner;

    private async Task<bool> Managed(int siteId, int channelId)
    {
        var site = await db.SiteRepository.GetAsync(siteId);
        if (!PublishPlan.Supports(site)) return false;
        var channel = await db.ChannelRepository.GetAsync(channelId);
        return channel?.SiteId == siteId && PublishPlan.Business.Contains(channel.IndexName);
    }

    public async Task TriggerContentChangedEventAsync(int siteId, int channelId)
    {
        if (await Managed(siteId, channelId)) queue.Add(siteId, new Change(channelId, 0));
        else await inner.TriggerContentChangedEventAsync(siteId, channelId);
    }

    public async Task CreateContentAsync(int siteId, int channelId, int contentId)
    {
        if (contentId > 0 && await Managed(siteId, channelId))
            queue.Add(siteId, new Change(channelId, contentId));
        else await inner.CreateContentAsync(siteId, channelId, contentId);
    }

    public CreateTaskSummary GetTaskSummary(int siteId) => queue.Summary(siteId, inner.GetTaskSummary(siteId));
    public int PendingTaskCount => inner.PendingTaskCount + queue.Count;
    public void ClearAllTask(int siteId) => inner.ClearAllTask(siteId);
    public void AddPendingTask(CreateTask task) => inner.AddPendingTask(task);
    public Task CreateByAllAsync(int siteId) => inner.CreateByAllAsync(siteId);
    public Task CreateByTemplateAsync(int siteId, int templateId) => inner.CreateByTemplateAsync(siteId, templateId);
    public Task CreateChannelAsync(int siteId, int channelId) => inner.CreateChannelAsync(siteId, channelId);
    public Task CreateAllContentAsync(int siteId, int channelId) => inner.CreateAllContentAsync(siteId, channelId);
    public Task CreateFileAsync(int siteId, int fileTemplateId) => inner.CreateFileAsync(siteId, fileTemplateId);
    public Task CreateSpecialAsync(int siteId, int specialId) => inner.CreateSpecialAsync(siteId, specialId);
    public Task DeleteChannelsAsync(Site site, IEnumerable<int> ids) => inner.DeleteChannelsAsync(site, ids);
    public async Task DeleteContentAsync(Site site, int channelId, int id)
    {
        await inner.DeleteContentAsync(site, channelId, id);
        // 后台只在未勾选保留文件时调用。补查正在执行的生成任务是否又写回了文件。
        if (id > 0 && await Managed(site.Id, channelId))
            queue.Add(site.Id, new Change(channelId, id, true));
    }

    public async Task DeleteContentsAsync(Site site, int channelId, IEnumerable<int> ids)
    {
        foreach (var id in ids) await DeleteContentAsync(site, channelId, id);
    }

    public Task ExecuteAsync(int siteId, CreateType type, int channelId = 0, int contentId = 0,
        int fileTemplateId = 0, int specialId = 0) =>
        inner.ExecuteAsync(siteId, type, channelId, contentId, fileTemplateId, specialId);
}
