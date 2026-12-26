using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SSCMS.Dto;
using SSCMS.Enums;
using SSCMS.Services;

namespace Longxin.Publishing;

// 使用 SSCMS 的单消费者队列，和手动整站生成串行执行。只持久化待处理的 ID。
internal sealed class PublishQueue(ITaskManager tasks, IServiceScopeFactory scopes,
    ISettingsManager settings, ILogger<PublishQueue> log) : IHostedService
{
    private readonly object gate = new();
    private readonly Dictionary<int, Batch> batches = new();
    private readonly string folder = Path.Combine(settings.WebRootPath, "sitefiles", ".longxin-publishing");

    private sealed class Batch
    {
        public HashSet<Change> Changes = new();
        public long Revision;
        public string Error;
    }

    internal int Count { get { lock (gate) return batches.Values.Count(b => b.Error == null); } }

    private string PathFor(int id) => Path.Combine(folder, $"{id}.pending");

    public Task StartAsync(CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        lock (gate)
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.pending"))
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out var id) || id <= 0) continue;
                var changes = JsonSerializer.Deserialize<HashSet<Change>>(File.ReadAllText(path));
                if (changes == null) throw new InvalidDataException("无法读取待发布记录");
                batches.Add(id, new Batch { Changes = changes });
                tasks.Queue(ct => Run(id, ct));
            }
        }
        log.LogInformation("龙鑫发布插件已启动，恢复 {Count} 个站点的待发布任务", Count);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken token) => Task.CompletedTask;

    internal void Add(int id, Change change)
    {
        lock (gate)
        {
            var schedule = !batches.TryGetValue(id, out var batch) || batch.Error != null;
            batch ??= new Batch();
            if (!batch.Changes.Contains(change))
            {
                var updated = new HashSet<Change>(batch.Changes) { change };
                var path = PathFor(id);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(updated));
                File.Move(path + ".tmp", path, true);
                batch.Changes = updated;
            }
            batch.Revision++;
            batch.Error = null;
            batches[id] = batch;
            if (schedule) tasks.Queue(ct => Run(id, ct));
        }
    }

    private async Task Run(int id, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            await Task.Delay(attempt == 1 ? 150 : 500 * attempt, token);
            Change[] changes;
            long revision;
            lock (gate)
            {
                var batch = batches[id];
                changes = batch.Changes.ToArray();
                revision = batch.Revision;
            }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await PublishPlan.Execute(scope.ServiceProvider, id, changes, token);
                lock (gate)
                {
                    // 生成期间又发生了修改，保留磁盘记录并按最新数据库状态补生成。
                    if (batches[id].Revision != revision)
                        tasks.Queue(ct => Run(id, ct));
                    else
                    {
                        File.Delete(PathFor(id));
                        batches.Remove(id);
                    }
                }
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                log.LogError(ex, "站点 {SiteId} 关联发布第 {Attempt} 次失败", id, attempt);
                if (attempt < 3) continue;
                lock (gate)
                {
                    if (batches[id].Revision != revision) tasks.Queue(ct => Run(id, ct));
                    else batches[id].Error = "关联发布失败，请检查模板及服务日志。下次修改或重启时重试。";
                }
                return;
            }
        }
    }

    internal CreateTaskSummary Summary(int id, CreateTaskSummary original)
    {
        lock (gate)
        {
            if (!batches.TryGetValue(id, out var batch)) return original;
            var pending = batch.Error == null;
            var task = new CreateTask(0, "业务内容及关联页面", CreateType.File, id, 0, 0, 0, 0, 1);
            original.Tasks.Insert(0, new CreateTaskSummaryItem(task, "", pending, false, batch.Error ?? ""));
            return new CreateTaskSummary(original.Tasks, original.ChannelsCount, original.ContentsCount,
                original.FilesCount + (pending ? 1 : 0), original.SpecialsCount);
        }
    }
}
