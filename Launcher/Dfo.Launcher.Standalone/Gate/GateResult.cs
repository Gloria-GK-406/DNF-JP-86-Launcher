using Dfo.Launcher.Contracts.Gateway;

namespace Dfo.Launcher.Standalone.Gate;

/// <summary>一次 gate 调用的分类（Document/GameServer-Interface.md 第 3.3、4 节）。</summary>
public enum GateOutcome
{
    /// <summary>成功：status 200 且内容合法；register 201；login 200。</summary>
    Ok,

    /// <summary>token 被拒：status 的 401、429；register/login 的 401 <c>unauthorized</c>、429 <c>too_many_requests</c>。</summary>
    TokenRejected,

    /// <summary>服务端未启用 gate 接口或地址不对：status 的 404；register/login 的 404 <c>not_found</c>。</summary>
    GateDisabled,

    /// <summary>服务端未就绪：status 的 503；register/login 的 503 <c>service_unavailable</c>。</summary>
    NotReady,

    /// <summary>连接失败或超时，<see cref="GateResult{T}.Message"/> 为客户端的中文提示。</summary>
    Unreachable,

    /// <summary>3xx、不认识的状态码、内容不合法、错误体不是约定的 JSON。不带 <see cref="GateResult{T}.Error"/>。</summary>
    InvalidResponse,

    /// <summary>
    /// 账号类错误，带服务端的 <see cref="GateResult{T}.Error"/>：401 <c>invalid_credentials</c>、
    /// 400 <c>invalid_request</c>（可带 fieldErrors）、409 <c>account_exists</c>。
    /// </summary>
    Failed,
}

/// <summary>
/// gate 调用的结果。<see cref="Value"/> 只在 <see cref="GateOutcome.Ok"/> 时非空；
/// <see cref="HttpStatus"/> 为收到的状态码，没收到响应时为 null；
/// <see cref="Message"/> 是客户端层的中文消息（不可达、响应无效），不含 token。
/// </summary>
public sealed record GateResult<T>(
    GateOutcome Outcome,
    T? Value = null,
    ApiError? Error = null,
    int? HttpStatus = null,
    string? Message = null)
    where T : class;

/// <summary>客户端层的中文消息。</summary>
public static class GateClientMessages
{
    public const string NetworkError = "无法连接服务器，请检查网络后重试。";

    public const string Timeout = "连接服务器超时，请重试。";

    public const string InvalidResponse = "服务器返回了无法识别的响应。";
}
