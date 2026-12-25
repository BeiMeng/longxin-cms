using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Datory;
using Longxin.Migration;
using Mono.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSCMS.Cli.Abstractions;
using SSCMS.Cli.Core;
using SSCMS.Core.Utils;
using SSCMS.Core.Utils.Serialization;
using SSCMS.Enums;
using SSCMS.Models;
using SSCMS.Plugins;
using SSCMS.Services;
using SSCMS.Utils;

namespace SSCMS.Cli.Jobs
{
    public partial class LongxinImportJob : IJobService
    {
        public string CommandName => "longxin import";
        private readonly IDatabaseManager _db;
        private readonly IPathManager _paths;
        private readonly ICreateManager _create;
        private readonly ICacheManager _cache;
        private readonly OptionSet _options;
        private string _manifest;
        private string _package;
        private string _templateDirectory;
        private int _siteId;
        private bool _update;
        private bool _upgradeDetailImages;
        private bool _autoUpgrade;
        private bool _editorFields;
        private bool _preview;
        private bool _help;

        public LongxinImportJob(IDatabaseManager db, IPathManager paths, ICreateManager create, ICacheManager cache)
        {
            _db = db;
            _paths = paths;
            _create = create;
            _cache = cache;
            _options = new OptionSet {
                { "upgrade-editor-fields", "只补充原生编辑器字段配置", v => _editorFields = v != null },
                { "preview", "仅预览编辑器缺少的配置数量", v => _preview = v != null },
                { "auto-upgrade", "按版本升级已安装的龙鑫站点", v => _autoUpgrade = v != null },
                { "upgrade-detail-images", "仅升级龙鑫详情封面并重新生成页面", v => _upgradeDetailImages = v != null },
                { "manifest=", "迁移清单路径", v => _manifest = v },
                { "site=", "已创建站点的 ID；省略则创建根站点", v => _siteId = int.Parse(v) },
                { "update", "显式覆盖已有迁移内容", v => _update = v != null },
                { "package=", "导出原生模板包的目录", v => _package = v },
                { "template=", "将原生模板目录恢复到空站点", v => _templateDirectory = v },
                { "h|help", "查看用法", v => _help = v != null }
            };
        }

        public async Task WriteUsageAsync(IConsoleUtils console)
        {
            await console.WriteLineAsync("sscms longxin import --upgrade-editor-fields --site=<id> [--preview]");
            await console.WriteLineAsync("sscms longxin import --auto-upgrade");
            await console.WriteLineAsync("sscms longxin import --upgrade-detail-images --site=<id>");
            await console.WriteLineAsync("sscms longxin import --manifest=<manifest.json> [--site=<id>] [--update] [--package=<directory>]");
        }

        public async Task ExecuteAsync(IPluginJobContext context)
        {
            if (!CliUtils.ParseArgs(_options, context.Args)) return;
            using var console = new ConsoleUtils(false);
            if (_help) { await WriteUsageAsync(console); return; }
            if (_preview && !_editorFields)
                throw new ArgumentException("--preview 仅用于 --upgrade-editor-fields");
            if (_editorFields)
            {
                var target = _siteId > 0 ? await _db.SiteRepository.GetAsync(_siteId) : null;
                if (target == null || !target.Get<bool>("LongxinManaged") ||
                    !target.Get<bool>("LongxinBusinessOnly"))
                    throw new ArgumentException("请使用 --site 指定采用五类业务模型的龙鑫站点");
                var count = await NativeEditorFields.ApplyAsync(_db, target, _preview);
                var action = _preview ? "待补充" : "已补充";
                await console.WriteLineAsync($"站点 {target.Id} 原生编辑字段{action} {count} 项。");
                return;
            }
            if (_autoUpgrade)
            {
                await UpgradeManagedSitesAsync(console);
                return;
            }
            if (_upgradeDetailImages)
            {
                var siteToUpgrade = _siteId > 0 ? await _db.SiteRepository.GetAsync(_siteId) : null;
                if (siteToUpgrade == null) throw new ArgumentException("请使用 --site 指定龙鑫站点");
                await UpgradeDetailImagesAsync(siteToUpgrade, console);
                return;
            }
            if (!string.IsNullOrEmpty(_templateDirectory))
            {
                await RestoreAsync(console);
                return;
            }
            if (string.IsNullOrEmpty(_manifest)) throw new ArgumentException("必须指定 --manifest");
            var manifestPath = Path.GetFullPath(_manifest);
            var manifest = JObject.Parse(await File.ReadAllTextAsync(manifestPath));
            if ((int?)manifest["version"] == 2)
            {
                await ImportBusinessAsync(manifest, Path.GetDirectoryName(manifestPath), console);
                return;
            }
            var source = (string)manifest["source"];
            if (!Directory.Exists(source)) throw new DirectoryNotFoundException(source);
            var bundle = Path.GetDirectoryName(manifestPath);
            var site = _siteId > 0 ? await _db.SiteRepository.GetAsync(_siteId) : null;
            if (site == null && _siteId > 0) throw new InvalidOperationException("指定站点不存在");
            if (site == null)
            {
                var ids = await _db.SiteRepository.GetSiteIdsAsync();
                foreach (var id in ids)
                {
                    var existing = await _db.SiteRepository.GetAsync(id);
                    if (existing.Get<bool>("LongxinManaged")) { site = existing; break; }
                    if (existing.Root) throw new InvalidOperationException("已有根站点，请使用 --site 指定空站点");
                }
            }
            if (site == null)
            {
                var table = await _db.ContentRepository.CreateNewContentTableAsync();
                var (id, error) = await _db.SiteRepository.InsertSiteAsync(
                    new Channel { ChannelName = "首页", IndexName = "longxin-home", ParentId = 0 },
                    new Site { SiteName = "LONX Laser", Root = true, TableName = table,
                        SiteDir = string.Empty, SiteType = "Web" }, 1);
                if (id <= 0) throw new InvalidOperationException(error);
                site = await _db.SiteRepository.GetAsync(id);
            }
            var repo = await _db.ContentRepository.GetRepositoryAsync(site.TableName);
            var existingRecords = await repo.GetAllAsync(Q.Where(nameof(Content.SiteId), site.Id));
            if (!site.Get<bool>("LongxinManaged") && existingRecords.Count > 0)
                throw new InvalidOperationException("目标站点包含非迁移数据，请使用新建空站点");
            site.Set("LongxinManaged", true);
            site.IsCreateWithJQuery = false;
            await _db.SiteRepository.UpdateAsync(site);
            var root = await _paths.GetSitePathAsync(site);
            var channels = await _db.ChannelRepository.GetChannelsAsync(site.Id);
            var detailTemplate = await _db.TemplateRepository.GetTemplateByTemplateNameAsync(site.Id,
                TemplateType.ContentTemplate, "LONX · Detail");
            if (detailTemplate == null)
            {
                detailTemplate = new Template { SiteId = site.Id, TemplateName = "LONX · Detail",
                    TemplateType = TemplateType.ContentTemplate, RelatedFileName = "longxin-detail.html",
                    CreatedFileExtName = ".html" };
                detailTemplate.Id = await _db.TemplateRepository.InsertAsync(detailTemplate);
            }
            await _paths.WriteContentToTemplateFileAsync(site, detailTemplate,
                "<stl:longxin page=\"index.html\" detail=\"true\"></stl:longxin>", 0);
            var groups = new Dictionary<string, Channel>();
            foreach (var group in manifest["records"].Select(x => (string)x["group"]).Distinct())
            {
                var index = "lx-" + group;
                var channel = channels.FirstOrDefault(x => x.IndexName == index);
                if (channel == null)
                {
                    var id = await _db.ChannelRepository.InsertAsync(site.Id, site.Id, group, index,
                        string.Empty, 0, 0);
                    channel = await _db.ChannelRepository.GetAsync(id);
                    channel.IsCreateBanned = true;
                    await _db.ChannelRepository.UpdateAsync(channel);
                }
                groups[group] = channel;
                if (group.Contains("--list-") || group == "blog-catalog")
                {
                    channel.ContentTemplateId = detailTemplate.Id;
                    channel.ContentFilePathRule = "/longxin-{@contentId}.html";
                    channel.Set("LongxinDetailOnly", true);
                    channel.IsCreateBanned = false;
                    channel.FilePath = "/longxin-list-" + channel.Id + ".html";
                    await _db.ChannelRepository.UpdateAsync(channel);
                }
                var schema = manifest["records"].Where(x => (string)x["group"] == group)
                    .SelectMany(x => x["schema"]).GroupBy(x => (string)x["name"]).Select(x => x.First());
                var known = await _db.TableStyleRepository.GetTableStylesAsync(site.TableName,
                    new List<int> { channel.Id });
                foreach (var field in schema)
                {
                    var name = (string)field["name"];
                    if (name == "Title" || name == "ImageUrl" || name == "LinkUrl" || known.Any(x => x.AttributeName == name)) continue;
                    await _db.TableStyleRepository.InsertAsync(new List<int> { channel.Id }, new TableStyle {
                        TableName = site.TableName, RelatedIdentity = channel.Id, AttributeName = name,
                        DisplayName = name + " · " + (string)field["label"], InputType = InputType.TextArea });
                }
                foreach (var name in new[] { "LongxinHasDetail", "LongxinTags", "LongxinKeywords" })
                    if (!known.Any(x => x.AttributeName == name))
                        await _db.TableStyleRepository.InsertAsync(new List<int> { channel.Id }, new TableStyle {
                            TableName = site.TableName, RelatedIdentity = channel.Id, AttributeName = name,
                            DisplayName = name == "LongxinHasDetail" ? "详情完整状态" : name == "LongxinKeywords" ? "SEO 关键词" : "筛选标签（逗号分隔）", InputType = InputType.Text });
                if (!known.Any(x => x.AttributeName == "LongxinDetail"))
                    await _db.TableStyleRepository.InsertAsync(new List<int> { channel.Id }, new TableStyle {
                        TableName = site.TableName, RelatedIdentity = channel.Id, AttributeName = "LongxinDetail",
                        DisplayName = "独立详情正文（填写后启用详情入口）", InputType = InputType.TextEditor });
            }
            var byKey = existingRecords.Where(x => !string.IsNullOrEmpty(x.Source))
                .GroupBy(x => x.Source).ToDictionary(x => x.Key, x => x.First());
            var inserted = 0;
            var updated = 0;
            var order = manifest["records"].Count();
            foreach (var item in manifest["records"])
            {
                var key = (string)item["key"];
                var channel = groups[(string)item["group"]];
                var exists = byKey.TryGetValue(key, out var content);
                if (exists && !_update) continue;
                content ??= new Content();
                content.SiteId = site.Id;
                content.ChannelId = channel.Id;
                content.Source = key;
                content.Title = (string)item["title"];
                content.Body = (string)item["markup"];
                content.Checked = true;
                content.CheckedLevel = 1;
                content.Taxis = order--;
                content.Set("LongxinGroup", (string)item["group"]);
                content.Set("LongxinKind", (string)item["kind"]);
                foreach (var field in (JObject)item["values"])
                    content.Set(field.Key, field.Value.Type == JTokenType.Boolean ? (object)(bool)field.Value : (string)field.Value);
                if (exists) { await _db.ContentRepository.UpdateAsync(site, channel, content); updated++; }
                else { content.Id = await _db.ContentRepository.InsertAsync(site, channel, content); inserted++; }
            }
            foreach (var definition in manifest["forms"])
            {
                var title = (string)definition["key"];
                var form = await _db.FormRepository.GetByTitleAsync(site.Id, title);
                if (form != null) continue;
                form = new Form { SiteId = site.Id, Title = title, IsPrivate = true,
                    ListAttributeNames = "email,phone,message,SourcePage,Product", SuccessMessage = "Thank you. Your request has been received." };
                form.Set("LongxinFields", definition["fields"].ToString(Formatting.None));
                form.Id = await _db.FormRepository.InsertAsync(form);
                foreach (var field in definition["fields"].Concat(new JArray(
                    new JObject { ["name"] = "SourcePage", ["label"] = "来源页面" },
                    new JObject { ["name"] = "Product", ["label"] = "产品或资料" })))
                {
                    await _db.TableStyleRepository.InsertAsync(_db.FormRepository.GetRelatedIdentities(form.Id), new TableStyle {
                        TableName = _db.FormDataRepository.TableName, RelatedIdentity = form.Id,
                        AttributeName = (string)field["name"], DisplayName = (string)field["label"],
                        InputType = InputType.TextArea, List = true });
                }
            }
            // 原文件保持不变；复制资源和转换后的模板到站点目录。
            CopyTree(Path.Combine(source, "sg-assets"), Path.Combine(root, "sg-assets"), _update);
            CopyTree(Path.Combine(bundle, "pages"), Path.Combine(root, "include", "longxin", "pages"), _update);
            CopyTree(Path.Combine(bundle, "includes"), Path.Combine(root, "include", "longxin", "includes"), _update);
            var tools = Path.GetFullPath(Path.Combine(source, "..", "cms", "tools", "longxin"));
            File.Copy(Path.Combine(tools, "longxin.js"), Path.Combine(root, "sg-assets", "longxin.js"), true);
            File.Copy(Path.Combine(tools, "longxin.css"), Path.Combine(root, "sg-assets", "longxin.css"), true);
            await File.WriteAllTextAsync(Path.Combine(root, "404.html"),
                "<!doctype html><html lang=\"en-US\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Page not found | LONX Laser</title><main><h1>Page not found</h1><p>The page you requested is unavailable.</p><a href=\"/index.html\">Home</a> · <a href=\"/contact.html\">Contact us</a></main></html>");
            // 从混合脚本移除聊天和离线提交，保留图库和视频功能。
            var localScript = await File.ReadAllTextAsync(Path.Combine(source, "sg-assets", "sg-local.js"));
            var end = localScript.IndexOf("})();", StringComparison.Ordinal);
            await File.WriteAllTextAsync(Path.Combine(root, "sg-assets", "sg-local.js"), localScript.Substring(end + 5));
            foreach (var page in manifest["pages"])
            {
                var file = (string)page["file"];
                var name = "LONX · " + file;
                var template = await _db.TemplateRepository.GetTemplateByTemplateNameAsync(site.Id, TemplateType.FileTemplate, name);
                if (template != null && !_update) continue;
                template ??= new Template { SiteId = site.Id, TemplateName = name, TemplateType = TemplateType.FileTemplate };
                template.RelatedFileName = "longxin-" + file;
                template.CreatedFileFullName = file;
                template.CreatedFileExtName = ".html";
                if (template.Id == 0) template.Id = await _db.TemplateRepository.InsertAsync(template);
                else await _db.TemplateRepository.UpdateAsync(template);
                await _paths.WriteContentToTemplateFileAsync(site, template, "<stl:longxin page=\"" + file + "\"></stl:longxin>", 0);
            }
            _cache.Clear();
            await LongxinNavigation.OrganizeAsync(_db, site);
            _cache.Clear();
            await _create.ExecuteAsync(site.Id, CreateType.All, 0, 0, 0, 0);
            if (!string.IsNullOrEmpty(_package))
            {
                var package = Path.GetFullPath(_package);
                var export = new ExportObject(_paths, _db, new CacheUtils(_cache), site);
                // 原生导出保留目标已有文件；打包前显式刷新本站管理的资源与包含文件。
                foreach (var directory in new[] { "sg-assets", "include", "Template" })
                    CopyTree(Path.Combine(root, directory), Path.Combine(package, directory), true);
                Directory.CreateDirectory(package);
                File.Copy(Path.Combine(root, "404.html"), Path.Combine(package, "404.html"), true);
                await export.ExportFilesToSiteAsync(package, false, new[] { "sg-assets", "include", "Template" }, new[] { "404.html" }, true);
                var metadata = _paths.GetSiteTemplateMetadataPath(package, string.Empty);
                await export.ExportTemplatesAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.FileTemplate));
                await export.ExportConfigurationAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.FileConfiguration));
                await export.ExportTablesAndStylesAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.Table));
                await export.ExportSiteContentAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.SiteContent), true, true, new List<int>());
                // 不导出真实询盘；表单定义单独通过原生导出后清除提交项。
                await export.ExportFormsAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.Form));
                foreach (var xml in Directory.GetFiles(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.Form), "*.xml", SearchOption.AllDirectories))
                {
                    var document = System.Xml.Linq.XDocument.Load(xml);
                    document.Descendants().Where(x => x.Name.LocalName == "entry").Remove();
                    foreach (var count in document.Descendants().Where(x =>
                        x.Name.LocalName.EndsWith("TotalCount") || x.Name.LocalName.EndsWith("RepliedCount")))
                        count.Value = "0";
                    document.Save(xml);
                }
                XmlUtils.SaveAsXml(new SiteTemplate("LONX Laser English", string.Empty, string.Empty, "龙鑫英文站点，包含内容与 SQLite 安装说明"),
                    _paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.FileMetadata));
                _paths.CreateZip(package + ".zip", package);
            }
            await console.WriteSuccessAsync($"站点 {site.Id}：新增 {inserted}，更新 {updated}，生成 {manifest["pages"].Count()} 个页面。");
        }

        private static void CopyTree(string source, string destination, bool overwrite)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (overwrite || !File.Exists(target)) File.Copy(file, target, true);
            }
        }

        private async Task RestoreAsync(IConsoleUtils console)
        {
            var directory = Path.GetFullPath(_templateDirectory);
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
            if (_siteId == 0)
            {
                if ((await _db.SiteRepository.GetSiteIdsAsync()).Count > 0)
                    throw new InvalidOperationException("恢复需要空数据库，或通过 --site 指定空站点");
                var table = await _db.ContentRepository.CreateNewContentTableAsync();
                var admins = await _db.AdministratorRepository.GetUserIdsAsync();
                var (id, error) = await _db.SiteRepository.InsertSiteAsync(
                    new Channel { ChannelName = "首页", IndexName = "longxin-home" },
                    new Site { SiteName = "LONX Laser", Root = true, TableName = table,
                        SiteDir = string.Empty, SiteType = "Web" }, admins.First());
                if (id == 0) throw new InvalidOperationException(error);
                _siteId = id;
            }
            var site = await _db.SiteRepository.GetAsync(_siteId);
            if (site == null) throw new InvalidOperationException("目标站点不存在");
            var repo = await _db.ContentRepository.GetRepositoryAsync(site.TableName);
            if ((await repo.GetAllAsync(Q.Where(nameof(Content.SiteId), site.Id))).Count > 0)
                throw new InvalidOperationException("拒绝向非空站点恢复模板");
            var name = "LONX-restore-" + site.Id + "-" + Guid.NewGuid().ToString("N");
            CopyTree(directory, _paths.GetSiteTemplatesPath(name), false);
            var manager = new SiteTemplateManager(_paths, _db, new CacheUtils(_cache));
            await manager.ImportSiteTemplateToEmptySiteAsync(site, name, true, true, 1, Guid.NewGuid().ToString());
            _cache.Clear();
            site = await _db.SiteRepository.GetAsync(site.Id);
            await LongxinNavigation.OrganizeAsync(_db, site);
            _cache.Clear();
            await NativeEditorFields.ApplyAsync(_db, site);
            if (site.Get<bool>("LongxinUnifiedDetails")) await UpgradeTemplatesAsync(site);
            await _create.ExecuteAsync(site.Id, CreateType.All, 0, 0, 0, 0);
            await console.WriteSuccessAsync($"原生模板已恢复到站点 {site.Id}");
        }
    }
}
