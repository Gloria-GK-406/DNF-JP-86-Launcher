using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;

namespace Dfo.Launcher.Gateway.Status;

/// <summary>
/// <c>status</c> 的判定（设计稿第 4.2 节，用户裁定的顺序）：
/// <list type="number">
/// <item>处于维护 → <c>maintenance</c>，不看服务端，不返回任何服务器信息；</item>
/// <item>未绑定或不健康 → <c>unavailable</c> + <c>server</c>；</item>
/// <item>有效版本含 <c>Script.pvf</c> 且与服务端 <c>pvfSha256</c> 不等（忽略大小写）→ <c>unavailable</c> + <c>pvf</c>；</item>
/// <item>否则 <c>ready</c>，服务器信息取自最后一次成功的状态。</item>
/// </list>
/// </summary>
public static class GatewayStatusEvaluator
{
    /// <param name="maintenance">网关维护开关。</param>
    /// <param name="server">绑定与快照。</param>
    /// <param name="effectivePvfSha256">有效版本文件中 <c>Script.pvf</c> 的 sha256；没有有效版本或版本不含该条目时为 null。</param>
    public static GatewayStatus Evaluate(bool maintenance, ServerState server, string? effectivePvfSha256)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (maintenance)
        {
            return GatewayStatus.Maintenance();
        }

        if (server.Binding is null
            || server.Snapshot is not { Health: ServerHealth.Healthy, LastSuccess: { } status })
        {
            return GatewayStatus.Unavailable(UnavailableReasons.Server);
        }

        if (effectivePvfSha256 is not null
            && !string.Equals(effectivePvfSha256, status.PvfSha256, StringComparison.OrdinalIgnoreCase))
        {
            return GatewayStatus.Unavailable(UnavailableReasons.Pvf);
        }

        return GatewayStatus.Ready(new ServerInfo
        {
            Launch = status.Launch!,
            Channel = status.Channel!,
            Registration = status.Registration!.Value,
        });
    }

    /// <summary>非 ready 状态对应的拒绝错误码（BD-008）；ready 时为 null。</summary>
    public static string? RejectionCode(GatewayStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Status switch
        {
            GatewayStates.Ready => null,
            GatewayStates.Maintenance => ApiErrorCodes.Maintenance,
            _ when status.Reason == UnavailableReasons.Pvf => ApiErrorCodes.PvfMismatch,
            _ => ApiErrorCodes.ServerUnavailable,
        };
    }
}

/// <summary>当前状态与算出它的服务端视图（转发时用同一视图，避免判定与转发之间绑定被更换）。</summary>
public sealed record GatewayStatusView(GatewayStatus Status, ServerState Server);

/// <summary>从维护开关、服务端监视器与有效游戏版本取输入，调用 <see cref="GatewayStatusEvaluator"/>。</summary>
public sealed class GatewayStatusService(
    MaintenanceService maintenance,
    ServerMonitor monitor,
    ContentVersionService contentVersions)
{
    /// <summary>服务端视图按新鲜度修正（<see cref="ServerMonitor.GetEffective"/>）后再判定。</summary>
    public GatewayStatusView GetCurrent()
    {
        var server = monitor.GetEffective();
        var status = GatewayStatusEvaluator.Evaluate(
            maintenance.Get(),
            server,
            contentVersions.GetEffective()?.PvfSha256);
        return new GatewayStatusView(status, server);
    }
}
