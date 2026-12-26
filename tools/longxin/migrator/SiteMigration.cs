using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SSCMS.Services;

namespace Longxin.Migration;

internal sealed partial class SiteMigration
{
    private readonly IDatabaseManager _db;
    private readonly IPathManager _paths;
    private readonly ICreateManager _create;
    private readonly ICacheManager _cache;
    private readonly Options _options;
    private readonly ISettingsManager _settings;
    private int _siteId;
    private bool _update => _options.Update;
    private string _package => _options.Package;
    private string _templateDirectory => _options.Input;

    public SiteMigration(IDatabaseManager db, IPathManager paths, ICreateManager create,
        ICacheManager cache, Options options, ISettingsManager settings)
    {
        _db = db;
        _paths = paths;
        _create = create;
        _cache = cache;
        _options = options;
        _settings = settings;
        _siteId = options.SiteId;
    }

    public async Task RunAsync()
    {
        switch (_options.Action)
        {
            case "--auto-upgrade":
                await UpgradeManagedSitesAsync();
                break;
            case "--upgrade-editor-fields":
            case "--upgrade-detail-images":
                var site = await _db.SiteRepository.GetAsync(_siteId);
                if (site == null || !site.Get<bool>("LongxinManaged"))
                    throw new ArgumentException("请指定已受管的站点");
                if (_options.Action == "--upgrade-detail-images")
                {
                    await UpgradeDetailImagesAsync(site);
                    break;
                }
                if (!site.Get<bool>("LongxinBusinessOnly"))
                    throw new ArgumentException("请先完成五类业务迁移");
                var count = await NativeEditorFields.ApplyAsync(_db, site, _options.Preview);
                var action = _options.Preview ? "待补充" : "已补充";
                Console.WriteLine($"站点 {site.Id} 原生编辑字段{action} {count} 项。");
                break;
            case "--template":
                await RestoreAsync();
                break;
            case "--manifest":
                var path = Path.GetFullPath(_options.Input);
                var manifest = JObject.Parse(await File.ReadAllTextAsync(path));
                if ((int?)manifest["version"] != 2 || (bool?)manifest["unifiedDetails"] != true)
                    throw new ArgumentException("请使用 build.py 生成的版本 2 统一详情清单");
                var bundle = Path.GetDirectoryName(path);
                var source = (string)manifest["source"];
                if (string.IsNullOrWhiteSpace(source) ||
                    !File.Exists(Path.Combine(source, "sg-assets", "sg-local.js")) ||
                    !File.Exists(Path.Combine(bundle, "business.json")) ||
                    !Directory.Exists(Path.Combine(bundle, "business-pages")))
                    throw new ArgumentException("清单来源或业务模板目录不完整");
                foreach (var key in new[] { "pages", "records", "forms", "legacyKeys" })
                    if (manifest[key] is not JArray array || (key != "legacyKeys" && array.Count == 0))
                        throw new ArgumentException($"清单缺少有效的 {key}");
                foreach (var page in manifest["pages"])
                {
                    var file = (string)page["file"];
                    if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
                        !file.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(Path.Combine(bundle, "business-pages", file)))
                        throw new ArgumentException("清单中的页面路径无效或模板文件缺失");
                    if (!NativeListTemplates.Pages.Contains(file))
                        NativeListTemplates.DetailSource(manifest, file);
                }
                await ImportBusinessAsync(manifest, bundle);
                break;
            default:
                throw new ArgumentException("未知操作");
        }
    }
}
