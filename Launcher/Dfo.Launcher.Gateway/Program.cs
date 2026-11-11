using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Api;

namespace Dfo.Launcher.Gateway;

/// <summary>
/// 启动器网关入口。公开 API 在 <c>/api/launcher/v2/*</c>，管理 API 在 <c>/admin/api/*</c>（BD-005），
/// 运营后台页面在 <c>/admin/</c>（BD-006）。
/// <c>reset-admin-password</c> 命令从标准输入读新密码并退出，不启动网关。
/// </summary>
public sealed class Program
{
    private Program()
    {
    }

    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length > 0 && args[0] == AdminPasswordCommand.Name)
        {
            return ResetAdminPassword(args[1..]);
        }

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddGateway(builder.Configuration);

        var app = builder.Build();
        app.UseGatewayForwardedHeaders();
        app.UseApiErrors();
        app.UseRateLimiter();
        app.UseAdminPage();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAdminJsonOnly();
        app.MapPublicApi();
        app.MapAdminApi();
        app.Run();
        return 0;
    }

    /// <summary>用与网关相同的配置（数据库路径等）打开数据库，设置后台密码。</summary>
    private static int ResetAdminPassword(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.Services.AddGateway(builder.Configuration);
        using var app = builder.Build();
        var accounts = app.Services.GetRequiredService<AdminAccountService>();
        var interactive = !Console.IsInputRedirected;
        var input = interactive ? new MaskedConsoleReader(Console.Out) : Console.In;
        return AdminPasswordCommand.Run(input, interactive, Console.Out, Console.Error, accounts);
    }
}
