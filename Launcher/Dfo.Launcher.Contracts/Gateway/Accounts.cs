namespace Dfo.Launcher.Contracts.Gateway;

/// <summary>注册与登录的请求体，与游戏服务端 <c>/api/launcher/v1</c> 一致。</summary>
public sealed record CredentialsRequest(string LoginId, string Password);

/// <summary>注册成功的响应体。</summary>
public sealed record RegisterResponse(string LoginId);

/// <summary>登录成功的响应体：<c>{mId,ticket,expiresAtUtc,channel{host,port}}</c>。</summary>
public sealed record LoginResponse(
    string MId,
    string Ticket,
    DateTimeOffset ExpiresAtUtc,
    ChannelEndpoint Channel);
