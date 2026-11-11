using System.Net;
using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Downloads;
using Dfo.Launcher.Gateway.Releases;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Status;
using Dfo.Launcher.Gateway.Storage;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway;

public static class GatewayServiceCollectionExtensions
{
    /// <summary>注册网关的配置、存储、服务与轮询。时间来自 <see cref="TimeProvider"/>，测试可替换。</summary>
    public static IServiceCollection AddGateway(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<GatewayOptions>()
            .Bind(configuration.GetSection(GatewayOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.DatabasePath), "Gateway:DatabasePath 不能为空。")
            .Validate(options => options.PollIntervalSeconds >= 1, "Gateway:PollIntervalSeconds 必须不小于 1。")
            .Validate(options => options.ServerTimeoutSeconds >= 1, "Gateway:ServerTimeoutSeconds 必须不小于 1。")
            .Validate(options => options.CdnTimeoutSeconds >= 1, "Gateway:CdnTimeoutSeconds 必须不小于 1。")
            .Validate(options => options.LauncherDownloadTimeoutSeconds >= 1, "Gateway:LauncherDownloadTimeoutSeconds 必须不小于 1。")
            .Validate(options => IsEmptyOrValidPublicKey(options.SigningPublicKey), "Gateway:SigningPublicKey 必须为空或 32 字节 Ed25519 公钥的 base64。")
            .Validate(options => options.Cos.LinkLifetimeSeconds is >= 60 and <= 86400, "Gateway:Cos:LinkLifetimeSeconds 必须在 60–86400 之间。")
            .Validate(
                options => options.Cos.TrafficLimitBitsPerSecond == 0 || options.Cos.TrafficLimitBitsPerSecond is >= CosUrlSigner.MinTrafficLimit and <= CosUrlSigner.MaxTrafficLimit,
                "Gateway:Cos:TrafficLimitBitsPerSecond 必须为 0 或在 819200–838860800 之间。")
            .Validate(
                options => options.TrustedProxies.All(proxy => IPAddress.TryParse(proxy?.Trim(), out _)),
                "Gateway:TrustedProxies 只能填 IP 地址。")
            .Validate(options => options.Downloads.PerIpDailyBytes >= 0 && options.Downloads.MonthlyBytes >= 0, "Gateway:Downloads 的额度不能为负数。")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton(provider => new GatewayDatabase(
            provider.GetRequiredService<IOptions<GatewayOptions>>(),
            provider.GetRequiredService<IHostEnvironment>()));
        services.AddSingleton<GatewayStateRepository>();
        services.AddSingleton<ServerRepository>();
        services.AddSingleton<NoticeRepository>();
        services.AddSingleton<EventRepository>();
        services.AddSingleton<ContentVersionRepository>();
        services.AddSingleton<LauncherVersionRepository>();
        services.AddSingleton<ChangelogRepository>();
        services.AddSingleton<AuditRepository>();
        services.AddSingleton<DownloadGrantRepository>();
        services.AddSingleton<CosCredentialRepository>();
        services.AddSingleton<AdminAccountRepository>();

        services.AddSingleton<AuditService>();
        services.AddSingleton<MaintenanceService>();
        services.AddSingleton<NoticeService>();
        services.AddSingleton<EventService>();
        services.AddSingleton<ContentVersionService>();
        services.AddSingleton<LauncherVersionService>();
        services.AddSingleton<ChangelogService>();
        services.AddSingleton<GatewayStatusService>();

        services.AddSingleton<AdminAccountService>();
        services.AddHostedService<AdminAccountInitializer>();
        services.AddAdminAuthentication();
        services.AddAdminDataProtection();
        services.AddAdminLoginRateLimiting();

        services.AddHttpClient(CdnClient.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                UseCookies = false,
            });
        services.AddSingleton<CosCredentialStore>();
        services.AddSingleton<CosUrlSigner>();
        services.AddSingleton<CosCredentialService>();
        services.AddSingleton<CdnClient>();
        services.AddSingleton<DownloadService>();
        services.AddSingleton<ContentReleaseService>();
        services.AddSingleton<LauncherReleaseService>();

        services.AddHttpClient(GameServerClient.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
            });
        services.AddSingleton<GameServerClient>();
        services.AddSingleton<ServerMonitor>();
        services.AddSingleton<ServerBindingService>();
        services.AddSingleton<ServerPoller>();
        services.AddHostedService(provider => provider.GetRequiredService<ServerPoller>());
        return services;
    }

    /// <summary>
    /// 配置了 <see cref="GatewayOptions.TrustedProxies"/> 时，按代理传来的 <c>X-Forwarded-For</c>、<c>X-Forwarded-Proto</c>
    /// 改写客户端 IP 与协议。只信任列出的地址、只取最右一跳：客户端自己伪造的头会被代理追加的一跳盖过。必须最先调用。
    /// </summary>
    public static IApplicationBuilder UseGatewayForwardedHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var proxies = app.ApplicationServices.GetRequiredService<IOptions<GatewayOptions>>().Value.TrustedProxies;
        if (proxies.Count == 0)
        {
            return app;
        }

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var proxy in proxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy.Trim()));
        }

        return app.UseForwardedHeaders(options);
    }

    private static bool IsEmptyOrValidPublicKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        try
        {
            _ = new Ed25519Verifier(key);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
