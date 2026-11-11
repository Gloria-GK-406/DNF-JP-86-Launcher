using Dfo.Launcher.Gateway.Services;

namespace Dfo.Launcher.Gateway.Servers;

/// <summary>服务端绑定（设计稿第 4.3 节、AC-012）：探测、绑定（覆盖已有绑定）、读取绑定信息。</summary>
public sealed class ServerBindingService(
    GameServerClient client,
    ServerMonitor monitor,
    AuditService audit,
    TimeProvider timeProvider)
{
    /// <summary>
    /// 绑定前检查：请求状态接口并分类为 Ok、TokenRejected、NotAServer、Unreachable 之一。
    /// 地址或 token 格式不对时抛 <see cref="GatewayValidationException"/>。
    /// </summary>
    public Task<ServerProbeResult> ProbeAsync(string address, string token, CancellationToken cancellationToken = default)
    {
        var baseAddress = ServerAddress.Normalize(address);
        ServerAddress.ValidateToken(token);
        return client.GetStatusAsync(baseAddress, token, cancellationToken);
    }

    /// <summary>探测结果为 Ok 时保存绑定（覆盖已有绑定）、写入"健康"的初始快照并写操作记录；否则什么都不保存。</summary>
    public async Task<ServerProbeResult> BindAsync(string name, string address, string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new GatewayValidationException("name", "服务器名称不能为空。");
        }

        var trimmedName = name.Trim();
        var baseAddress = ServerAddress.Normalize(address);
        ServerAddress.ValidateToken(token);
        var result = await client.GetStatusAsync(baseAddress, token, cancellationToken).ConfigureAwait(false);
        if (result.Outcome != ServerProbeOutcome.Ok)
        {
            return result;
        }

        await monitor.ExclusiveAsync(
            () =>
            {
                var now = timeProvider.GetUtcNow();
                var binding = new ServerBinding(trimmedName, baseAddress, token, now);
                var snapshot = new ServerSnapshot
                {
                    Health = ServerHealth.Healthy,
                    LastPolledAt = now,
                    LastSuccessAt = now,
                    LastSuccessJson = result.Json,
                    LastSuccess = result.Status,
                };
                monitor.ReplaceBinding(
                    binding,
                    snapshot,
                    transaction => audit.Append(transaction, AuditActions.ServerBind, $"{trimmedName} {baseAddress.AbsoluteUri}"));
                return Task.FromResult(true);
            },
            cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>绑定信息，不含 token 明文；未绑定时为 null。</summary>
    public ServerBindingInfo? GetBinding() =>
        monitor.Current.Binding is { } binding
            ? new ServerBindingInfo(binding.Name, binding.Address.AbsoluteUri, binding.BoundAt, ServerAddress.MaskToken(binding.Token))
            : null;

    /// <summary>最近一次轮询的快照；未绑定时为 null。</summary>
    public ServerSnapshot? GetSnapshot() => monitor.Current.Snapshot;
}
