using System.Net;
using System.Net.Sockets;
using Dfo.Launcher.Gateway;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Mocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Launcher.Gateway.Tests.Infrastructure;

/// <summary>
/// 一个网关实例（WebApplicationFactory，数据库在临时目录）加一个 mock 游戏服务端（Kestrel，127.0.0.1 随机端口）。
/// <see cref="RestartAsync"/> 用同一个数据库文件重建网关，模拟进程重启。
/// </summary>
internal sealed class GatewayTestHost : IAsyncDisposable
{
    public const string Token = "gateway-test-token-0123456789";
    public const string ServerName = "测试服";

    /// <summary>网关看到的启动器客户端 IP（TestServer 不填远端地址，由启动过滤器注入）。</summary>
    public static readonly IPAddress ClientIp = IPAddress.Parse("198.51.100.23");

    private readonly string root;
    private GatewayFactory factory;

    private GatewayTestHost(string root, MockGameServer server)
    {
        this.root = root;
        this.Server = server;
        this.DatabasePath = Path.Combine(root, "db", "gateway.db");
        this.factory = new GatewayFactory(this.DatabasePath, this.Clock);
        this.Client = this.factory.CreateClient();
    }

    public ManualTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));

    public MockGameServer Server { get; }

    public string DatabasePath { get; }

    public HttpClient Client { get; private set; }

    public static async Task<GatewayTestHost> StartAsync(string pvfSha256 = TestData.Pvf)
    {
        var root = Path.Combine(Path.GetTempPath(), "dfo-gateway-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var server = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = Token,
            PvfSha256 = pvfSha256,
            Channel = new Contracts.ChannelEndpoint("203.0.113.7", 7101),
        });
        return new GatewayTestHost(root, server);
    }

    public T Get<T>()
        where T : notnull => this.factory.Services.GetRequiredService<T>();

    /// <summary>把 mock 服务端绑定到网关。</summary>
    public async Task BindAsync()
    {
        var result = await this.Get<ServerBindingService>().BindAsync(ServerName, this.Server.BaseUri.ToString(), Token);
        Assert.Equal(ServerProbeOutcome.Ok, result.Outcome);
    }

    public Task<ServerSnapshot?> RefreshAsync() => this.Get<ServerPoller>().RefreshAsync();

    /// <summary>停掉网关、释放连接池，再用同一个数据库文件启动一个新网关。</summary>
    public async Task RestartAsync()
    {
        this.Client.Dispose();
        await this.factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
        this.factory = new GatewayFactory(this.DatabasePath, this.Clock);
        this.Client = this.factory.CreateClient();
    }

    /// <summary>一个没有任何进程监听的本机端口。</summary>
    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        this.Client.Dispose();
        await this.factory.DisposeAsync();
        await this.Server.DisposeAsync();
        SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 10 && Directory.Exists(this.root); attempt++)
        {
            try
            {
                Directory.Delete(this.root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }

    private sealed class GatewayFactory(string databasePath, TimeProvider clock) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Gateway:DatabasePath", databasePath);

            // 后台轮询只在启动时跑一次；测试用 RefreshAsync 驱动轮询。
            builder.UseSetting("Gateway:PollIntervalSeconds", "3600");
            builder.UseSetting("Gateway:ServerTimeoutSeconds", "3");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(clock);
                services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter());
            });
        }
    }

    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = ClientIp;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

/// <summary>可手动拨动的时钟；计时器仍用系统时间。</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private readonly Lock gate = new();
    private DateTimeOffset now = start;

    public override DateTimeOffset GetUtcNow()
    {
        lock (this.gate)
        {
            return this.now;
        }
    }

    public void Set(DateTimeOffset value)
    {
        lock (this.gate)
        {
            this.now = value;
        }
    }

    public void Advance(TimeSpan delta)
    {
        lock (this.gate)
        {
            this.now += delta;
        }
    }
}
