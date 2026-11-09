using Dfo.Launcher.Contracts.GameServer;

namespace Dfo.Launcher.Gateway.Servers;

/// <summary>服务端健康状况（设计稿第 4.3 节），只描述服务端本身，与维护开关无关。</summary>
public enum ServerHealth
{
    /// <summary>状态接口正常返回，内容符合约定。</summary>
    Healthy,

    /// <summary>能连上，但 token 被拒（401、429）、未启用 gate（404）、未就绪（503）、内容不合法或其他状态码。</summary>
    Invalid,

    /// <summary>连接失败或超时。</summary>
    Unreachable,
}

/// <summary>已绑定的服务端。<paramref name="Address"/> 是规范化后以 <c>/</c> 结尾的基地址。</summary>
public sealed record ServerBinding(string Name, Uri Address, string Token, DateTimeOffset BoundAt);

/// <summary>最近一次轮询的结果，以及最后一次成功（健康）时的状态内容。</summary>
public sealed record ServerSnapshot
{
    public required ServerHealth Health { get; init; }

    /// <summary>不健康时的原因：见 <see cref="ServerProbeResult"/> 的各原因常量，其余为 http 状态、校验错误或连接错误。</summary>
    public string? HealthDetail { get; init; }

    public required DateTimeOffset LastPolledAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    /// <summary>最后一次成功时状态接口返回的原文。</summary>
    public string? LastSuccessJson { get; init; }

    /// <summary><see cref="LastSuccessJson"/> 解析后的内容；原文缺失或不合法时为 null。</summary>
    public GameServerStatus? LastSuccess { get; init; }
}

/// <summary>绑定与快照的一致视图。未绑定时两者都为 null。</summary>
public sealed record ServerState(ServerBinding? Binding, ServerSnapshot? Snapshot)
{
    public static ServerState Unbound { get; } = new(null, null);
}

/// <summary>后台读取的绑定信息，不含 token 明文。</summary>
public sealed record ServerBindingInfo(string Name, string Address, DateTimeOffset BoundAt, string TokenMask);

/// <summary>探测状态接口的结果（AC-012；gate 约定见服务端 Document/GateApi.md）。</summary>
public enum ServerProbeOutcome
{
    Ok,

    /// <summary>401 或 429。</summary>
    TokenRejected,
    NotAServer,

    /// <summary>503：服务端未就绪。</summary>
    NotReady,
    Unreachable,
}

/// <summary>一次状态接口调用的结果。</summary>
public sealed record ServerProbeResult
{
    /// <summary>token 被拒时的原因：后台"状态"一行与概览横幅原样显示，与其他失败原因一样是中文短句。</summary>
    public const string TokenRejectedDetail = "token 被拒（401）";

    /// <summary>429：同一来源 token 失败过多，被服务端限流。</summary>
    public const string TokenRateLimitedDetail = "token 被拒（429，失败次数过多）";

    /// <summary>404：服务端未配置 gate token，或地址、端口不对。</summary>
    public const string GateDisabledDetail = "未启用 gate 接口或地址不对（404）";

    /// <summary>503：服务端未就绪。</summary>
    public const string NotReadyDetail = "服务端未就绪（503）";

    public required ServerProbeOutcome Outcome { get; init; }

    /// <summary><see cref="ServerProbeOutcome.Ok"/> 时为校验通过的状态。</summary>
    public GameServerStatus? Status { get; init; }

    /// <summary><see cref="ServerProbeOutcome.Ok"/> 时为响应原文。</summary>
    public string? Json { get; init; }

    /// <summary>非 Ok 时的说明。</summary>
    public string? Detail { get; init; }

    public static ServerProbeResult Ok(GameServerStatus status, string json) =>
        new() { Outcome = ServerProbeOutcome.Ok, Status = status, Json = json };

    public static ServerProbeResult TokenRejected(string detail = TokenRejectedDetail) =>
        new() { Outcome = ServerProbeOutcome.TokenRejected, Detail = detail };

    public static ServerProbeResult NotReady() =>
        new() { Outcome = ServerProbeOutcome.NotReady, Detail = NotReadyDetail };

    public static ServerProbeResult NotAServer(string detail) =>
        new() { Outcome = ServerProbeOutcome.NotAServer, Detail = detail };

    public static ServerProbeResult Unreachable(string detail) =>
        new() { Outcome = ServerProbeOutcome.Unreachable, Detail = detail };
}
