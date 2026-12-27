namespace Dfo.Launcher.Contracts.Gateway;

/// <summary>注册与登录的请求体，与游戏服务端 <c>/api/gate/v1</c> 一致。</summary>
public sealed record CredentialsRequest(string LoginId, string Password);

/// <summary>确认密码只在界面比对，不随请求发送。</summary>
public sealed record PasswordChangeRequest(string LoginId, string OldPassword, string NewPassword)
{
    public override string ToString() => nameof(PasswordChangeRequest);
}

/// <summary>仅在收到 HTTP 204 时生成的本地成功标记。</summary>
public sealed record PasswordChanged;

/// <summary>注册成功的响应体。</summary>
public sealed record RegisterResponse(string LoginId);

/// <summary>登录成功的响应体：<c>{mId,ticket,expiresAtUtc,channel{host,port}}</c>。</summary>
public sealed record LoginResponse(
    string MId,
    string Ticket,
    DateTimeOffset ExpiresAtUtc,
    ChannelEndpoint Channel);
