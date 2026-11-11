using System.Text.RegularExpressions;
using Dfo.Launcher.Gateway.Services;

namespace Dfo.Launcher.Gateway.Downloads;

/// <summary>签发下载链接用的存储桶与子账号密钥。</summary>
public sealed partial record CosCredentials(string Bucket, string Region, string SecretId, string SecretKey)
{
    /// <summary>存储桶的默认访问域名。</summary>
    public string Host => $"{this.Bucket}.cos.{this.Region}.myqcloud.com";

    /// <summary>SecretId 只露出首尾各 4 位。</summary>
    public string SecretIdMask => MaskSecretId(this.SecretId);

    public static string MaskSecretId(string secretId)
    {
        ArgumentNullException.ThrowIfNull(secretId);
        return secretId.Length > 8 ? $"{secretId[..4]}••••••••{secretId[^4..]}" : "••••••••";
    }

    /// <summary>
    /// 去掉首尾空白后校验格式，返回规范化的值；不合法时抛带字段错误的 <see cref="GatewayValidationException"/>。
    /// 存储桶要带 APPID（<c>name-1250000000</c>），地域形如 <c>ap-beijing</c>。
    /// </summary>
    public static CosCredentials Validate(string? bucket, string? region, string? secretId, string? secretKey)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        bucket = bucket?.Trim() ?? string.Empty;
        region = region?.Trim() ?? string.Empty;
        secretId = secretId?.Trim() ?? string.Empty;
        secretKey = secretKey?.Trim() ?? string.Empty;
        if (!BucketPattern().IsMatch(bucket))
        {
            errors["bucket"] = bucket.Length == 0 ? "请填写存储桶。" : "存储桶要带 APPID，例如 name-1250000000。";
        }

        if (!RegionPattern().IsMatch(region))
        {
            errors["region"] = region.Length == 0 ? "请填写地域。" : "地域格式不对，例如 ap-beijing。";
        }

        if (!SecretPattern().IsMatch(secretId))
        {
            errors["secretId"] = secretId.Length == 0 ? "请填写 SecretId。" : "SecretId 只能包含字母和数字。";
        }

        if (!SecretPattern().IsMatch(secretKey))
        {
            errors["secretKey"] = secretKey.Length == 0 ? "请填写 SecretKey。" : "SecretKey 只能包含字母和数字。";
        }

        TextRules.ThrowIfAny(errors);
        return new CosCredentials(bucket, region, secretId, secretKey);
    }

    // 不带任何字段时 ToString 会打出 SecretKey，这里只给出不含密钥的描述。
    public override string ToString() => $"{this.Host} ({this.SecretIdMask})";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,48}-[0-9]{5,12}$")]
    private static partial Regex BucketPattern();

    [GeneratedRegex("^[a-z]{2,}(-[a-z0-9]+){1,3}$")]
    private static partial Regex RegionPattern();

    [GeneratedRegex("^[A-Za-z0-9]{8,128}$")]
    private static partial Regex SecretPattern();
}
