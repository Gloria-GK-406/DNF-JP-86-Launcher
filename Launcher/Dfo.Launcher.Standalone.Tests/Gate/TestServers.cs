using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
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

namespace Dfo.Launcher.Standalone.Tests.Gate;

/// <summary>收到的一次请求。</summary>
internal sealed record RecordedRequest(string Method, string Path, string? Authorization, string Body);

/// <summary>
/// 行为可替换的本地 HTTP 服务（Kestrel，127.0.0.1 随机端口），模拟 mock 服务端没有的情形：
/// 3xx、500、非 JSON 错误体、挂起不回应。记录收到的每个请求。
/// </summary>
internal sealed class ScriptedServer : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly object gate = new();
    private readonly List<RecordedRequest> requests = [];
    private volatile Func<HttpContext, Task> handler;

    private ScriptedServer(WebApplication app, Func<HttpContext, Task> handler)
    {
        this.app = app;
        this.handler = handler;
    }

    public Uri BaseUri { get; private set; } = null!;

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.requests];
            }
        }
    }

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
        app.Run(server.HandleAsync);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features
            .GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
        server.BaseUri = new Uri(address.TrimEnd('/') + "/");
        return server;
    }

    /// <summary>一个合法的状态接口响应体。</summary>
    public static string StatusJson(string login = "/api/gate/v1") =>
        JsonSerializer.Serialize(
            new GameServerStatus
            {
                Version = "scripted",
                State = "running",
                PvfSha256 = new string('a', 64),
                Launch = "a21",
                Channel = new ChannelEndpoint("127.0.0.1", 7001),
                GamePorts = [10010],
                Login = login,
                Registration = true,
            },
            ContractJson.Options);

    /// <summary>以给定状态码与内容回应。</summary>
    public static Func<HttpContext, Task> Respond(int statusCode, string? body = null, string contentType = "application/json") =>
        async context =>
        {
            context.Response.StatusCode = statusCode;
            if (body is not null)
            {
                context.Response.ContentType = contentType;
                await context.Response.WriteAsync(body, context.RequestAborted);
            }
        };

    /// <summary>以 <paramref name="statusCode"/> 跳转到本服务的 <c>/redirected</c>。</summary>
    public static Func<HttpContext, Task> Redirect(int statusCode) => context =>
    {
        if (context.Request.Path == "/redirected")
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsync(StatusJson(), context.RequestAborted);
        }

        context.Response.StatusCode = statusCode;
        context.Response.Headers.Location = "/redirected";
        return Task.CompletedTask;
    };

    /// <summary>收到请求后一直不回应，直到对方断开。</summary>
    public static Func<HttpContext, Task> Hang() => async context =>
    {
        try
        {
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
        }
    };

    /// <summary>先回应 200 与响应头，响应体只写一半后挂起。</summary>
    public static Func<HttpContext, Task> HangInBody() => async context =>
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json";
        try
        {
            await context.Response.WriteAsync("{\"version\":", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
        }
    };

    public void SetHandler(Func<HttpContext, Task> value) => this.handler = value;

    public async ValueTask DisposeAsync()
    {
        await this.app.StopAsync();
        await this.app.DisposeAsync();
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(context.RequestAborted);
        var authorization = context.Request.Headers.Authorization.ToString();
        lock (this.gate)
        {
            this.requests.Add(new RecordedRequest(
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                authorization.Length == 0 ? null : authorization,
                body));
        }

        await this.handler(context);
    }
}

/// <summary>
/// 记录连接的"代理"：任何连上来的 TCP 连接都计数，读完请求头后回 502 并关闭。
/// 用作 <see cref="System.Net.Http.HttpClient.DefaultProxy"/>，判断请求有没有经过代理。
/// </summary>
internal sealed class RecordingProxy : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task loop;
    private int connections;

    private RecordingProxy()
    {
        this.listener = new TcpListener(IPAddress.Loopback, 0);
        this.listener.Start();
        this.loop = Task.Run(this.AcceptLoopAsync);
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)this.listener.LocalEndpoint).Port}/");

    public int Connections => Volatile.Read(ref this.connections);

    public static RecordingProxy Start() => new();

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
            Interlocked.Increment(ref this.connections);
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

                await stream.WriteAsync(
                    Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"),
                    cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
            {
            }
        }
    }
}

internal static class Ports
{
    /// <summary>一个刚释放、当前没有监听的本地端口。</summary>
    public static Uri ClosedLoopback()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return new Uri($"http://127.0.0.1:{port}/");
    }
}
