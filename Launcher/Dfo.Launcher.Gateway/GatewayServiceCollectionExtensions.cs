using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Status;
using Dfo.Launcher.Gateway.Storage;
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
        services.AddSingleton<AdminAccountRepository>();

        services.AddSingleton<AuditService>();
        services.AddSingleton<MaintenanceService>();
        services.AddSingleton<NoticeService>();
        services.AddSingleton<EventService>();
        services.AddSingleton<ContentVersionService>();
        services.AddSingleton<LauncherVersionService>();
        services.AddSingleton<ChangelogService>();
        services.AddSingleton<GatewayStatusService>();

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
}
