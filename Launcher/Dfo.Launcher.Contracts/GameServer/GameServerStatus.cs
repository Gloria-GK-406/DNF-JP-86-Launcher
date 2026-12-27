namespace Dfo.Launcher.Contracts.GameServer;

/// <summary>游戏服务端接口的路径与认证约定（Document/GameServer-Interface.md）。</summary>
public static class GameServerRoutes
{
    /// <summary>状态接口，相对绑定地址，需 <c>Authorization: Bearer {token}</c>。</summary>
    public const string Status = "api/gate/v1/status";

    /// <summary>相对 <see cref="GameServerStatus.Login"/> 的注册子路径。</summary>
    public const string RegisterSuffix = "/register";

    /// <summary>相对 <see cref="GameServerStatus.Login"/> 的登录子路径。</summary>
    public const string LoginSuffix = "/login";

    /// <summary>由 <c>login</c> 前缀得到注册路径，如 <c>/api/gate/v1</c> → <c>/api/gate/v1/register</c>。</summary>
    public static string RegisterPath(string login) => Combine(login, RegisterSuffix);

    /// <summary>由 <c>login</c> 前缀得到登录路径，如 <c>/api/gate/v1</c> → <c>/api/gate/v1/login</c>。</summary>
    public static string LoginPath(string login) => Combine(login, LoginSuffix);

    public static string PasswordPath(string login) => Combine(login, "/password");

    private static string Combine(string login, string suffix)
    {
        ArgumentException.ThrowIfNullOrEmpty(login);
        return login.TrimEnd('/') + suffix;
    }
}

/// <summary>
/// <c>GET api/gate/v1/status</c> 的响应（设计稿第 4.3 节）。全部字段可空，由
/// <see cref="GameServerStatusValidator"/> 判定是否合法。
/// </summary>
public sealed record GameServerStatus
{
    /// <summary>服务端程序版本。</summary>
    public string? Version { get; init; }

    /// <summary>运行状态，如 <c>running</c>。</summary>
    public string? State { get; init; }

    /// <summary>正在使用的 PVF 的 sha256，64 位十六进制。</summary>
    public string? PvfSha256 { get; init; }

    public int? Online { get; init; }

    public DateTimeOffset? StartedAt { get; init; }

    /// <summary><c>DNF.exe</c> 的启动方式，如 <c>a21</c>。</summary>
    public string? Launch { get; init; }

    /// <summary>Channel 公共地址。</summary>
    public ChannelEndpoint? Channel { get; init; }

    public IReadOnlyList<int>? GamePorts { get; init; }

    /// <summary>注册、登录接口相对绑定地址的路径前缀，以 <c>/</c> 开头，如 <c>/api/gate/v1</c>。</summary>
    public string? Login { get; init; }

    /// <summary>服务端 GM 后台地址。</summary>
    public string? Admin { get; init; }

    /// <summary>是否开放注册。</summary>
    public bool? Registration { get; init; }
}
