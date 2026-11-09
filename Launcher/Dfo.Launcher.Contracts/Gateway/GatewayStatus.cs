namespace Dfo.Launcher.Contracts.Gateway;

/// <summary><see cref="GatewayStatus.Status"/> 的取值。</summary>
public static class GatewayStates
{
    public const string Ready = "ready";
    public const string Maintenance = "maintenance";
    public const string Unavailable = "unavailable";
}

/// <summary><see cref="GatewayStatus.Reason"/> 的取值，只在 <see cref="GatewayStates.Unavailable"/> 时出现。</summary>
public static class UnavailableReasons
{
    /// <summary>服务端未绑定、无效或失联。</summary>
    public const string Server = "server";

    /// <summary>服务端的 PVF 与有效版本文件中的 <c>Script.pvf</c> 不一致。</summary>
    public const string Pvf = "pvf";
}

/// <summary><c>GET api/launcher/v2/status</c> 的响应（设计稿第 4.2 节）。</summary>
public sealed record GatewayStatus
{
    public required string Status { get; init; }

    /// <summary>只在 <see cref="GatewayStates.Unavailable"/> 时出现。</summary>
    public string? Reason { get; init; }

    /// <summary>只在 <see cref="GatewayStates.Ready"/> 时出现。</summary>
    public ServerInfo? Server { get; init; }

    public static GatewayStatus Ready(ServerInfo server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return new GatewayStatus { Status = GatewayStates.Ready, Server = server };
    }

    public static GatewayStatus Maintenance() => new() { Status = GatewayStates.Maintenance };

    public static GatewayStatus Unavailable(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new GatewayStatus { Status = GatewayStates.Unavailable, Reason = reason };
    }
}

/// <summary>就绪时告诉启动器的服务器信息，均由绑定的游戏服务端报告、网关转述。</summary>
public sealed record ServerInfo
{
    /// <summary><c>DNF.exe</c> 的启动方式，如 <c>a21</c>。</summary>
    public required string Launch { get; init; }

    public required ChannelEndpoint Channel { get; init; }

    /// <summary>是否开放注册。</summary>
    public required bool Registration { get; init; }
}
