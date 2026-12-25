using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Longxin.Migration;

internal sealed record Options(string Action, int SiteId, string Input, string Package, bool Update, bool Preview)
{
    public const string Help = """
        在已初始化的站点运行目录执行 dotnet <工具路径>/Longxin.Migrator.dll，任选一项：
          --auto-upgrade
          --upgrade-editor-fields --site=<id> [--preview]
          --upgrade-detail-images --site=<id>
          --manifest=<版本2清单> [--site=<id>] [--update] [--package=<导出目录>]
          --template=<模板目录> [--site=<id>]
        --update 会用原稿覆盖对应内容及模板。相对路径均以运行目录为准。
        """;

    public static Options Parse(string[] args)
    {
        var values = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i++)
        {
            var parts = args[i].Split('=', 2);
            var key = parts[0];
            string value = null;
            if (key is "--manifest" or "--template" or "--site" or "--package")
            {
                value = parts.Length == 2 ? parts[1] : ++i < args.Length ? args[i] : null;
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"{key} 缺少参数值");
            }
            else if (parts.Length != 1 || key is not ("--preview" or "--update" or "--auto-upgrade"
                or "--upgrade-detail-images" or "--upgrade-editor-fields"))
                throw new ArgumentException("不支持的参数，请使用 --help 查看用法");
            if (!values.TryAdd(key, value)) throw new ArgumentException($"{key} 重复指定");
        }

        var actions = values.Keys.Where(k => k is not ("--site" or "--package" or "--preview" or "--update")).ToList();
        if (actions.Count != 1) throw new ArgumentException("请指定且仅指定一种操作");
        var action = actions[0];
        var siteId = 0;
        if (values.TryGetValue("--site", out var site) && (!int.TryParse(site, out siteId) || siteId <= 0))
            throw new ArgumentException("--site 需要正整数");
        if (action.StartsWith("--upgrade-", StringComparison.Ordinal) && siteId == 0)
            throw new ArgumentException("单站升级请指定 --site");
        if (action == "--auto-upgrade" && siteId != 0)
            throw new ArgumentException("--auto-upgrade 检查所有受管站点，不支持 --site");
        var preview = values.ContainsKey("--preview");
        var update = values.ContainsKey("--update");
        if (preview && action != "--upgrade-editor-fields")
            throw new ArgumentException("--preview 仅适用于 --upgrade-editor-fields");
        values.TryGetValue("--package", out var package);
        if ((update || package != null) && action != "--manifest")
            throw new ArgumentException("--update 和 --package 仅适用于 --manifest");

        var input = values[action];
        if (action == "--manifest" && !File.Exists(input)) throw new ArgumentException("清单文件不存在");
        if (action == "--template" &&
            (!File.Exists(Path.Combine(input, "Template", "Content", "longxin-detail.html")) ||
             !File.Exists(Path.Combine(input, "SiteTemplateMetadata", "Template.xml")) ||
             !Directory.Exists(Path.Combine(input, "SiteTemplateMetadata", "SiteContent"))))
            throw new ArgumentException("恢复目录缺少统一详情模板或站点元数据");
        if (package != null)
        {
            package = Path.TrimEndingDirectorySeparator(Path.GetFullPath(package));
            if (File.Exists(package) || File.Exists(package + ".zip") ||
                (Directory.Exists(package) && Directory.EnumerateFileSystemEntries(package).Any()))
                throw new ArgumentException("请指定空的模板导出目录，并确认同名 ZIP 不存在");
        }
        return new Options(action, siteId, input, package, update, preview);
    }
}
