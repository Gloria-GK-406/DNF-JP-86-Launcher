using System.Net;
using System.Net.Sockets;
using Dfo.Launcher.Gateway;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Mocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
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

    /// <summary>测试用请求头：带上它时网关看到的远端 IP 改为它的值（限流测试模拟多个来源）。</summary>
    public const string RemoteIpHeader = "X-Test-Remote-Ip";

    private readonly string root;
    private GatewayFactory factory;

    private GatewayTestHost(string root, MockGameServer server, GatewayTestHostOptions options)
    {
        this.root = root;
        this.Server = server;
        this.Options = options;
        this.DatabasePath = Path.Combine(root, "db", "gateway.db");
        this.factory = this.CreateFactory();
        this.Client = this.factory.CreateClient();
    }

    /// <summary>后台初始密码（每个实例临时生成，不进仓库）；为 null 时网关没有初始密码。</summary>
    public string? AdminPassword => this.Options.AdminPassword;

    public GatewayTestHostOptions Options { get; }

    /// <summary>临时目录，测试可在下面建发布目录等。</summary>
    public string Root => this.root;

    /// <summary>
    /// 网关的时钟。起点取真实的当前时间（截到整秒，与库里毫秒精度的往返一致），不能写死日期：
    /// 会话 Cookie 的 Expires 按这个时钟算，而测试客户端的 CookieContainer 按真实时间判断过期，
    /// 写死的日期过了 12 小时后，登录拿到的 Cookie 一存进去就被丢掉，后台请求全变 401。
    /// </summary>
    public ManualTimeProvider Clock { get; } = new(TruncateToSecond(TimeProvider.System.GetUtcNow()));

    public MockGameServer Server { get; }

    public string DatabasePath { get; }

    public HttpClient Client { get; private set; }

    public static Task<GatewayTestHost> StartAsync(string pvfSha256 = TestData.Pvf) =>
        StartAsync(new GatewayTestHostOptions(), pvfSha256);

    public static async Task<GatewayTestHost> StartAsync(GatewayTestHostOptions options, string pvfSha256 = TestData.Pvf)
    {
        var root = Path.Combine(Path.GetTempPath(), "dfo-gateway-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var server = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = Token,
            PvfSha256 = pvfSha256,
            Channel = new Contracts.ChannelEndpoint("203.0.113.7", 7101),
        });
        return new GatewayTestHost(root, server, options);
    }

    /// <summary>一个新的客户端（自己的 Cookie，未登录）。<paramref name="handleCookies"/> 为 false 时不保存 Cookie，可读到原始的 Set-Cookie。</summary>
    public HttpClient CreateClient(bool handleCookies = true) =>
        this.factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = handleCookies });

    /// <summary>用 <see cref="AdminPassword"/> 登录 <paramref name="client"/>（默认 <see cref="Client"/>）。</summary>
    public async Task LoginAsync(HttpClient? client = null)
    {
        using var response = await (client ?? this.Client).PostAsync(
            "/admin/api/session",
            TestData.JsonContent(new { password = this.AdminPassword }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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
        this.factory = this.CreateFactory();
        this.Client = this.factory.CreateClient();
    }

    private GatewayFactory CreateFactory() => new(this.DatabasePath, this.Clock, this.Options);

    private static DateTimeOffset TruncateToSecond(DateTimeOffset value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerSecond), value.Offset);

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

    private sealed class GatewayFactory(string databasePath, TimeProvider clock, GatewayTestHostOptions options)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Gateway:DatabasePath", databasePath);

            // 显式写空值，避免开发机上的环境变量混进测试。
            builder.UseSetting("Gateway:Admin:InitialPassword", options.AdminPassword ?? string.Empty);
            builder.UseSetting("Gateway:SigningPublicKey", options.SigningPublicKey ?? string.Empty);
            foreach (var key in new[] { "SecretId", "SecretKey", "Bucket", "Region" })
            {
                builder.UseSetting("Gateway:Cos:" + key, string.Empty);
            }

            foreach (var (key, value) in options.Settings)
            {
                builder.UseSetting(key, value);
            }

            // 后台轮询只在启动时跑一次；测试用 RefreshAsync 驱动轮询。
            builder.UseSetting("Gateway:PollIntervalSeconds", "3600");
            builder.UseSetting("Gateway:ServerTimeoutSeconds", "3");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(clock);
                services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter());

                // 默认会话 Cookie 的密钥只放内存，不写临时目录；重启后需要重新登录。
                // PersistentDataProtection 时用网关自己的配置（数据库同目录的 keys/）。
                if (!options.PersistentDataProtection)
                {
                    services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
                }

                options.ConfigureServices?.Invoke(services);
            });
        }
    }

    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress =
                    IPAddress.TryParse(context.Request.Headers[RemoteIpHeader].ToString(), out var overridden) ? overridden : ClientIp;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

/// <summary>测试网关的配置。</summary>
internal sealed record GatewayTestHostOptions
{
    /// <summary>后台初始密码，默认每个实例随机生成；设为 null 表示不配置。</summary>
    public string? AdminPassword { get; init; } = NewPassword();

    /// <summary>签名公钥；默认不配置。</summary>
    public string? SigningPublicKey { get; init; }

    /// <summary>为 true 时会话密钥按网关配置持久化到数据库同目录的 <c>keys/</c>，而不是只放内存。</summary>
    public bool PersistentDataProtection { get; init; }

    /// <summary>附加配置（如 <c>Gateway:Cos:*</c>、<c>Gateway:Downloads:*</c>），在默认值之后设置。</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>在网关的服务注册之后再改动（如把访问对象存储的 HttpClient 换成假的）。</summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    public static string NewPassword() =>
        "pw-" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(18));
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
