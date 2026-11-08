using System.Globalization;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.Launcher.Gateway.Releases;

/// <summary>版本文件与启动器配置的签名和结构校验，不访问网络。</summary>
internal static class ManifestRules
{
    /// <summary>结构错误最多列出几条，其余合并为一句，避免几千个坏条目撑大响应。</summary>
    public const int MaxListedErrors = 20;

    /// <summary>
    /// 校验签名：公钥未配置 → <c>signing_key_not_configured</c>；签名缺失、无效或不是该密钥签的 → <c>invalid_signature</c>。
    /// 通过时返回 null。
    /// </summary>
    public static ReleaseError? CheckSignature(string json, string? publicKey, string label)
    {
        if (string.IsNullOrWhiteSpace(publicKey))
        {
            return new ReleaseError(
                Admin.AdminErrorCodes.SigningKeyNotConfigured,
                "网关没有配置签名公钥（Gateway:SigningPublicKey），不能添加版本。");
        }

        return new Ed25519Verifier(publicKey).Verify(json)
            ? null
            : new ReleaseError(Admin.AdminErrorCodes.InvalidSignature, $"{label}的签名无效，或不是用网关配置的密钥签的。");
    }

    public static T? Deserialize<T>(string json, string label, List<ReleaseError> errors)
        where T : class
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(json, ContractJson.Options);
            if (value is null)
            {
                errors.Add(Invalid($"{label}为空。"));
            }

            return value;
        }
        catch (JsonException exception)
        {
            errors.Add(Invalid($"{label}内容不符合格式：{exception.Message}"));
            return null;
        }
    }

    /// <summary>
    /// 游戏版本文件的结构，规则见共享的 <see cref="ContentManifestRules.Validate"/>（启动器使用版本文件前也按它校验，
    /// 两边一致才不会出现网关接受、启动器拒绝的版本）。
    /// </summary>
    public static List<ReleaseError> ValidateContent(ContentManifest manifest) =>
        Collapse([.. ContentManifestRules.Validate(manifest)]);

    /// <summary>启动器配置的结构：版本号合法；<c>url</c> 是 http/https 绝对地址；sha256 为 64 位十六进制；大小为正。</summary>
    public static List<ReleaseError> ValidateLauncher(LauncherManifest manifest)
    {
        var messages = new List<string>();
        if (!ReleaseVersion.TryParse(manifest.Version, out _))
        {
            messages.Add($"版本号“{manifest.Version}”不合法。");
        }

        if (!IsHttpUrl(manifest.Url))
        {
            messages.Add($"url“{manifest.Url}”不是 http/https 绝对地址。");
        }

        if (!IsSha256(manifest.Sha256))
        {
            messages.Add("sha256 不是 64 位十六进制。");
        }

        if (manifest.Size <= 0)
        {
            messages.Add("size 必须大于 0。");
        }

        return Collapse(messages);
    }

    /// <inheritdoc cref="ContentManifestRules.IsSha256"/>
    public static bool IsSha256(string? value) => ContentManifestRules.IsSha256(value);

    public static ReleaseError Invalid(string message) => new(Admin.AdminErrorCodes.InvalidManifest, message);

    private static bool IsHttpUrl(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrEmpty(uri.Host)
        && uri.Fragment.Length == 0;

    private static List<ReleaseError> Collapse(List<string> messages)
    {
        var errors = messages.Take(MaxListedErrors).Select(Invalid).ToList();
        if (messages.Count > MaxListedErrors)
        {
            errors.Add(Invalid(string.Create(
                CultureInfo.InvariantCulture,
                $"另有 {messages.Count - MaxListedErrors} 处问题未列出。")));
        }

        return errors;
    }
}
