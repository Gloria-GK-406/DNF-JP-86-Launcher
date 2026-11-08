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
    /// 游戏版本文件的结构：<c>schema</c> 为 1；版本号合法；<c>objectBase</c> 是 http/https 绝对地址；
    /// <c>files</c> 非空、没有空元素、路径不越界且不重复（忽略大小写）、sha256 为 64 位十六进制、大小非负；
    /// <c>protect</c> 模式合法。
    /// </summary>
    public static List<ReleaseError> ValidateContent(ContentManifest manifest)
    {
        var messages = new List<string>();
        if (manifest.Schema != ContentManifest.CurrentSchema)
        {
            messages.Add(string.Create(CultureInfo.InvariantCulture, $"schema 必须为 {ContentManifest.CurrentSchema}，实际为 {manifest.Schema}。"));
        }

        if (!ReleaseVersion.TryParse(manifest.Version, out _))
        {
            messages.Add($"版本号“{manifest.Version}”不合法。");
        }

        if (!IsHttpUrl(manifest.ObjectBase, allowQuery: false))
        {
            messages.Add($"objectBase“{manifest.ObjectBase}”不是不带查询串的 http/https 绝对地址。");
        }

        if (manifest.Files is null || manifest.Files.Count == 0)
        {
            messages.Add("files 不能为空。");
        }
        else
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < manifest.Files.Count; i++)
            {
                var file = manifest.Files[i];
                var at = string.Create(CultureInfo.InvariantCulture, $"files[{i}]");
                if (file is null)
                {
                    messages.Add($"{at} 是空元素。");
                    continue;
                }

                if (!IsSafeRelativePath(file.Path))
                {
                    messages.Add($"{at} 的路径“{file.Path}”越界或不合法（不能是绝对路径，不能含 \\、:、空段、. 或 ..）。");
                }
                else if (!paths.Add(file.Path))
                {
                    messages.Add($"{at} 的路径“{file.Path}”与前面的条目重复（忽略大小写）。");
                }

                if (!IsSha256(file.Sha256))
                {
                    messages.Add($"{at} 的 sha256 不是 64 位十六进制。");
                }

                if (file.Size < 0 || file.Zsize is < 0)
                {
                    messages.Add($"{at} 的 size 或 zsize 为负数。");
                }
            }
        }

        try
        {
            _ = new ProtectMatcher(manifest.Protect ?? []);
        }
        catch (ArgumentException exception)
        {
            messages.Add("protect 模式不合法：" + exception.Message);
        }

        return Collapse(messages);
    }

    /// <summary>启动器配置的结构：版本号合法；<c>url</c> 是 http/https 绝对地址；sha256 为 64 位十六进制；大小为正。</summary>
    public static List<ReleaseError> ValidateLauncher(LauncherManifest manifest)
    {
        var messages = new List<string>();
        if (!ReleaseVersion.TryParse(manifest.Version, out _))
        {
            messages.Add($"版本号“{manifest.Version}”不合法。");
        }

        if (!IsHttpUrl(manifest.Url, allowQuery: true))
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

    /// <summary>
    /// 以 <c>/</c> 分隔的相对路径，不能写出游戏目录：非空；不以 <c>/</c> 开头；不含 <c>\</c>、<c>:</c>（盘符、备用数据流）
    /// 与控制字符；没有空段、<c>.</c> 或 <c>..</c>。
    /// </summary>
    public static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Any(c => c is '\\' or ':' || char.IsControl(c)))
        {
            return false;
        }

        return path.Split('/').All(segment => segment is not ("" or "." or ".."));
    }

    public static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    public static ReleaseError Invalid(string message) => new(Admin.AdminErrorCodes.InvalidManifest, message);

    private static bool IsHttpUrl(string? text, bool allowQuery) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrEmpty(uri.Host)
        && uri.Fragment.Length == 0
        && (allowQuery || uri.Query.Length == 0);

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
