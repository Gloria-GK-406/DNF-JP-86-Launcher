using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Servers;

/// <summary>
/// 按配置的间隔轮询绑定服务端的状态接口（设计稿第 4.3 节），启动后立即轮询一次；
/// <see cref="RefreshAsync"/> 供后台手动刷新。健康时保存状态原文；无效或失联时保留最后一次成功的原文。
/// </summary>
public sealed class ServerPoller(
    GameServerClient client,
    ServerMonitor monitor,
    TimeProvider timeProvider,
    IOptions<GatewayOptions> options,
    ILogger<ServerPoller> logger) : BackgroundService
{
    /// <summary>立即轮询一次；未绑定时返回 null。</summary>
    public Task<ServerSnapshot?> RefreshAsync(CancellationToken cancellationToken = default) =>
        monitor.ExclusiveAsync(
            async () =>
            {
                if (monitor.Current.Binding is not { } binding)
                {
                    return null;
                }

                var result = await client.GetStatusAsync(binding.Address, binding.Token, cancellationToken).ConfigureAwait(false);
                var snapshot = Classify(result, monitor.Current.Snapshot, timeProvider.GetUtcNow());
                monitor.UpdateSnapshot(binding, snapshot);
                return (ServerSnapshot?)snapshot;
            },
            cancellationToken);

    /// <summary>把一次状态接口结果并入快照：健康换上新原文，其余保留上一次成功的原文与时间。</summary>
    public static ServerSnapshot Classify(ServerProbeResult result, ServerSnapshot? previous, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            ServerProbeOutcome.Ok => new ServerSnapshot
            {
                Health = ServerHealth.Healthy,
                LastPolledAt = now,
                LastSuccessAt = now,
                LastSuccessJson = result.Json,
                LastSuccess = result.Status,
            },
            _ => new ServerSnapshot
            {
                Health = result.Outcome == ServerProbeOutcome.Unreachable ? ServerHealth.Unreachable : ServerHealth.Invalid,
                HealthDetail = result.Detail,
                LastPolledAt = now,
                LastSuccessAt = previous?.LastSuccessAt,
                LastSuccessJson = previous?.LastSuccessJson,
                LastSuccess = previous?.LastSuccess,
            },
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(options.Value.PollIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await this.RefreshAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "轮询服务端状态失败。");
            }

            try
            {
                await Task.Delay(interval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
