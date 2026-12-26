using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SSCMS.Configuration;
using SSCMS.Core.Extensions;
using SSCMS.Core.Plugins.Extensions;
using SSCMS.Core.Services;
using SSCMS.Services;

namespace Longxin.Migration;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["longxin", "import", .. var tail]) args = tail;
            if (args is [] or ["--help"] or ["-h"])
            {
                Console.WriteLine(Options.Help);
                return args.Length == 0 ? 2 : 0;
            }

            var options = Options.Parse(args);
            var root = Directory.GetCurrentDirectory();
            var www = Path.Combine(root, Constants.WwwrootDirectory);
            var config = new ConfigurationBuilder().SetBasePath(root)
                .AddJsonFile(Constants.ConfigFileName, optional: true)
                .AddEnvironmentVariables().Build();
            if (!Directory.Exists(www) || (!File.Exists(Path.Combine(root, Constants.ConfigFileName))
                && string.IsNullOrWhiteSpace(config["SSCMS_DATABASE_TYPE"])))
                throw new InvalidOperationException("请在已初始化的站点运行目录执行，需包含 wwwroot 和站点配置");

            var services = new ServiceCollection();
            var settings = services.AddSettingsManager(config, root, www, Assembly.GetExecutingAssembly());
            if (string.IsNullOrWhiteSpace(settings.DatabaseConnectionString))
                throw new InvalidOperationException("未找到站点数据库连接配置");

            services.AddLogging();
            services.AddSingleton<IConfiguration>(config);
            services.AddCache(settings.Redis.ConnectionString);
            services.AddRepositories(new[] { typeof(IDatabaseManager).Assembly, typeof(DatabaseManager).Assembly });
            services.AddSingleton<ITaskManager, TaskManager>();
            services.AddPseudoServices();
            services.AddServices();
            var plugins = services.AddPlugins(config, settings);
            services.AddPluginServices(plugins);
            services.AddSingleton(options);
            services.AddScoped<SiteMigration>();
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SiteMigration>().RunAsync();
            return 0;
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"迁移失败（{error.GetType().Name}）：{error.Message}");
            return 1;
        }
    }
}
