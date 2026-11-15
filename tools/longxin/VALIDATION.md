# 当前版本验证记录

验证日期：2026-11-15。当前后台范围为产品 44、新闻 12、博客 90、客户案例 12、下载资料 5，共 163 条业务记录。METALEX 完整新闻已转为普通后台记录；四篇原有完整详情与新增详情使用同一原生模板。

## 后台与固定模板

- 实际鉴权后的后台浏览器检查：五类内容总数分别为 44、12、90、12、5，产品编辑字段及页面无 JavaScript 异常。
- METALEX 已进入后台与新闻主列表。MACTECH、三维切管页面独有的两条案例仍为固定推荐，原始展示顺序保留。
- 四个旧详情地址通过原生 `stl:contents` 按来源定位后台记录，内部使用与 `longxin-<contentId>.html` 相同的原生内容模板，未硬编码数据库 ID。
- 产品、新闻、博客、案例均可维护正文、视频与附件。无效的旧案例视频嵌入框已移除；LX-F16 的真实视频、目录附件保留在字段中。
- 原有 162 条记录的 ID、标题、来源、正文及审核状态与升级前一致；仅新增 METALEX 完整新闻。最新备份位于 `artifacts/longxin-backups/20261115-211341-unified-details-primary`。

## 前台与来源核对

`scope_audit.py` 独立从原站 HTML、原博客索引建立来源清单：163 条可维护记录来源与数据库一致，无额外来源、重复来源键或错误栏目；三条固定推荐单独记录来源。

14 个展示分组检查通过，保留原卡片顺序，新闻列表末尾追加 METALEX。普通页面核对主要正文，四篇统一详情单独核对后台正文，避免将已移除的旧横幅、推荐区和占位视频误作正文。博客通过完整索引与分页核对。

`scope_browser_audit.py` 在 375/1440 像素下核对新闻 12 条、案例 12 条、下载 5 条、博客首屏 12 条，原卡片顺序及 METALEX 追加位置正确；博客索引共 90 条，分页正常。无脚本错误或横向溢出。

更新后的主站已完成 30 页 × 三种宽度的 90 次浏览器资源检查，全部通过。旧博客中的固定宽度视频和表格已在原生正文容器内响应式约束。

## 表单

八类表单为中文业务名称，原 ID、内部 `Longxin-*` 提交标识及询盘归属不变。此前八类实际提交、必填校验、重复回执和匿名读取隔离检查均通过；三个定向 Web 回归测试通过。测试询盘与临时验收会话已清理。

## 发布与恢复

Web 和 CLI 已使用当前源码发布，主站运行于 5080。独立恢复环境位于 `artifacts/longxin-unified-details/restore-runtime`，163 条业务内容和 8 类空表单恢复成功。新站点 ID 为 104，四篇旧详情正确定位到新的内容 ID。

当前模板包为 `artifacts/longxin-business-template.zip`，包含 163 条业务记录及固定推荐 HTML；不包含数据库、管理员凭据或询盘。八个 PDF 文件完整保留，下载管理和下载页面仍为原来的五项。

定向 Core 测试发现并通过 43 项。统一详情专项验证：四篇旧、新地址在两种宽度下内容和媒体一致；独立副本的四条原记录通过真实后台 API 修改正文和视频后，两种地址同步更新，再恢复原内容。重复导入后 163 条内容与媒体字段保持不变。

## 复查入口和证据

```powershell
python tools/longxin/admin_audit.py
python tools/longxin/scope_audit.py
python tools/longxin/scope_browser_audit.py
python tools/longxin/verify_restore.py
python tools/longxin/unified_details_audit.py
```

- `artifacts/longxin-business-admin/report.json`、`news-admin.png`、`cases-admin.png`：实际后台数量和截图。
- `artifacts/longxin-unified-details/primary-scope-report.json`：163 条内容、三条固定推荐及逐页核对。
- `scope-browser-report.json`：主列表的手机与桌面浏览器检查。
- `forms-report.json`、`forms.png`：表单中文名称和实际提交验证。
- `artifacts/longxin/manifest.json`：当前导入清单及三条固定推荐迁移标识。
- `artifacts/longxin-unified-details/primary/report.json`：主站四篇详情旧、新地址的一致性。
- `artifacts/longxin-unified-details/validation/report.json`：独立副本的修改正文、视频回归。
- `artifacts/longxin-unified-details/restore-report.json`：跨内容 ID 的模板恢复。

原始快照只提供四个完整详情，未补造其余正文。模板依赖本项目的 `stl:longxin` 扩展。构建仍有原项目 MySqlConnector / NU1902 与 NPOI 许可证提示，本次未调整这些无关依赖。

## 历史原生内容流程复核

2026-11-15 后续复核已撤回通用编辑器中的站点专用图片路径补丁。旧内容在迁移入库时通过
`EncodeContentAsync` 转换为原生格式，新独立详情改用原生正文标签，业务卡片读取使用
`DecodeContentAsync`。这项升级已应用到 5080 主站，代码发布与旧库格式转换均已完成。

独立副本验证：33 项 Core 测试、15 张原有正文图片、五类内容原生添加／编辑／下线流程、
30 页三种宽度共 90 次检查全部通过；162 条内容重复导入保持标题、正文、封面不变。
新版模板包恢复到站点 ID 104 后，162 条内容、8 类空表单、原生详情图片及动态站点 ID 检查通过。
来源对照仍为 162 条、17 个展示分组，无错误。

详细变更、官方依据、截图、报告和一次性升级步骤见
`artifacts/longxin-native-review/原生内容方案与验证.md`。

## 主站升级完成

2026-11-15 已发布主站 Web／CLI 并完成 162 条内容转换，保留记录标识、标题、来源和审核状态。
实际后台 15 张正文图片、五类业务数量、主列表与博客分页、30 页三种宽度的 90 次检查全部通过。
主站保持运行；升级备份与证据见 `artifacts/longxin-primary-update/升级记录.md`。

以上为上一轮 162 条内容的升级记录。本轮详情统一后的当前结果以本文件前半部分及
`artifacts/longxin-unified-details/统一详情与主站更新.md` 为准。
