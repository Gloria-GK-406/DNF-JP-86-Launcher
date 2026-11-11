using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Downloads;

/// <summary>
/// 为私有存储桶里的对象生成 COS 预签名 GET 链接（q-sign-algorithm=sha1，见 COS 文档"请求签名"）。
/// 授权 key 取自 <see cref="CosCredentialStore"/>（后台更换后立即生效），只签发它的存储桶域名上的地址；
/// 签名只签 <c>host</c> 头与查询参数，查询参数里的限速（<c>x-cos-traffic-limit</c>）因此删不掉。
/// 签名在本地计算，不调用云端接口。签出的链接只能用 GET 访问。
/// </summary>
public sealed class CosUrlSigner
{
    /// <summary>COS 单连接限速的下限与上限（bit/s）。</summary>
    public const long MinTrafficLimit = 819_200;

    public const long MaxTrafficLimit = 838_860_800;

    private readonly CosOptions options;
    private readonly CosCredentialStore store;
    private readonly TimeProvider timeProvider;

    public CosUrlSigner(IOptions<GatewayOptions> options, CosCredentialStore store, TimeProvider timeProvider)
    {
        this.options = options.Value.Cos;
        this.store = store;
        this.timeProvider = timeProvider;
    }

    /// <summary>当前生效的授权 key；没有时签发未启用。</summary>
    public CosCredentials? Credentials => this.store.Current.Credentials;

    /// <summary>授权 key 的代次：每次更换加一。</summary>
    public long Generation => this.store.Current.Generation;

    public bool Enabled => this.Credentials is not null;

    public TimeSpan LinkLifetime => TimeSpan.FromSeconds(this.options.LinkLifetimeSeconds);

    /// <summary>签发已启用，且地址是 https、主机就是当前授权 key 的存储桶。</summary>
    public bool CanSign(Uri uri) => CanSign(uri, this.Credentials);

    /// <summary>地址是 https、主机就是 <paramref name="credentials"/> 的存储桶，且不带查询串与片段。</summary>
    public static bool CanSign(Uri uri, CosCredentials? credentials)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return credentials is not null
            && uri.IsAbsoluteUri
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, credentials.Host, StringComparison.OrdinalIgnoreCase)
            && uri.Query.Length == 0
            && uri.Fragment.Length == 0;
    }

    /// <summary>用当前授权 key 生成签名链接（带配置的限速），返回链接与过期时间。调用前先用 <see cref="CanSign(Uri)"/> 判断。</summary>
    public (Uri Url, DateTimeOffset ExpiresAt) Sign(Uri uri) =>
        this.Sign(uri, this.Credentials ?? throw new InvalidOperationException("没有授权 key，不能签名。"), trafficLimit: true);

    /// <summary>
    /// 用指定的授权 key 签名。<paramref name="trafficLimit"/> 为 false 时不带限速参数
    /// （验证授权 key 时用，列存储桶的请求不接受限速）。
    /// </summary>
    public (Uri Url, DateTimeOffset ExpiresAt) Sign(Uri uri, CosCredentials credentials, bool trafficLimit)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (!CanSign(uri, credentials))
        {
            throw new ArgumentException("地址不在授权 key 的存储桶上，不能签名。", nameof(uri));
        }

        var now = this.timeProvider.GetUtcNow();
        // 起点往前留一分钟，容忍本机与 COS 的时钟偏差。
        var start = now.ToUnixTimeSeconds() - 60;
        var expiresAt = now + this.LinkLifetime;
        var keyTime = string.Create(CultureInfo.InvariantCulture, $"{start};{expiresAt.ToUnixTimeSeconds()}");

        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (trafficLimit && this.options.TrafficLimitBitsPerSecond > 0)
        {
            parameters["x-cos-traffic-limit"] = this.options.TrafficLimitBitsPerSecond.ToString(CultureInfo.InvariantCulture);
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var headerText = "host=" + Encode(uri.Host.ToLowerInvariant());
        var parameterText = string.Join('&', parameters.Select(pair => Encode(pair.Key) + "=" + Encode(pair.Value)));
        var httpString = $"get\n{path}\n{parameterText}\n{headerText}\n";
        var stringToSign = $"sha1\n{keyTime}\n{Hex(SHA1.HashData(Encoding.UTF8.GetBytes(httpString)))}\n";
        var signKey = Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(credentials.SecretKey), Encoding.UTF8.GetBytes(keyTime)));
        var signature = Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(signKey), Encoding.UTF8.GetBytes(stringToSign)));

        var query = new StringBuilder()
            .Append("q-sign-algorithm=sha1")
            .Append("&q-ak=").Append(Encode(credentials.SecretId))
            .Append("&q-sign-time=").Append(Encode(keyTime))
            .Append("&q-key-time=").Append(Encode(keyTime))
            .Append("&q-header-list=host")
            .Append("&q-url-param-list=").Append(Encode(string.Join(';', parameters.Keys)))
            .Append("&q-signature=").Append(signature);
        foreach (var (key, value) in parameters)
        {
            query.Append('&').Append(Encode(key)).Append('=').Append(Encode(value));
        }

        var builder = new UriBuilder(uri) { Query = query.ToString() };
        return (builder.Uri, expiresAt);
    }

    /// <summary>RFC 3986 编码，十六进制大写（COS 签名要求）。</summary>
    private static string Encode(string value) => Uri.EscapeDataString(value);

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
