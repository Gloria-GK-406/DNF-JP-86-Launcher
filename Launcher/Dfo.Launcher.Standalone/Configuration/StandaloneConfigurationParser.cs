using System.Net;

namespace Dfo.Launcher.Standalone.Configuration;

/// <summary>
/// 解析 <c>Launcher.ini</c>：只有一个 <c>[Launcher]</c> 节，节中只有 <c>BaseUrl</c> 与 <c>Token</c>，都必填、各一次；
/// 节名与键名区分大小写；<c>;</c>、<c>#</c> 开头的行是注释。错误消息只指出键名，不带任何值。
/// </summary>
public static class StandaloneConfigurationParser
{
    public const int MinimumTokenLength = 32;

    private const string SectionName = "[Launcher]";
    private const string BaseUrlKey = "BaseUrl";
    private const string TokenKey = "Token";

    public static StandaloneConfiguration Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sectionSeen = false;
        string? baseUrl = null;
        string? token = null;
        foreach (var rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (sectionSeen || !string.Equals(line, SectionName, StringComparison.Ordinal))
                {
                    throw StructureError();
                }

                sectionSeen = true;
                continue;
            }

            var separator = line.IndexOf('=');
            if (!sectionSeen || separator <= 0)
            {
                throw StructureError();
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            switch (key)
            {
                case BaseUrlKey:
                    baseUrl = Assign(key, baseUrl, value);
                    break;
                case TokenKey:
                    token = Assign(key, token, value);
                    break;
                default:
                    throw StructureError();
            }
        }

        if (!sectionSeen)
        {
            throw new LauncherConfigurationException("Launcher.ini 缺少 [Launcher] 节。");
        }

        if (baseUrl is null)
        {
            throw Missing(BaseUrlKey);
        }

        if (token is null)
        {
            throw Missing(TokenKey);
        }

        return new StandaloneConfiguration(ParseBaseUrl(baseUrl), ParseToken(token));
    }

    private static string Assign(string key, string? existing, string value)
    {
        if (existing is not null)
        {
            throw new LauncherConfigurationException($"Launcher.ini 中的 {key} 重复。");
        }

        if (value.Length == 0)
        {
            throw new LauncherConfigurationException($"Launcher.ini 中的 {key} 为空。");
        }

        return value;
    }

    /// <summary>
    /// 绝对 http(s) 地址；http 只接受 loopback；不带 userinfo、query、fragment；路径为空或只有 <c>/</c>。
    /// 规范化为 <c>scheme://host:port/</c>。
    /// </summary>
    private static Uri ParseBaseUrl(string value)
    {
        // 空的 ?、# 与 @ 在 Uri 的 Query、Fragment、UserInfo 上看不出来，直接按原文拒绝。
        if (value.IndexOfAny(['?', '#', '@', '\\']) >= 0
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0
            || !string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal)
            || (uri.Scheme == Uri.UriSchemeHttp && !IsLoopback(uri)))
        {
            throw Invalid(BaseUrlKey);
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/", UriKind.Absolute);
    }

    private static string ParseToken(string value)
    {
        if (value.Length < MinimumTokenLength || value.Any(character => character is < '\x21' or > '\x7E'))
        {
            throw Invalid(TokenKey);
        }

        return value;
    }

    /// <summary>与联网版相同：<c>localhost</c> 或回环 IP。</summary>
    private static bool IsLoopback(Uri uri) =>
        string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(uri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address));

    private static LauncherConfigurationException StructureError() =>
        new("Launcher.ini 只能包含 [Launcher] 下的 BaseUrl 与 Token。");

    private static LauncherConfigurationException Missing(string key) => new($"Launcher.ini 缺少 {key}。");

    private static LauncherConfigurationException Invalid(string key) => new($"Launcher.ini 中的 {key} 无效。");
}
