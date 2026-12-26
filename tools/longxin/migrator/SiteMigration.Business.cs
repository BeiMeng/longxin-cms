using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Datory;
using Newtonsoft.Json.Linq;
using SSCMS.Core.Utils;
using SSCMS.Core.Utils.Serialization;
using SSCMS.Enums;
using SSCMS.Models;
using SSCMS.Utils;

namespace Longxin.Migration
{
    internal sealed partial class SiteMigration
    {
        private async Task ImportBusinessAsync(JObject manifest, string bundle)
        {
            Site site = _siteId > 0 ? await _db.SiteRepository.GetAsync(_siteId) : null;
            if (_siteId > 0 && site == null) throw new InvalidOperationException("指定站点不存在");
            foreach (var id in await _db.SiteRepository.GetSiteIdsAsync())
            {
                if (site != null) break;
                var existing = await _db.SiteRepository.GetAsync(id);
                if (existing.Get<bool>("LongxinManaged")) site = existing;
                else if (existing.Root) throw new InvalidOperationException("已有根站点，请指定空站点");
            }
            if (site == null)
            {
                var admins = await _db.AdministratorRepository.GetUserIdsAsync();
                var table = await _db.ContentRepository.CreateNewContentTableAsync();
                var (id, error) = await _db.SiteRepository.InsertSiteAsync(new Channel { ChannelName = "网站内容", IndexName = "longxin-home" },
                    new Site { SiteName = "LONX Laser", Root = true, SiteDir = "", SiteType = "Web", TableName = table }, admins.First());
                if (id == 0) throw new InvalidOperationException(error);
                site = await _db.SiteRepository.GetAsync(id);
            }
            var repo = await _db.ContentRepository.GetRepositoryAsync(site.TableName);
            await NativePublishing.CheckDisplaysAsync(_db, site);
            var oldRecords = await repo.GetAllAsync(Q.Where(nameof(Content.SiteId), site.Id));
            if (!site.Get<bool>("LongxinManaged") && oldRecords.Count > 0) throw new InvalidOperationException("只能导入空站点或已有龙鑫站点");
            var oldChannels = await _db.ChannelRepository.GetChannelsAsync(site.Id);
            var root = await _paths.GetSitePathAsync(site);
            // 所有固定内容已展开为 HTML；使用独立目录避免旧包含文件覆盖新版模板。
            var fixRecommendationScope = manifest["fixedRecommendations"] is JArray && !site.Get<bool>("LongxinPrimaryContentOnly");
            var unifiedDetails = (bool?)manifest["unifiedDetails"] == true;
            var upgradeDetailBindings = unifiedDetails && !site.Get<bool>("LongxinUnifiedDetails");
            CopyTree(Path.Combine(bundle, "business-pages"), Path.Combine(root, "include", "longxin-business", "pages"),
                _update || !site.Get<bool>("LongxinBusinessOnly") || fixRecommendationScope || upgradeDetailBindings);
            Directory.CreateDirectory(Path.Combine(root, "include", "longxin-business"));
            File.Copy(Path.Combine(bundle, "business.json"), Path.Combine(root, "include", "longxin-business", "business.json"), true);
            var source = (string)manifest["source"];
            CopyTree(Path.Combine(source, "sg-assets"), Path.Combine(root, "sg-assets"), _update);
            foreach (var name in new[] { "longxin.css", "longxin.js" })
            {
                await using var resource = typeof(SiteMigration).Assembly.GetManifestResourceStream(name)
                    ?? throw new InvalidOperationException($"缺少内嵌资源 {name}");
                await using var target = File.Create(Path.Combine(root, "sg-assets", name));
                await resource.CopyToAsync(target);
            }
            await File.WriteAllTextAsync(Path.Combine(root, "404.html"),
                "<!doctype html><html lang=\"en-US\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Page not found | LONX Laser</title><main><h1>Page not found</h1><p>The page you requested is unavailable.</p><a href=\"/index.html\">Home</a> · <a href=\"/contact.html\">Contact us</a></main></html>");
            var local = await File.ReadAllTextAsync(Path.Combine(source, "sg-assets", "sg-local.js"));
            await File.WriteAllTextAsync(Path.Combine(root, "sg-assets", "sg-local.js"), local.Substring(local.IndexOf("})();", StringComparison.Ordinal) + 5));

            var detail = await _db.TemplateRepository.GetTemplateByTemplateNameAsync(site.Id, TemplateType.ContentTemplate, "LONX · Detail");
            detail ??= new Template { SiteId = site.Id, TemplateType = TemplateType.ContentTemplate, TemplateName = "LONX · Detail", RelatedFileName = "longxin-detail.html", CreatedFileExtName = ".html" };
            if (detail.Id == 0) detail.Id = await _db.TemplateRepository.InsertAsync(detail);
            var detailShell = await File.ReadAllTextAsync(Path.Combine(root, "include", "longxin-business", "pages", "index.html"));
            var detailHtml = LongxinContentMigration.CreateDetailTemplate(detailShell);
            await _paths.WriteContentToTemplateFileAsync(site, detail, detailHtml, 0);
            var channels = new Dictionary<string, Channel>();
            foreach (var category in LongxinBusiness.Categories)
            {
                var channel = oldChannels.FirstOrDefault(x => x.IndexName == "lx-business-" + category.Key);
                if (channel == null)
                {
                    var id = await _db.ChannelRepository.InsertAsync(site.Id, site.Id, category.Value, "lx-business-" + category.Key, "", 0, detail.Id);
                    channel = await _db.ChannelRepository.GetAsync(id);
                }
                channel.ChannelName = category.Value;
                channel.ContentTemplateId = detail.Id;
                channel.ContentFilePathRule = "/longxin-{@contentId}.html";
                channel.IsCreateBanned = category.Key == "download";
                channel.Set("LongxinBusinessKind", category.Key);
                channel.ParentId = site.Id;
                channel.ParentsPath = new List<int> { site.Id }; channel.ParentsCount = 1;
                channel.Taxis = channels.Count + 2;
                await _db.ChannelRepository.UpdateAsync(channel);
                channels[category.Key] = channel;
                await _db.TableStyleRepository.DeleteAllAsync(site.TableName, new List<int> { channel.Id });
                var fields = new List<(string Name, string Label, InputType Type)> {
                    ("Title", category.Key == "product" ? "产品型号" : category.Key == "download" ? "资料名称" : "标题", InputType.Text),
                    ("ImageUrl", category.Key == "product" ? "产品图片" : "封面图片", InputType.Image),
                    ("Summary", "摘要", InputType.TextArea)
                };
                if (category.Key != "download") fields.AddRange(new[] {
                    ("Body", category.Key == "product" ? "产品详情" : "正文", InputType.TextEditor),
                    ("VideoUrl", category.Key == "product" ? "产品视频" : "视频", InputType.Video),
                    ("FileUrl", category.Key == "product" ? "产品资料" : "附件", InputType.File)
                });
                if (category.Key == "product") fields.AddRange(new[] {
                    ("SubTitle", "产品名称", InputType.Text), ("LongxinRange", "加工范围", InputType.Text),
                    ("LongxinRange2", "补充规格", InputType.Text)
                });
                if (category.Key == "download") fields.Add(("FileUrl", "下载文件", InputType.File));
                if (category.Key == "blog") fields.Add(("LongxinTags", "分类标签（逗号分隔）", InputType.Text));
                if (category.Key == "product" || category.Key == "download") fields.Add(("LongxinCategory", "分类", InputType.SelectOne));
                foreach (var field in fields)
                {
                    var style = new TableStyle { TableName = site.TableName, RelatedIdentity = channel.Id,
                        AttributeName = field.Name, DisplayName = field.Label, InputType = field.Type };
                    if (field.Name == "LongxinCategory")
                        style.Items = (category.Key == "product" ? new[] { ("tube", "管材切割机"), ("sheet", "板材切割机"), ("combined", "板管一体机"), ("welding", "手持焊接机"), ("profile", "型材切割机") } :
                            new[] { ("sheet", "板材产品资料"), ("catalog", "产品手册及其他资料") })
                            .Select((x, i) => new SSCMS.Configuration.InputStyleItem { Value = x.Item1, Label = x.Item2, Selected = i == 0 }).ToList();
                    await _db.TableStyleRepository.InsertAsync(new List<int> { channel.Id }, style);
                }
            }
            var byKey = oldRecords.Where(x => !string.IsNullOrEmpty(x.Source)).GroupBy(x => x.Source).ToDictionary(x => x.Key, x => x.First());
            var keep = new HashSet<int>(); var order = manifest["records"].Count();
            foreach (var item in manifest["records"])
            {
                var key = (string)item["key"]; var kind = (string)item["kind"];
                var exists = byKey.TryGetValue(key, out var content);
                if (!exists && item["legacyId"] != null)
                {
                    var previous = oldRecords.FirstOrDefault(x => x.Id == (int)item["legacyId"]);
                    if (previous != null) content = new Content { Id = previous.Id, Guid = previous.Guid,
                        CreatedDate = previous.CreatedDate, AdminId = previous.AdminId, Author = previous.Author };
                }
                content ??= new Content();
                if (!exists || _update)
                {
                    foreach (var field in (JObject)item["values"])
                        if (field.Key != "AddDate") content.Set(field.Key, field.Value.ToString());
                    content.Body = (string)item["values"]["Body"] ?? "";
                    if (DateTime.TryParse((string)item["values"]["AddDate"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) content.AddDate = date;
                    content.Taxis = order--;
                    content.Checked = true; content.CheckedLevel = 1;
                }
                content.SiteId = site.Id; content.ChannelId = channels[kind].Id; content.Source = key;
                if (unifiedDetails)
                {
                    content.TemplateId = 0;
                    if (content.Get<int>("LongxinUnifiedDetailVersion") < 1)
                    {
                        // 将旧模板中真实存在的附件或视频转入字段，不复制无效嵌入框。
                        var siteUrl = (await _paths.GetSiteUrlAsync(site, true)).TrimEnd('/');
                        foreach (var field in new[] { "VideoUrl", "FileUrl" })
                        {
                            var seed = (string)item["values"][field];
                            if (string.IsNullOrEmpty(content.Get<string>(field)) && !string.IsNullOrEmpty(seed))
                                content.Set(field, _paths.GetVirtualUrl(site, siteUrl + "/" + seed.TrimStart('@', '/')));
                        }
                        content.Set("LongxinUnifiedDetailVersion", 1);
                    }
                }
                if (!exists || _update || content.Get<int>("LongxinNativeContentVersion") < 1)
                {
                    var siteUrl = await _paths.GetSiteUrlAsync(site, true);
                    LongxinContentMigration.PrepareContent(content, siteUrl);
                    content = await _paths.EncodeContentAsync(site, channels[kind], content);
                    content.Set("LongxinNativeContentVersion", 1);
                }
                if (content.Id > 0) await _db.ContentRepository.UpdateAsync(site, channels[kind], content);
                else content.Id = await _db.ContentRepository.InsertAsync(site, channels[kind], content);
                byKey[key] = content;
                keep.Add(content.Id);
            }
            if (unifiedDetails)
                foreach (var content in oldRecords.Where(x => !keep.Contains(x.Id) && x.TemplateId != 0 && channels.Values.Any(c => c.Id == x.ChannelId)))
                {
                    content.TemplateId = 0;
                    await _db.ContentRepository.UpdateAsync(site, channels.Values.First(x => x.Id == content.ChannelId), content);
                }
            // 收敛的旧记录已固化到模板并有数据库备份，不再保留成可配置内容。
            var legacyKeys = manifest["legacyKeys"].Values<string>().ToHashSet();
            // 清理旧版误将其他页面附件创建成的下载条目，不删除任何 PDF 文件。
            if (manifest["excludedDownloads"] is JArray excludedDownloads)
                legacyKeys.UnionWith(excludedDownloads.Values<string>());
            if (manifest["fixedRecommendations"] is JArray fixedRecommendations)
                legacyKeys.UnionWith(fixedRecommendations.Values<string>());
            var obsolete = oldRecords.Where(x => !keep.Contains(x.Id) && !string.IsNullOrEmpty(x.Source) && legacyKeys.Contains(x.Source)).Select(x => x.Id).ToList();
            if (obsolete.Count > 0) await repo.DeleteAsync(Q.Where(nameof(Content.SiteId), site.Id).WhereIn(nameof(Content.Id), obsolete));
            foreach (var oldChannel in oldChannels.Where(x => x.Id != site.Id && !channels.Values.Any(y => y.Id == x.Id)))
            {
                if (oldChannel.IndexName?.StartsWith("lx-") != true) continue;
                var remaining = await repo.CountAsync(Q.Where(nameof(Content.ChannelId), oldChannel.Id));
                if (remaining > 0) throw new InvalidOperationException("发现未归类的用户内容，保留原栏目：" + oldChannel.ChannelName);
                await _db.TableStyleRepository.DeleteAllAsync(site.TableName, new List<int> { oldChannel.Id });
            }
            var oldIds = oldChannels.Where(x => x.Id != site.Id && x.IndexName?.StartsWith("lx-") == true && !channels.Values.Any(y => y.Id == x.Id)).Select(x => x.Id).ToList();
            if (oldIds.Count > 0) await new Repository<Channel>(_db.ChannelRepository.Database).DeleteAsync(Q.WhereIn(nameof(Channel.Id), oldIds));
            var home = await _db.ChannelRepository.GetAsync(site.Id);
            home.ChannelName = "网站内容";
            home.ChildrenCount = channels.Count + oldChannels.Count(x =>
                x.ParentId == site.Id && x.IndexName?.StartsWith("lx-") != true);
            home.IsAllContents = false;
            home.Taxis = 1;
            await _db.ChannelRepository.UpdateAsync(home);
            site.Set("LongxinManaged", true); site.Set("LongxinBusinessOnly", true);
            if (unifiedDetails) site.Set("LongxinUnifiedDetails", true);
            if (manifest["fixedRecommendations"] is JArray) site.Set("LongxinPrimaryContentOnly", true);
            site.IsCreateWithJQuery = false;
            await _db.SiteRepository.UpdateAsync(site);

            _cache.Clear();
            await NativeEditorFields.ApplyAsync(_db, site);

            foreach (var definition in manifest["forms"])
            {
                var key = (string)definition["key"];
                var title = (string)definition["title"] ?? key;
                var existing = await _db.FormRepository.GetByTitleAsync(site.Id, key) ??
                    await _db.FormRepository.GetByTitleAsync(site.Id, title);
                if (existing != null)
                {
                    existing.Title = title;
                    existing.Description = (string)definition["description"] ?? existing.Description;
                    existing.Set("LongxinFormKey", key);
                    await _db.FormRepository.UpdateAsync(existing);
                    continue;
                }
                var form = new Form { SiteId = site.Id, Title = title, Description = (string)definition["description"],
                    IsPrivate = true, ListAttributeNames = "email,phone,message,SourcePage,Product" };
                form.Set("LongxinFormKey", key);
                form.Set("LongxinFields", definition["fields"].ToString());
                form.Id = await _db.FormRepository.InsertAsync(form);
                foreach (var field in definition["fields"].Concat(new JArray(new JObject { ["name"] = "SourcePage", ["label"] = "来源页面" },new JObject { ["name"] = "Product", ["label"] = "产品或资料" })))
                    await _db.TableStyleRepository.InsertAsync(_db.FormRepository.GetRelatedIdentities(form.Id), new TableStyle {
                        TableName = _db.FormDataRepository.TableName, RelatedIdentity = form.Id, AttributeName = (string)field["name"],
                        DisplayName = (string)field["label"], InputType = InputType.TextArea, List = true });
            }
            foreach (var page in manifest["pages"])
            {
                var file = (string)page["file"]; var name = "LONX · " + file;
                // 四个旧详情只作为导入源，不再生成独立文件模板。
                if (!NativeListTemplates.Pages.Contains(file)) continue;
                var template = await _db.TemplateRepository.GetTemplateByTemplateNameAsync(
                    site.Id, TemplateType.FileTemplate, name);
                if (template == null && unifiedDetails && NativePublishing.IsManaged(file))
                    template = await _db.TemplateRepository.GetTemplateByTemplateNameAsync(
                        site.Id, NativePublishing.TargetType(file), name);
                template ??= new Template { SiteId = site.Id, TemplateType = TemplateType.FileTemplate, TemplateName = name, RelatedFileName = "longxin-" + file, CreatedFileFullName = file, CreatedFileExtName = ".html" };
                if (template.Id == 0) template.Id = await _db.TemplateRepository.InsertAsync(template);
                var current = await _paths.GetTemplateContentAsync(site, template);
                if (string.IsNullOrWhiteSpace(current) || current.Trim() == NativeListTemplates.Legacy(file) || _update)
                    await _paths.WriteContentToTemplateFileAsync(site, template,
                        NativeListTemplates.Layout(await NativeListTemplates.LoadAsync(root, file), file), 0);
            }
            _cache.Clear();
            await GenerateBusinessAsync(site, unifiedDetails);
            if (!string.IsNullOrEmpty(_package)) await ExportBusinessAsync(site, root);
            Console.WriteLine($"业务后台已收敛为 5 类，导入 {keep.Count} 条业务内容，清理 {obsolete.Count} 条旧迁移记录。");
        }

        private async Task UpgradeTemplatesAsync(Site site)
        {
            var files = await _db.TemplateRepository.GetTemplatesByTypeAsync(site.Id, TemplateType.FileTemplate);
            var detail = await _db.TemplateRepository.GetTemplateByTemplateNameAsync(
                site.Id, TemplateType.ContentTemplate, "LONX · Detail");
            if (detail == null) throw new InvalidOperationException("未找到龙鑫详情模板");
            var root = await _paths.GetSitePathAsync(site);
            var changes = new List<(Template Template, string Original, string Updated)>();
            foreach (var template in files.Where(f => f.RelatedFileName?.StartsWith("longxin-") == true)
                         .Prepend(detail))
            {
                var current = await _paths.GetTemplateContentAsync(site, template);
                if (string.IsNullOrWhiteSpace(current))
                    throw new InvalidOperationException($"模板为空，请核对 {template.RelatedFileName} 挂载");
                var page = template.RelatedFileName.Substring("longxin-".Length);
                var html = current;
                if (NativeListTemplates.Pages.Contains(page) && current.Trim() == NativeListTemplates.Legacy(page))
                    html = await NativeListTemplates.LoadAsync(root, page);
                if (html.Contains("longxin-detail-article"))
                    html = LongxinContentMigration.UpgradeDetailImage(html);
                if (template == detail) html = LongxinContentMigration.DetailCanonical(html);
                html = NativeListTemplates.Layout(html, page);
                html = NativeListTemplates.DynamicMenu(html, page);
                if (current != html) changes.Add((template, current, html));
            }

            var menu = Path.Combine(root, NativeListTemplates.MenuFile);
            if (!File.Exists(menu))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(menu));
                await File.WriteAllTextAsync(menu + ".tmp", NativeListTemplates.MenuPanels());
                File.Move(menu + ".tmp", menu);
            }
            foreach (var (template, original, html) in changes)
            {
                await _db.TemplateLogRepository.InsertAsync(new TemplateLog
                {
                    SiteId = site.Id, TemplateId = template.Id,
                    TemplateContent = original, ContentLength = original.Length
                });
                var path = await _paths.GetTemplateFilePathAsync(site, template);
                var temp = path + ".upgrade.tmp";
                await File.WriteAllTextAsync(temp, html);
                File.Move(temp, path, true);
            }
            _cache.Clear();
        }

        private static readonly Dictionary<string, string> RetiredPages = new()
        {
            ["products-lx-f16.html"] = "business-product-56a006b2a588ee04",
            [LongxinPublishing.MetalexPage] = "business-news-d97976eeab6bcec6",
            ["reduce-dross-inside-laser-cut-tubes.html"] = "business-blog-7e103aca893aebee",
            ["customer-case-oval-tube-laser-cutting-furniture-lx-k12max.html"] =
                "business-case-7a225eee6bb9b936"
        };

        private async Task RetireAliasesAsync(Site site)
        {
            var root = await _paths.GetSitePathAsync(site);
            var files = await _db.TemplateRepository.GetTemplatesByTypeAsync(site.Id, TemplateType.FileTemplate);
            var channels = await _db.ChannelRepository.GetChannelsAsync(site.Id);
            var removed = new List<(Template Template, string Html, string Path)>();
            foreach (var (page, source) in RetiredPages)
            {
                var path = Path.Combine(root, page);
                var template = files.SingleOrDefault(t => t.RelatedFileName == "longxin-" + page ||
                    t.CreatedFileFullName?.TrimStart('@', '~', '/') == page);
                if (template == null && !File.Exists(path)) continue;
                var html = template == null ? null : await _paths.GetTemplateContentAsync(site, template);
                if (template == null || template.TemplateName != "LONX · " + page ||
                    template.RelatedFileName != "longxin-" + page ||
                    template.CreatedFileFullName?.TrimStart('@', '~', '/') != page ||
                    channels.Any(c => c.FilePath?.TrimStart('@', '~', '/') == page) ||
                    LongxinPublishing.BoundSource(html ?? "") != source)
                    throw new InvalidDataException($"旧详情绑定不符合预期，保留文件并停止升级：{page}");
                if (File.Exists(path))
                {
                    var output = await File.ReadAllTextAsync(path);
                    if (!string.IsNullOrWhiteSpace(output) && !output.Contains("longxin-detail-article"))
                        throw new InvalidDataException($"请先核对自定义旧详情文件：{page}");
                }
                removed.Add((template, html, path));
            }
            foreach (var (template, html, path) in removed)
            {
                await _db.TemplateLogRepository.InsertAsync(new TemplateLog
                {
                    SiteId = site.Id, TemplateId = template.Id,
                    TemplateContent = html, ContentLength = html.Length
                });
                File.Delete(path);
                await _db.TemplateRepository.DeleteAsync(_paths, site, template.Id);
            }

            // 只清理带有原始来源占位符的工作副本，保留静态源站与导入清单。
            foreach (var (page, source) in RetiredPages)
            {
                var shell = Path.Combine(root, "include", "longxin-business", "pages", page);
                if (File.Exists(shell) && (await File.ReadAllTextAsync(shell)).Contains($"@@BODY:{source}@@"))
                    File.Delete(shell);

                var legacy = Path.Combine(root, "include", "longxin", "pages", page);
                if (!File.Exists(legacy)) continue;
                var text = await File.ReadAllTextAsync(legacy);
                if (text.Contains("@@LX:") && text.Contains("@@INCLUDE:header-"))
                    File.Delete(legacy);
            }

            // 跨站恢复会重排编号，只按专用标记清除历史跳转文件。
            foreach (var path in Directory.EnumerateFiles(root, "longxin-*.html"))
            {
                using var reader = File.OpenText(path);
                var firstLine = await reader.ReadLineAsync();
                reader.Close();
                if (firstLine?.StartsWith("<!doctype html><!--longxin-metalex-alias-->") == true)
                    File.Delete(path);
            }
        }

        private const int TemplateVersion = 13;
        private const string VersionKey = "LongxinTemplateVersion";

        private static async Task CheckTemplatesAsync(string root)
        {
            var directory = Path.Combine(root, "Template");
            foreach (var path in Directory.EnumerateFiles(directory, "longxin-*.html", SearchOption.AllDirectories))
                NativeListTemplates.RequireNative(await File.ReadAllTextAsync(path), Path.GetRelativePath(root, path));

            var menu = Path.Combine(root, NativeListTemplates.MenuFile);
            if (File.Exists(menu))
                NativeListTemplates.RequireNative(await File.ReadAllTextAsync(menu), NativeListTemplates.MenuFile);
        }

        private async Task GenerateBusinessAsync(Site site, bool unifiedDetails, bool restoring = false)
        {
            if (unifiedDetails)
            {
                await NativePublishing.CheckDisplaysAsync(_db, site);
                InstallPublishing();
                await UpgradeTemplatesAsync(site);
                await NativePublishing.ApplyAsync(_db, _paths, site, restoring);
                await RetireAliasesAsync(site);
                _cache.Clear();
            }
            await CheckTemplatesAsync(await _paths.GetSitePathAsync(site));
            await _create.ExecuteAsync(site.Id, CreateType.All);
            // 生成失败时保留原版本，下次启动可重试。
            if (unifiedDetails && site.Get<int>(VersionKey) < TemplateVersion)
            {
                site.Set(VersionKey, TemplateVersion);
                await _db.SiteRepository.UpdateAsync(site);
            }
        }

        private async Task UpgradeManagedSitesAsync()
        {
            foreach (var id in await _db.SiteRepository.GetSiteIdsAsync())
            {
                var site = await _db.SiteRepository.GetAsync(id);
                if (!site.Get<bool>("LongxinManaged")) continue;
                if (!site.Get<bool>("LongxinUnifiedDetails"))
                    throw new InvalidOperationException($"站点 {id} 仍使用旧模型，请先完成统一详情迁移");
                var version = site.Get<int>(VersionKey);
                await NativePublishing.CheckDisplaysAsync(_db, site);
                if (version == TemplateVersion) InstallPublishing();
                if (version >= TemplateVersion)
                    await CheckTemplatesAsync(await _paths.GetSitePathAsync(site));
                var added = await NativeEditorFields.ApplyAsync(_db, site);
                if (added > 0) Console.WriteLine($"站点 {id} 已补充 {added} 项原生字段配置。");
                if (version >= TemplateVersion)
                {
                    Console.WriteLine($"龙鑫站点 {id} 模板版本 {version}，跳过升级。");
                    continue;
                }

                await GenerateBusinessAsync(site, true);
                Console.WriteLine($"龙鑫站点 {id} 模板已升级至版本 {TemplateVersion}。");
            }
        }

        private async Task UpgradeDetailImagesAsync(Site site)
        {
            await CheckTemplatesAsync(await _paths.GetSitePathAsync(site));
            var detail = await _db.TemplateRepository.GetTemplateByTemplateNameAsync(
                site.Id, TemplateType.ContentTemplate, "LONX · Detail");
            if (detail == null) throw new InvalidOperationException("未找到龙鑫详情模板");
            var files = await _db.TemplateRepository.GetTemplatesByTypeAsync(site.Id, TemplateType.FileTemplate);
            var changes = new List<(Template Template, string Original, string Updated)>();
            var templates = files.Where(x => x.RelatedFileName?.StartsWith("longxin-") == true);
            foreach (var template in templates.Prepend(detail))
            {
                var html = await _paths.GetTemplateContentAsync(site, template);
                if (string.IsNullOrWhiteSpace(html))
                    throw new InvalidOperationException($"模板为空或不存在：{template.RelatedFileName}");
                if (template != detail && !html.Contains("longxin-detail-article")) continue;
                var upgraded = LongxinContentMigration.UpgradeDetailImage(html);
                if (!LongxinContentMigration.HasProductImageRule(upgraded))
                    throw new InvalidOperationException($"请核对自定义详情模板：{template.RelatedFileName}");
                if (html != upgraded) changes.Add((template, html, upgraded));
            }
            foreach (var (template, original, _) in changes)
            {
                await _db.TemplateLogRepository.InsertAsync(new TemplateLog
                {
                    SiteId = site.Id, TemplateId = template.Id,
                    TemplateContent = original, ContentLength = original.Length
                });
            }
            foreach (var (template, _, upgraded) in changes)
            {
                // 同目录原子替换，避免容器重启时留下只写了一半的模板。
                var path = await _paths.GetTemplateFilePathAsync(site, template);
                var temp = path + ".upgrade.tmp";
                await File.WriteAllTextAsync(temp, upgraded);
                File.Move(temp, path, true);
            }
            _cache.Clear();
            await _create.ExecuteAsync(site.Id, CreateType.All, 0, 0, 0, 0);
            Console.WriteLine($"已升级 {changes.Count} 个详情模板并重新生成页面。");
        }

        private async Task ExportBusinessAsync(Site site, string root)
        {
            var package = Path.GetFullPath(_package);
            Directory.CreateDirectory(package);
            CopyTree(Path.Combine(root, "sg-assets"), Path.Combine(package, "sg-assets"), true);
            CopyTree(Path.Combine(root, "include", "longxin-business"), Path.Combine(package, "include", "longxin-business"), true);
            CopyTree(Path.Combine(root, "Template"), Path.Combine(package, "Template"), true);
            File.Copy(Path.Combine(root, "404.html"), Path.Combine(package, "404.html"), true);
            var export = new ExportObject(_paths, _db, new CacheUtils(_cache), site);
            Directory.CreateDirectory(_paths.GetSiteTemplateMetadataPath(package, ""));
            await export.ExportTemplatesAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.FileTemplate));
            await export.ExportConfigurationAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.FileConfiguration));
            await export.ExportTablesAndStylesAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.Table));
            await export.ExportSiteContentAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.SiteContent), true, true, new List<int>());
            await export.ExportFormsAsync(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.Form));
            foreach (var xml in Directory.GetFiles(_paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.Form), "*.xml", SearchOption.AllDirectories))
            {
                var doc = XDocument.Load(xml); doc.Descendants().Where(x => x.Name.LocalName == "entry").Remove();
                foreach (var count in doc.Descendants().Where(x => x.Name.LocalName.EndsWith("TotalCount") || x.Name.LocalName.EndsWith("RepliedCount"))) count.Value = "0";
                doc.Save(xml);
            }
            XmlUtils.SaveAsXml(new SiteTemplate("LONX Laser English", "", "", "固定页面模板与五类业务内容"), _paths.GetSiteTemplateMetadataPath(package, DirectoryUtils.SiteFiles.SiteTemplates.FileMetadata));
            _paths.CreateZip(package + ".zip", package);
        }

        private static void CopyTree(string source, string destination, bool overwrite)
        {
            var relative = Path.GetRelativePath(source, destination);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException("复制目标不能位于源目录内");
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (overwrite || !File.Exists(target)) File.Copy(file, target, true);
            }
        }

        private async Task RestoreAsync()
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
            await GenerateBusinessAsync(site, site.Get<bool>("LongxinUnifiedDetails"), restoring: true);
            Console.WriteLine($"原生模板已恢复到站点 {site.Id}");
        }
    }
}
