using Dfo.Launcher.Gateway.Api;

namespace Dfo.Launcher.Gateway;

/// <summary>启动器网关入口。公开 API 在 <c>/api/launcher/v2/*</c>（BD-005）。</summary>
public sealed class Program
{
    private Program()
    {
    }

    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddGateway(builder.Configuration);

        var app = builder.Build();
        app.UseApiErrors();
        app.MapPublicApi();
        app.Run();
    }
}
