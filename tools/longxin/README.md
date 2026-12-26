# 龙鑫英文站点迁移与维护

GitHub 提交、现有站点迁移及 Dokploy 部署步骤见 [部署说明](../../docker/DOKPLOY.md)。

静态来源为 `sg-longxin-html-en-only`，运行于本项目扩展的 SSCMS / .NET 8，使用本地 SQLite。参考[官方企业站模板](https://github.com/siteserver/template-sandeep)的组织方式：固定页面布局、常规导航、页脚和公司介绍写入模板，日常更新的业务资料使用栏目与内容列表。

## 官方版兼容性核对

[版本 11 运行对照与迁移依赖](../../docs/refactor/11-官方版兼容性核对.md)记录了五类栏目、
独立文件页、空正文详情和旧网址在官方 7.4.0 下的行为。两个核对脚本仅用于临时副本。
[P7 官方发布与栏目树](../../docs/refactor/12-官方发布与栏目树.md)记录已恢复的行为。
[P7.4 业务辅助类迁移](../../docs/refactor/15-业务辅助类迁出核心.md)记录了当前源码差异和编译依赖。
六个业务辅助类已由 `Longxin.Migrator` 提供。表单模型仍有差异，当前继续使用配套 Web 和迁移工具。

## 独立迁移工具

从仓库根目录发布与 Web 同一版本的工具。运行 `run.py` 时会自动完成发布。

```powershell
dotnet publish tools/longxin/migrator/Longxin.Migrator.csproj -c Release -o artifacts/longxin-migrator
dotnet artifacts/longxin-migrator/Longxin.Migrator.dll --help
```

站点操作在含 `wwwroot` 和站点配置的运行目录执行，读取 `sscms.json` 和环境变量。
迁移工具使用项目内的 `SSCMS.Core`。`SSCMS.Cli` 已[恢复到官方版本](../../docs/refactor/13-恢复官方命令行工具.md)，
不再提供 `sscms longxin import`。使用上述独立工具执行站点迁移。
清单导入仅接受 `build.py` 生成的版本 2 统一详情清单，需保留清单所指向的静态资源目录。
跨机器恢复请使用解压后的模板包。导出时须用空目录或新路径，同名 ZIP 已存在时请换名。
参见[迁移范围与验收](../../docs/refactor/10-独立迁移工具.md)。

## 询盘保护评估

[八类表单与代理隔离验证](../../docs/refactor/09-询盘保护独立化评估.md)记录了当前版、官方对照版及模拟入口的差异。
验证脚本仅供本地评估，未替换现有保护，也不需要安装插件。

## 产品菜单、分类与详情

在「内容管理 → 产品」维护分类、标题、产品图片与正文。顶部 Products 菜单使用现有
`LongxinCategory` 字段，分类固定为板材、管材、型材、板管一体和手持焊接。
菜单、全部产品和五个分类列表都按后台排序展示已审核型号。每个型号在对应分类出现一次。
有正文的产品直达详情；无正文的产品通过 `#lx-model-内容ID` 定位到分类页中的产品卡片。
补充正文并发布后自动生成独立详情页，清空正文并发布后恢复卡片定位。手机折叠菜单提供五个分类入口。
产品详情页展示图片、名称、摘要、规格和正文，保留原生视频和附件链接。
卡片和详情页的询价按钮将选择的型号带入联系表单，不会自动提交。
版本 11 保存产品时仅生成或清理本条详情，不再因为页头菜单重建全部历史详情。
通用详情和 12 个固定页通过原生 `stl:dynamic` 加载公共菜单。桌面和移动导航共用一次请求。
关闭 JavaScript 时可使用产品总览入口；接口不可用时完整型号菜单和联系页自动预填不可用，
仍可手动填写留言。已打开的网页需刷新后读取最新型号。

## 首页与五类列表的原生发布配置

版本 10 使用 `Template/longxin-index.html` 作为默认首页模板。五个业务栏目分别绑定
`product.html`、`news.html`、`blog.html`、`customer-cases.html`、`download-center.html`。
沿用原有静态网址，模板文件仍在原位置。请在首页模板、栏目模板中维护这六页。
### 版本 13 独立发布插件

[升级、回退和回归验证](../../docs/refactor/17-独立发布插件.md)

标准站点保留产品、新闻、博客、客户案例和下载资料五个业务栏目。五个产品分类、3D 管材和
关于我们使用独立文件模板。产品只在「网站内容 → 产品」维护，分类由分类字段决定。
七个页面保留原有网址，计入全站 20 个独立文件模板。

迁移工具随构建带上 `plugins/Longxin.Publishing` 的程序集和包说明，首次导入、恢复与自动升级时
安装插件。本地使用运行目录的 `plugins/Longxin.Publishing`，自动将本地配置的
`IsDisablePlugins` 改为 `false`。容器使用 `wwwroot/sitefiles/plugins/Longxin.Publishing` 和启动参数。
如原来禁用了插件且存在其他插件，请先核对其来源和用途。不要只复制迁移工具的主 DLL。

版本 12 升级前检查每个展示栏目的实际绑定、子栏目、正常内容及回收站记录。
有冲突时升级停止，先备份并将误录的内容转移到业务栏目。仅解除旧展示栏目的生成关联，
保留其他自定义生成目标。跨站恢复按新站 ID 重建标准联动，请另行核对额外目标。

插件通过 `IPluginConfigureServices` 扩展 `ICreateManager`，仅处理已升级的受管站点及其业务栏目。
产品变更会生成产品总览、首页、其余四个业务栏目和上述七页；新闻、博客联动首页，
案例联动产品总览。七个文件模板中的推荐按引用的业务栏目更新。
页面渲染仍由 SSCMS 负责，手动整站生成使用官方流程。
插件在同一站点合并待发布项，生成期间再次保存会补生成。后台生成状态显示「业务内容及关联页面」。
异常最多尝试三次，失败后检查日志并修复模板，下次修改或重启时重试。
`wwwroot/sitefiles/.longxin-publishing/*.pending` 只保存待处理编号，随站点持久化。保持单实例部署。

版本 12 取消原站产品、新闻、博客、案例的四个独立详情模板和对应旧网址，
清理带迁移标记的旧新闻跳转和详情工作副本。导入仍从原始素材提取正文。
旧模板会写入模板修订记录。正式编号详情的 canonical 使用当前内容 ID。
升级前如发现旧页面的文件名、来源或页面结构不符合标准，请先核对自定义内容。

先停站备份整个站点和数据库，再按[部署说明](../../docker/DOKPLOY.md)执行配套升级。
原生配置及回归记录见 [P4.2](../../docs/refactor/06-原生栏目发布.md)。
方案对照见 [P4.3](../../docs/refactor/07-公共菜单与独立页面验证.md)，
正式接入及验收见 [版本 11](../../docs/refactor/08-动态公共菜单.md)。
`native_menu_audit.py` 默认验证当前版本，追加 `--official` 可在副本中使用官方程序集测试相同配置。

## 新闻、案例、博客与下载的原生列表模板

四个页面使用运行目录 `wwwroot/Template/longxin-页面名.html` 下的栏目模板。
源片段位于 `tools/longxin/templates/`，构建 迁移工具 时嵌入，原生标签在发布时读取已审核内容。
下载资料按 `LongxinCategory` 分组并读取附件，案例保留旧来源的国旗，新增案例不继承其他记录的国旗。
博客从原生卡片收集筛选数据，现有站点脚本负责每页 12 篇的分页、搜索与标签过滤。

`news.html` 使用 `wwwroot/Template/longxin-news.html` 中的原生 STL 标签生成。

导入与升级按旧页面的来源分组组装一次，日常发布直接从新闻栏目取已审核内容。
保留两条头条与原新闻顺序，METALEX 位于原稿末尾，新稿在其后按后台排序展示。
没有正文时禁用链接，没有封面时不输出图片，未填日期时不显示日期。每页 12 条。

旧站先备份模板和数据库，停站后用新版 迁移工具 在运行目录执行
`dotnet ../longxin-migrator/Longxin.Migrator.dll --auto-upgrade`。
版本 9 自动转换标准旧入口，并在修改模板前保存修订历史。无法识别的旧标签需先人工核对。
新版 Web 已移除生成时的菜单和详情重写，必须完成模板升级和整站生成后再启动。
首页推荐、产品总览、分类、公共菜单与详情均使用原生模板。
桌面和移动导航通过 `stl:include` 共用 `wwwroot/include/longxin-business/product-menu.html`。
修改公共菜单后需重新生成引用它的页面。

验收前构建 Release 版 迁移工具 与 admin-check，使用本地原版运行目录及 Playwright Chromium，
执行 `python tools/longxin/native_news_template_audit.py`。脚本对临时副本升级两次，
比较新闻页 375、1440 像素截图、四类卡片、产品目录及菜单，测试询价预填、博客筛选、分页、补正文和封面、清空、下线与复审。

## 后台维护范围

内容管理使用官方栏目树，打开后手动选择产品等业务栏目。站点设有五类业务栏目，每条记录代表一个完整的业务对象，不再把页面中的字句、按钮、图片拆成配置项。

| 分类 | 原始数据 | 日常维护内容 |
|---|---:|---|
| 产品 | 44 | 型号、名称、图片、规格、分类、详情正文、视频及产品资料 |
| 新闻 | 12 | 标题、封面、摘要、日期、正文、视频及附件 |
| 博客 | 90 | 标题、封面、摘要、标签、正文、视频及附件 |
| 客户案例 | 12 | 标题、封面、摘要、正文、视频及附件 |
| 下载资料 | 5 | 资料名称、封面、分类、下载文件 |

下载中心初始有五个条目，按后台当前分类和排序发布。新闻未填日期时隐藏日期，博客缺封面时显示默认图。管材目录等其他页面附件仍保留原文件和原有链接，不自动加入下载中心。

新闻后台包含原列表 11 条及原首页独有的完整 METALEX 新闻，共 12 条；客户案例仍为 12 条。首页独有的 MACTECH 新闻、三维切管页面独有的两条推荐案例仍固化为普通 HTML。METALEX 现已进入新闻主列表，其首页推荐与详情从同一条后台记录读取。产品 44 个型号来自全站八个产品相关页面，博客 90 条来自原站完整索引，博客首页每页显示 12 条。后台新增并发布的内容自动加入对应主列表。

询盘在原生「表单管理」中查看。八类原有表单继续保存提交内容，不发送邮件；PDF 直接下载；匿名请求无法读取询盘。

表单名称按实际业务显示为：通用联系咨询、产品目录申请、需求咨询、激光焊接机询价、管材切割机选型询价、常见问题咨询、博客邮件订阅、板材切割机选型询价。内部 `Longxin-*` 标识仅用于兼容前台提交，改名不改变表单 ID 或询盘归属。

首页介绍、公司信息、行业应用文案、服务说明、FAQ、联系方式、产品菜单以外的导航、页脚、法律文本、页面 SEO 和样式布局均为固定模板。英语为唯一前台语言，语言切换和在线聊天已移除。后台原生模板、系统管理入口仍供开发管理使用，不属于日常运营内容。

原始站点只提供 LX-F16、一篇新闻、一篇博客和一个案例的完整详情，其余记录的已知标题、图片、参数和索引全部保留，不虚构缺失正文。四篇原有详情与后续添加、补写的内容现在统一使用同一套原生文章模板。列表统一链接到 `longxin-<contentId>.html`；旧详情地址在版本 12 中已停用。未补正文的记录在列表只显示卡片，官方生成器仍可能输出编号详情页；下载记录直接链接文件。

新闻、博客和客户案例的封面用于列表和推荐卡片，详情页仅展示正文中插入的图片。产品详情页保留产品主图。

已部署旧模板的站点，先备份数据库和模板，在运行目录用新版 迁移工具 执行 `dotnet ../longxin-migrator/Longxin.Migrator.dll --upgrade-detail-images --site=1`，将 1 替换为实际站点 ID。命令匹配原有龙鑫封面标签、更新模板并重新生成整站，手工改写过的标签需单独核对。

正文、封面、视频和附件均由后台字段或正文控制；没有配置视频就不生成视频区域。旧案例模板中的无效视频嵌入框已移除，LX-F16 的真实视频和产品目录附件已保留在对应字段中。

新增内容可直接使用原生「添加」，不需要复制来源标识或技术模板。保存已审核内容后，按栏目配置更新主列表、关联栏目和编号详情。请等待生成队列完成。
下线后主列表移除对应记录，编号详情按官方规则处理。产品改分类后，新旧分类页都会自动更新。

## 日常新增与修改

运营人员只使用后台「内容管理」，不运行迁移脚本：选择对应分类，点击「添加」或编辑已有记录，
填写标题、封面和正文，通过编辑器的「上传图片／选择图片」插图，审核后发布。产品的正文名称为
「产品详情」，其他文章类名称为「正文」。下载资料填写「下载文件」，不需要正文。
补齐已有卡片时编辑原记录，避免重复添加。来源标识、图片虚拟路径和详情文件名均由系统处理。

迁移时将正文资源整理后交给原生 `EncodeContentAsync` 保存，与后台添加／修改使用同一套格式；
旧站的懒加载属性、响应式候选和重复 `noscript` 图片只在入库阶段清理。
运行时不在通用 `PathManager` 中增加站点专用逻辑。原有页面中的正文使用原生内容解码接口读取；
所有业务详情使用 `<stl:content type="Body">`、`{Content.Title}`、`<stl:file>` 等原生标签。
[P7.3 已移除自定义标签](../../docs/refactor/14-恢复官方模板解析.md)。官版解析器不支持 `stl:longxin`。
使用新 Web 前请先运行配套工具的 `--auto-upgrade`。若工具报告旧模型或无法转换的旧标签，
保留备份并先完成迁移。不要直接启动新版 Web 生成旧模板。

首次升级现有站点前停止服务并备份数据库及模板，然后发布 Web／迁移工具，执行下面「模板和重新导入」
中的导入命令，最后启动服务。导入会一次性转换已有业务记录，并保留运营人员修改过的正文；
再次导入不会重复编码内容。不要使用 `--update`，除非确实要恢复原稿。

## 原生编辑器字段升级

从旧定制编辑器升级到五类业务的原生编辑器时，先停站，备份数据库、配置和站点文件。
使用与新版 Web 同批构建的 迁移工具，在运行目录执行以下命令。将 1 替换为实际站点 ID。

```powershell
dotnet ../longxin-migrator/Longxin.Migrator.dll --upgrade-editor-fields --site=1 --preview
dotnet ../longxin-migrator/Longxin.Migrator.dll --upgrade-editor-fields --site=1
```

命令仅补充默认字段的空显示名配置，不重导业务数据，不修改已有样式。重复执行应补充 0 项。
启动新版 Web 前还需完成上面的模板升级。首次导入版本 2 清单、使用 迁移工具 恢复五类模板、Dokploy 自动升级
都会执行同一配置步骤。若只希望升级字段，请避免使用会重建栏目样式的 `--manifest`。
旧片段编辑器的逐条字段筛选已经移除，仍在使用片段模型的站点应先完成五类业务迁移。
带人工配置的额外字段可能重新可见，请检查原生栏目样式。隐藏字段不提供权限隔离。

详情与验证命令见 [原生编辑器迁移记录](../../docs/refactor/03-原生编辑器迁移.md)。

## 本地运行

在 `cms` 目录执行：

```powershell
python -m pip install -r tools/longxin/requirements.txt
python tools/longxin/run.py
```

前台 `http://127.0.0.1:5080/`，后台 `http://127.0.0.1:5080/ss-admin/`。首次通过原生安装接口创建管理员，随机凭据只保存在 `artifacts/longxin-runtime/local-admin.json`，不会打进模板包。已有数据库不重新初始化。

日常只启动已发布站点：

```powershell
cd artifacts/longxin-runtime
dotnet SSCMS.Web.dll --urls http://127.0.0.1:5080
```

## 模板和重新导入

升级后直接维护 `wwwroot/Template/longxin-*.html` 和 `wwwroot/Template/Content/longxin-detail.html`，修改后重新生成页面。
`wwwroot/include/longxin-business/pages/` 和同级 `business.json` 是导入和旧入口转换的输入，日常生成不再从这里读取布局。

```powershell
python tools/longxin/build.py
cd artifacts/longxin-runtime
dotnet ../longxin-migrator/Longxin.Migrator.dll --manifest=../longxin/manifest.json --package=../longxin-business-template
```

首次从旧版迁移前必须备份 SQLite。导入器将固定内容固化到模板，再删除已迁移的旧片段和旧栏目；保留管理员、表单及询盘。新版重复导入按业务来源标识识别，默认保留后台修改和固定 HTML 的手工调整，不重复添加。只有明确需要恢复静态原稿时才使用 `--update`，该选项会覆盖对应内容和模板。

输出 `artifacts/longxin-business-template/` 及同名 ZIP，包含固定页面、资源、五类业务内容、字段和八类表单定义，不含管理员口令、数据库及询盘条目。请使用配套 迁移工具 恢复。迁移工具及询盘处理仍依赖项目定制，尚未验证原版 SSCMS 独立运行。

在另一个已初始化 SQLite 的空运行目录恢复：

```powershell
dotnet ../longxin-migrator/Longxin.Migrator.dll --template=../longxin-business-template
```

也支持原生站点模板导入。恢复必须是空站点，栏目、内容、字段及表单需要一起导入。

## 验证

版本 13 在发布迁移工具后运行 `python tools/longxin/native_menu_audit.py`，
验证分类切换、自动发布、旧网址 404、菜单和询价预填。按顺序执行，避免占用同一端口。
使用未改动的版本 12 样本站 `artifacts/longxin-v12/runtime` 时，可运行
`python tools/longxin/native_plugin_audit.py` 验证升级保护、连续保存、重启、排序、重试和删除。
容器测试先执行 `docker build -t longxin-cms:v13-check .`，再运行
`python tools/longxin/native_container_audit.py`。
其余检查沿用 [P8 隔离回归流程](../../docs/refactor/16-全站回归验收.md)。
该流程覆盖五类栏目、真实编辑器、导入与恢复、容器重启及桌面和移动端页面。
历史统一详情包包含一条额外的案例测试正文，只用于验证兼容性，请勿直接用于上线。
下方历史脚本各自有不同的站点路径和端口，无需在 P8 前运行。

```powershell
python tools/longxin/admin_audit.py
python tools/longxin/body_images_audit.py
python tools/longxin/audit.py --output artifacts/longxin-business-audit
dotnet test tests/SSCMS.Core.Tests/SSCMS.Core.Tests.csproj -c Release --filter FullyQualifiedName~Longxin
```

`body_images_audit.py` 使用实际后台编辑器检查已有正文图片是否加载，不保存内容。
迁移后的正文、封面、视频和附件使用原生虚拟地址，编辑器和模板通过原生流程解析，
无需重新上传原图片。首次升级必须先完成内容转换，仅更新程序集不足以修复旧库。

`native_content_audit.py --temporary` 在 5090 端口自动启动临时副本。
不加参数时沿用 `artifacts/longxin-native-review/runtime` 的独立副本和 5084 端口。
脚本通过真实编辑页面验证产品、新闻、博客和案例的添加、插图、修改和下线，通过原生 API
验证下载资料上传、添加、修改与下线。该脚本会写入测试内容，不能用于业务站点。

仅限版本 11 及更早版本的 `unified_details_audit.py` 默认只读检查主站四个旧详情地址与原生详情在手机、桌面上的正文、图片、视频和附件一致性。`--exercise` 仅允许固定的 `artifacts/longxin-unified-details/runtime` 独立副本，用于验证修改正文、视频字段并手动生成旧地址后两个页面内容一致，不得对主站执行写入回归。

`business_publish_audit.py` 只对独立的 `artifacts/longxin-business-restore` 恢复环境执行，在 5082 端口通过真实后台 API 验证五类内容新增、修改、下线和自动发布。该脚本会创建测试内容，不要将其目标改成业务站点。前台审计会提交八条 `SourcePage=/migration-audit` 测试询盘，验收后按该标记清理。

升级前备份位于 `artifacts/longxin-backups/`。当前验证证据见 [VALIDATION.md](VALIDATION.md)。
