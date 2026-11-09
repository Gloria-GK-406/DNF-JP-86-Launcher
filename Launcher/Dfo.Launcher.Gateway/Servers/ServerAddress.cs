using Dfo.Launcher.Gateway.Services;

namespace Dfo.Launcher.Gateway.Servers;

/// <summary>服务端绑定地址与 token 的规范化和校验（Document/GameServer-Interface.md 第 2 节）。</summary>
public static class ServerAddress
{
    /// <summary>
    /// 支持 <c>host:port</c>、域名和完整 URL；没写 scheme 时用 http。结果是只含
    /// <c>scheme://host[:port]</c> 且以 <c>/</c> 结尾的基地址。带路径、查询串、片段或用户信息的地址被拒绝。
    /// </summary>
    public static Uri Normalize(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new GatewayValidationException("address", "服务端地址不能为空。");
        }

        var text = address.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            throw new GatewayValidationException("address", $"服务端地址“{address}”不是合法的 http/https 地址。");
        }

        if (uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        {
            throw new GatewayValidationException("address", "服务端地址只能包含协议、主机和端口，不能带路径、查询串或用户信息。");
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/", UriKind.Absolute);
    }

    /// <summary>token 不能为空，也不能含空白或控制字符（它要原样放进 <c>Authorization</c> 头）。</summary>
    public static string ValidateToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            throw new GatewayValidationException("token", "授权 token 不能为空。");
        }

        if (token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c > '~'))
        {
            throw new GatewayValidationException("token", "授权 token 只能包含可见的 ASCII 字符。");
        }

        return token;
    }

    /// <summary>后台显示用的 token 掩码：固定前缀加末 4 位；不足 8 位时整体遮盖，避免末 4 位就是大半个 token。</summary>
    public static string MaskToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Length < 8 ? "••••" : "••••" + token[^4..];
    }
}
