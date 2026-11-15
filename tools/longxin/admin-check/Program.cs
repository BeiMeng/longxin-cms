using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Newtonsoft.Json.Linq;
using SSCMS.Repositories;
using SSCMS.Services;

// 仅供本地后台验收，使用已有本地账号校验口令，不修改验证码或登录配置。
var runtime = Path.GetFullPath(args[0]);
Directory.SetCurrentDirectory(runtime);
using var host = SSCMS.Web.Program.CreateHostBuilder(Array.Empty<string>())
    .UseContentRoot(runtime)
    .ConfigureAppConfiguration((_, config) => config.AddJsonFile(Path.Combine(runtime, "sscms.json")))
    .Build();
host.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext();
using var scope = host.Services.CreateScope();
var credentials = JObject.Parse(await File.ReadAllTextAsync(Path.Combine(runtime, "local-admin.json")));
var repo = scope.ServiceProvider.GetRequiredService<IAdministratorRepository>();
var (admin, _, error) = await repo.ValidateAsync((string)credentials["userName"],
    (string)credentials["adminPassword"], false);
if (admin == null) throw new InvalidOperationException("本地账号验证失败：" + error);
var auth = scope.ServiceProvider.GetRequiredService<IAuthManager>();
var token = auth.AuthenticateAdministrator(admin, false);
await File.WriteAllTextAsync(Path.Combine(runtime, ".admin-check-session.json"),
    new JObject { ["token"] = token }.ToString());
Console.WriteLine("本地后台验收会话已创建，凭据未输出。");
