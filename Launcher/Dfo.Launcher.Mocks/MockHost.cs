using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dfo.Launcher.Mocks;

/// <summary>两个 mock 共用的 Kestrel 宿主：只监听 127.0.0.1，端口为 0 时随机分配，不输出日志。</summary>
internal static class MockHost
{
    public static WebApplicationBuilder CreateBuilder(int port)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(port);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, port));
        return builder;
    }

    /// <summary>启动后取实际监听地址，形如 <c>http://127.0.0.1:54321/</c>。</summary>
    public static Uri GetBaseUri(WebApplication app)
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features
            .GetRequiredFeature<IServerAddressesFeature>().Addresses;
        return new Uri(addresses.Single().TrimEnd('/') + "/");
    }

    /// <summary>不带末尾 <c>/</c> 的地址，用于打印 <c>listening: http://127.0.0.1:xxxx</c>。</summary>
    public static string Origin(Uri baseUri) => baseUri.GetLeftPart(UriPartial.Authority);
}
