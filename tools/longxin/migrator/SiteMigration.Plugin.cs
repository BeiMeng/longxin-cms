using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SSCMS.Configuration;

namespace Longxin.Migration;

internal sealed partial class SiteMigration
{
    private void InstallPublishing()
    {
        const string name = "Longxin.Publishing";
        var root = _settings.Containerized
            ? Path.Combine(_settings.WebRootPath, "sitefiles") : _settings.ContentRootPath;
        var plugins = Path.Combine(root, Constants.PluginsDirectory);
        var target = Path.Combine(plugins, name);
        Directory.CreateDirectory(target);
        // 原先禁用插件的站点不能顺带启用未知插件。
        if (_settings.IsDisablePlugins && Directory.EnumerateDirectories(plugins).Any(dir =>
                dir != target && File.Exists(Path.Combine(dir, Constants.PackageFileName))))
            throw new InvalidOperationException("检测到其他插件，启用前请先核对 plugins 目录");
        if (File.Exists(Path.Combine(target, Constants.PluginConfigFileName)))
            throw new InvalidOperationException("请核对发布插件的自定义配置，防止覆盖入口或禁用插件");

        foreach (var file in new[] { name + ".dll", name + ".package.json" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, file));
            var path = Path.Combine(target, file.EndsWith(".json") ? "package.json" : file);
            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) continue;
            File.WriteAllBytes(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, true);
        }

        // 容器使用启动参数，避免替换单文件挂载的配置。仅本地站点更新开关。
        if (_settings.Containerized || !_settings.IsDisablePlugins) return;
        var config = Path.Combine(root, Constants.ConfigFileName);
        var settings = JObject.Parse(File.ReadAllText(config));
        var key = settings.Property("IsDisablePlugins", StringComparison.OrdinalIgnoreCase);
        if (key == null || !(bool)key.Value) return;
        key.Value = false;
        File.WriteAllText(config + ".tmp", settings.ToString());
        File.Move(config + ".tmp", config, true);
    }
}
