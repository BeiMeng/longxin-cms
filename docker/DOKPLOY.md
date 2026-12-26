# GitHub 与 Dokploy 部署龙鑫站点

## 部署方式

以 `cms/` 为 Git 仓库根目录。GitHub 保存源码，Dokploy 通过仓库根目录的
`Dockerfile` 构建本项目的镜像；站点数据通过服务器持久化目录单独迁移。
当前方案适用于单台 Linux x64 服务器、一个应用副本、SQLite。
不要直接使用官方 `sscms/core` 镜像：龙鑫模板依赖本项目扩展。

现有站点位于 `artifacts/longxin-runtime/`，包含数据库、后台修改后的模板、
上传文件和生成页面。它被 `.gitignore` 排除，这是预期行为。
只拉取 GitHub 源码会得到一个待初始化的 CMS，不能代替迁移现有网站。

## 1. 提交 GitHub

先在 GitHub 创建一个空的私有仓库，不自动生成 README 或 LICENSE。
在本地 PowerShell 执行（仓库 URL 替换为实际地址）：

```powershell
Set-Location D:\soft\huangzong\cms\cms
git init -b main
git add .
git status --short
git diff --cached --stat
git diff --cached --name-only
```

核对暂存列表：不应包含 `artifacts/`、数据库、`local-admin.json`、
运行时 `sscms.json`、`key-*.xml`、`.env`、日志、`bin/`、`obj/`、`node_modules/`。
密钥还可能出现在源码或文档中，首次提交前也应检查这些文件。
确认后执行：

```powershell
git commit -m "chore: 准备龙鑫站点容器部署"
git remote add origin https://github.com/YOUR_ACCOUNT/YOUR_REPOSITORY.git
git push -u origin main
```

GitHub HTTPS 登录使用 Git Credential Manager 或个人访问令牌，不能使用账号密码；
不要将令牌写入 remote URL。此工作区原本没有 Git 元数据，上述操作将创建新历史。

## 2. 迁移现有站点

先在运行站点的终端按 Ctrl+C 停止本地服务，确认没有其他进程继续写入同一数据库。
停机期间同时备份数据库和 `wwwroot`，避免复制出不一致的数据。
若存在 SQLite 的 `-wal`、`-shm`、`-journal` 文件，先完成干净停机或使用 SQLite
备份工具生成一致快照；不要直接忽略它们并打包活动数据库。

```powershell
Set-Location D:\soft\huangzong\cms\cms
tar -czf artifacts/longxin-migration-private.tar.gz -C artifacts/longxin-runtime wwwroot database.sqlite sscms.json
scp artifacts/longxin-migration-private.tar.gz root@YOUR_SERVER:/root/
```

该文件含管理员数据库及密钥，只通过 SSH 等私密方式传输，不上传 GitHub。
迁移包保留后台账号、内容和询盘。前台审计可能留下 `SourcePage=/migration-audit`
的测试询盘，正式上线前在后台核对清理。

首次迁移到服务器的空目录（已有线上数据时不要重复覆盖）：

```bash
sudo install -d -m 700 /srv/longxin/import
sudo install -d -m 755 /srv/longxin/wwwroot
sudo install -d -m 700 /srv/longxin/config
sudo tar -xzf /root/longxin-migration-private.tar.gz -C /srv/longxin/import
sudo cp -a /srv/longxin/import/wwwroot/. /srv/longxin/wwwroot/
sudo cp -n /srv/longxin/import/database.sqlite /srv/longxin/wwwroot/sitefiles/database.sqlite
sudo cp -n /srv/longxin/import/sscms.json /srv/longxin/config/sscms.json
sudo chmod 600 /srv/longxin/config/sscms.json
```

**数据库路径在容器内会改变**：本地是运行目录下的 `database.sqlite`；
设置 `SSCMS_DATABASE_TYPE=SQLite` 后，代码固定使用
`/app/wwwroot/sitefiles/database.sqlite`，即上面的迁移目标。
这一模式下 `SSCMS_DATABASE_CONNECTION_STRING` 不能改写 SQLite 路径。
源数据库会留在 `import/` 作为初始备份。

## 3. 配置 Dokploy

Dokploy 必须已安装在目标服务器。进入 `Git`，创建并安装 GitHub App，
只授权目标仓库。创建项目和 `Application`，选择该仓库及 `main` 分支。

| 配置 | 值 |
| --- | --- |
| Build Type | `Dockerfile` |
| Dockerfile Path | `Dockerfile` |
| Docker Context Path | `.` |
| Docker Build Stage | 留空，默认使用最后阶段 `final` |
| Replicas | `1` |
| Update Config / Order | `stop-first` |

这里的路径以“仅把内层 `cms/` 上传为仓库根目录”为前提。
SQLite 和站点文件共用本机磁盘，更新时先停旧实例，避免两个实例同时生成页面。
先关闭自动部署，首次迁移验收完成后再开启。

在 `Environment` 设置运行时变量：

```dotenv
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://+:8080
SSCMS_DATABASE_TYPE=SQLite
SSCMS_SECURITY_KEY=REPLACE_WITH_EXISTING_SECURITY_KEY
```

将 `SSCMS_SECURITY_KEY` 替换为本地运行目录 `sscms.json` 中的 `SecurityKey`，
通过本地编辑器查看后填入 Dokploy，不要发到聊天或提交 Git。
迁移时保留原值，以便继续解密既有数据。不要在每次部署时随机生成新密钥。
这些变量用于运行容器，不需要作为 Docker Build Arguments 传入镜像。

在存储设置中添加两个 `Bind Mount`：

| 服务器路径 | 容器路径 | 用途 |
| --- | --- | --- |
| `/srv/longxin/wwwroot` | `/app/wwwroot` | 数据库、模板、附件、生成页面 |
| `/srv/longxin/config/sscms.json` | `/app/sscms.json` | CMS 系统配置，读写文件挂载 |

必须先创建服务器上的配置文件，否则文件挂载可能被识别为目录。
不要把整个 `/app` 挂载到宿主机，否则会遮住新镜像的程序集。
当前镜像使用默认 root 身份启动；如果以后改为非 root，应同步调整目录权限。
多节点环境必须固定到持有上述目录的节点；当前流程不适用于跨节点调度。

在 `Domains` 添加域名，容器端口填写 **`8080`**，容器协议为 HTTP，
DNS 指向服务器，外部 HTTPS 由 Dokploy/Traefik 提供。
应用无需直接将 8080、80 或 443 发布到宿主机公网。

配置完成再点击 Deploy。镜像启动会同步 `_wwwroot` 中的后台资源；
业务模板来自迁移目录，源码镜像不包含龙鑫数据库和运行数据。

## 4. 验收及后续更新

### 已部署站点的原生编辑器配置和模板升级

继续使用原有挂载、`SSCMS_DATABASE_TYPE=SQLite` 和原有 `SSCMS_SECURITY_KEY`。
保持单副本和 `stop-first`，不要覆盖 Dokploy 的默认启动命令。更新前备份
`wwwroot` 和 `config`，确认数据库及模板挂载正确。不要重新导入首次迁移包。

推送到 `main` 后，已启用自动部署的应用会构建新镜像。未启用时点击 Deploy。
本地可按 [P8 隔离回归流程](../docs/refactor/16-全站回归验收.md) 验证容器启动和重启。
脚本创建临时 SQLite 副本，使用本机随机端口，不需要 Dokploy 凭据。

镜像将独立迁移工具发布到 `/opt/longxin-migrator`，由工具自动安装配套发布插件。
如有自定义启动命令，请同步替换旧版 `/opt/longxin-cli` 路径及参数。
官方 `SSCMS.Cli` 已移除本项目的 `longxin import` 扩展，自定义脚本请直接调用以下迁移程序。
镜像在启动 Web 前从 `/app` 执行以下命令，正常部署无需手工运行。

```sh
dotnet /opt/longxin-migrator/Longxin.Migrator.dll --auto-upgrade
```

启动命令先为同时标记 `LongxinManaged` 和 `LongxinBusinessOnly` 的站点补充原生栏目字段配置。
即使日志显示模板版本 13 跳过升级，字段检查仍会执行。标准五类站点首次通常补充 16 项，
再次运行不会重复写入。已有显式字段和继承样式会保留。字段迁移不需要执行整站生成。
新版 Web 已移除生成文件时重写产品菜单和详情的逻辑。旧站必须配套升级模板。
若设置 `LONGXIN_AUTO_UPGRADE=0`，请先停站并备份数据库、配置及整个 `wwwroot`，
再从挂载正确的新版容器工作目录 `/app` 执行下面的命令，确认成功后再启动新版 Web。

```sh
dotnet /opt/longxin-migrator/Longxin.Migrator.dll --auto-upgrade
```

该命令检查所有受管站点。`--upgrade-editor-fields` 只处理字段，不能代替模板升级。
旧片段模型需先升级到五类业务模型。

模板升级仅处理标记为 `LongxinManaged` 和 `LongxinUnifiedDetails` 的站点。
版本 1 对通用详情模板及旧网址的详情模板进行检查，先把待修改模板的原文写入
SSCMS 模板修订历史，再逐个替换封面标签。新闻、博客和客户案例保留正文图片，
产品保留主图。版本 2 在生成页面时按现有产品分类更新顶部菜单。
版本 3 统一产品总览、分类列表和详情页。未填写正文的产品仅在分类页展示卡片。
版本 4 同步新闻日期、下载分组和下线状态，修复缺失的博客封面、产品推荐及联系链接。
版本 5 把标准新闻页入口替换为原生 STL 列表，先保存模板修订历史。
版本 6 转换客户案例、博客及下载中心。
版本 7 转换产品总览和五个分类页，版本 8 转换首页、推荐及固定页面。
版本 9 将产品菜单、详情和询价预填移入模板。当前 Web 已移除 `stl:longxin`，仅迁移工具识别标准旧入口。
版本 11 的站点在自动升级时也会检查旧标签。检查失败时不要关闭自动升级绕过错误，
请先核对站点模型、挂载和提示的模板路径，见[官方模板解析说明](../docs/refactor/14-恢复官方模板解析.md)。
升级会保存被替换模板的修订历史，保留已有的 `include/longxin-business/product-menu.html`。
版本 10 将首页和五个业务列表从文件模板改为默认首页模板、栏目模板，并配置栏目变动生成页面。
保留原模板 ID、磁盘文件及网址。存在自定义首页、栏目模板或生成路径冲突时请先核对绑定。
版本 13 升级前停站备份数据库、整个 wwwroot 和配置文件，保留旧镜像。
保持默认入口和 `LONGXIN_AUTO_UPGRADE=1`。迁移工具自动部署 `Longxin.Publishing` 到
`/app/wwwroot/sitefiles/plugins/Longxin.Publishing`，入口通过启动参数启用插件，
不替换挂载的 sscms.json。如果原先禁用插件且另有插件，先核对其他插件再启用。
请勿清除 `wwwroot/sitefiles/.longxin-publishing` 中的待发布记录。

从版本 12 升级会将 7 个「展示 · …」栏目还原为独立文件模板，保留页面原网址。
如展示栏目含内容、回收站记录、子栏目或绑定冲突，会停止升级。先恢复备份或在旧版中
转移内容并核对模板绑定，再重新部署。首次升级会重新生成整站，后台日常仅维护五个业务栏目。
确认日志出现「龙鑫发布插件已启动」，并在生成队列完成后复查产品分类、菜单及推荐。
若发布失败，检查生成状态、容器日志和模板文件，修复后重新发布或重启容器。

版本 12 的旧地址清理仍然有效。
产品、新闻、博客和案例各有一个旧详情网址被移除。升级时核对来源绑定并记录模板修订，
清除对应旧静态页、带来源标记的工作副本和旧新闻跳转。正式详情的 canonical 指向自身编号页。
自定义旧页出现绑定冲突时先保留并核对文件。清空正文仍可能生成编号详情，列表使用无详情样式。

版本 11 将 12 个固定页和通用详情的产品菜单改为动态包含，移除产品变更后的历史详情批量生成。
请确认反向代理将 `POST /api/stl/actions/dynamic` 转发至同一站点的 Web 服务，保留站点密钥。
升级后刷新静态页面缓存，检查历史详情的菜单、联系页型号预填，并确认 `products-lx-f16.html` 返回 404。
如自行调整过菜单包含或询价脚本，先对照日志核对自定义模板。正式模板升级步骤见
[版本 11 发布说明](../docs/refactor/08-动态公共菜单.md)。
整站生成成功后才写入 `LongxinTemplateVersion=13`。回退需要配套恢复数据库、模板和镜像。
首次升级期间 Web 尚未监听 8080，健康检查需留出生成时间。

- 本次升级成功时日志出现「模板已升级至版本 13」。再次启动显示「跳过升级」。
- 如果两个挂载都为空，入口会走首次安装流程。已上线站点遇到安装向导时立即检查挂载。
- 模板缺失或无法识别时，先对照日志检查线上自定义标签。写入或生成失败时，
  容器退出，修复后重新启动即可重试。已替换的模板不会重复嵌套封面条件。
- 需要暂时停用升级时设置 `LONGXIN_AUTO_UPGRADE=0` 再部署。该开关不会撤销已完成的写入。
  回退需停机并恢复配套备份和镜像，
  注意先保存备份之后收到的询盘及内容变更。

自动升级仅执行源码中明确定义的版本变更。后续模板调整需添加对应的升级步骤和版本号。
无数据库记录的历史静态文件不会重新生成。不要将本地运行目录整体同步到服务器。

### 验收

- 查看构建与运行日志，确认监听 8080，且没有 SQLite 原生依赖加载错误。
- 访问首页、产品列表、新闻、博客、下载中心和详情，检查图片、视频、附件。
- 通过 `/ss-admin/` 使用原账号登录；若迁移现有站点却出现安装向导，先停服务，
  检查数据库位置、挂载和环境变量，不要重新安装覆盖现有业务数据。
- 检查后台站点地址是否仍指向本地，按域名调整并生成整站。
- 在后台保存一条可核对的修改，再重新部署，确认内容和附件仍然保留。
- 核对后台无测试账号或测试业务记录，按需修改管理员密码。

当前代码将 ASP.NET Core DataProtection 密钥写入 `/app/key-*.xml`，
本方案未持久化这些文件；容器替换后浏览器可能需要重新登录或刷新防伪令牌。
`SSCMS_SECURITY_KEY` 和 CMS 账号、内容不因此丢失。

验收后可启用 `main` 自动部署：推送源码会重新构建部署。
后台更新的业务内容不会反向提交到 GitHub；固定业务 HTML 位于持久化目录
`wwwroot/include/longxin-business/pages/`，应单独维护备份和发布。
`tools/longxin/build.py` 仍依赖仓库外的原静态站点，不能只从这个源码仓库重建原始资料包。

每次升级前停止应用并备份整个 `wwwroot` 与 `config`，再恢复应用。
定期把备份复制到其他机器或对象存储；同盘备份不能防止服务器丢失。
回退镜像不会回退数据库和模板，必要时应一起恢复升级前的数据备份。

## 本地验证记录（2026-11-15）

已执行 `docker build -t longxin-cms:dokploy-check .`，Linux x64 镜像构建成功。
使用独立的 `artifacts/dokploy-smoke/` 副本，通过 SQLite backup API 生成一致数据库快照，
没有让容器访问主站数据库。首页、后台入口、产品详情及安装状态接口均返回 200；
数据库下载地址 `/sitefiles/database.sqlite` 返回 404。
删除并重建容器后，首页仍返回 200，安装接口 `forbidden=true`，表明原数据库仍识别为已安装。
验证范围为构建、容器启动及 HTTP 检查，未在真实服务器执行部署或修改域名。

构建出现现有依赖警告：`MySqlConnector 2.3.7` 的 `NU1902`（GHSA-473q-m89c-ghf8），
以及 NPOI 要求确认 OSMF EULA 的提示。构建未因此失败；正式上线前应评估依赖升级及许可条款，
本次未自动接受许可或修改业务依赖。

## 官方参考

- [GitHub 连接](https://docs.dokploy.com/docs/core/github)
- [Dockerfile 构建](https://docs.dokploy.com/docs/core/applications/build-type)
- [应用高级设置](https://docs.dokploy.com/docs/core/applications/advanced)
- [域名配置](https://docs.dokploy.com/docs/core/domains)
