namespace Dfo.Launcher.Contracts.Gateway;

/// <summary>错误响应体 <c>{code,message,fieldErrors?}</c>。</summary>
public sealed record ApiError(
    string Code,
    string Message,
    IReadOnlyDictionary<string, string>? FieldErrors = null);

/// <summary>网关自己产生的错误码；转发游戏服务端的错误时原样返回服务端的错误码。</summary>
public static class ApiErrorCodes
{
    /// <summary>维护中，拒绝登录与注册（HTTP 503）。</summary>
    public const string Maintenance = "maintenance";

    /// <summary>服务端未绑定、无效或失联，拒绝登录与注册（HTTP 503）。</summary>
    public const string ServerUnavailable = "server_unavailable";

    /// <summary>服务端 PVF 与有效版本不一致，拒绝登录与注册（HTTP 503）。</summary>
    public const string PvfMismatch = "pvf_mismatch";

    /// <summary><c>content</c> 或 <c>launcher</c> 尚无有效版本（HTTP 404）。</summary>
    public const string NoVersion = "no_version";

    /// <summary>请求字段无效（HTTP 400），可带 <c>fieldErrors</c>。</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>网关没有配置对象存储密钥，不签发下载链接（HTTP 404）：对象可以按版本文件里的 <c>objectBase</c> 直接下载。</summary>
    public const string DownloadSigningDisabled = "download_signing_disabled";

    /// <summary>申请的版本不是网关当前的有效版本（HTTP 409）：重新检查更新。</summary>
    public const string VersionMismatch = "version_mismatch";

    /// <summary>下载额度已用完（HTTP 429），<c>message</c> 说明是本 IP 当天还是全局当月。</summary>
    public const string DownloadQuotaExceeded = "download_quota_exceeded";
}
