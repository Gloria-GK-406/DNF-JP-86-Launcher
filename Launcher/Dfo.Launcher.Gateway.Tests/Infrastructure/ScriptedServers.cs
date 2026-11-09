using System.Net;
using System.Net.Sockets;
using System.Text;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dfo.Launcher.Gateway.Tests.Infrastructure;

/// <summary>
/// 行为可随时替换的 HTTP 服务（Kestrel，127.0.0.1 随机端口）：模拟 mock 服务端与 mock CDN 没有的情形，
/// 例如状态接口回 203、请求卡住、CDN 不支持 HEAD。
/// </summary>
internal sealed class ScriptedServer : IAsyncDisposable
{
    private readonly WebApplication app;
    private volatile Func<HttpContext, Task> handler;

    private ScriptedServer(WebApplication app, Func<HttpContext, Task> handler)
    {
        this.app = app;
        this.handler = handler;
    }

    public Uri BaseUri { get; private set; } = null!;

    public static async Task<ScriptedServer> StartAsync(Func<HttpContext, Task> handler)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var server = new ScriptedServer(app, handler);
        app.Run(context => server.handler(context));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features
            .GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
        server.BaseUri = new Uri(address.TrimEnd('/') + "/");
        return server;
    }

    public void SetHandler(Func<HttpContext, Task> value) => this.handler = value;

    /// <summary>一个合法的状态接口响应体。</summary>
    public static string StatusJson(string pvfSha256) =>
        System.Text.Json.JsonSerializer.Serialize(
            new GameServerStatus
            {
                Version = "scripted",
                State = "running",
                PvfSha256 = pvfSha256,
                Online = 1,
                Launch = "a21",
                Channel = new ChannelEndpoint("203.0.113.7", 7101),
                GamePorts = [10010],
                Login = "/api/launcher/v1",
                Admin = "http://127.0.0.1/gm/",
                Registration = true,
            },
            ContractJson.Options);

    /// <summary>用给定状态码回应合法的状态内容。</summary>
    public static Func<HttpContext, Task> Status(int statusCode, string pvfSha256 = TestData.Pvf) => async context =>
    {
        context.Response.StatusCode = statusCode;
        if (statusCode != StatusCodes.Status204NoContent)
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(StatusJson(pvfSha256));
        }
    };

    public async ValueTask DisposeAsync()
    {
        await this.app.StopAsync();
        await this.app.DisposeAsync();
    }
}

/// <summary>能连上、但回应的不是 HTTP 的 TCP 服务：读完请求头后写一行 SSH 风格的问候，然后正常关闭。</summary>
internal sealed class NonHttpServer : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task loop;

    private NonHttpServer()
    {
        this.listener = new TcpListener(IPAddress.Loopback, 0);
        this.listener.Start();
        this.loop = Task.Run(this.AcceptLoopAsync);
    }

    public Uri BaseUri => new($"http://127.0.0.1:{((IPEndPoint)this.listener.LocalEndpoint).Port}/");

    public static NonHttpServer Start() => new();

    public async ValueTask DisposeAsync()
    {
        await this.stopping.CancelAsync();
        this.listener.Stop();
        try
        {
            await this.loop;
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }

        this.stopping.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!this.stopping.IsCancellationRequested)
        {
            var client = await this.listener.AcceptTcpClientAsync(this.stopping.Token);
            _ = Task.Run(() => ServeAsync(client, this.stopping.Token));
        }
    }

    private static async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var received = new StringBuilder();
                var buffer = new byte[1024];
                while (!received.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = await stream.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                    {
                        return;
                    }

                    received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                await stream.WriteAsync(Encoding.ASCII.GetBytes("SSH-2.0-OpenSSH_9.6\r\n"), cancellationToken);
                client.Client.Shutdown(SocketShutdown.Send);
                while (await stream.ReadAsync(buffer, cancellationToken) > 0)
                {
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
            {
            }
        }
    }
}
