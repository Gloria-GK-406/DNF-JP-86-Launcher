namespace Dfo.Launcher.Contracts;

/// <summary>Channel 公共地址，网关公开 API 与游戏服务端接口共用。</summary>
public sealed record ChannelEndpoint(string Host, int Port);
