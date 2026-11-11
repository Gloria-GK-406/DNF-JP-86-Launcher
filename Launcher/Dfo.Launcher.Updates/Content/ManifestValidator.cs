using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.Launcher.Updates.Content;

/// <summary>
/// 启动器侧的版本文件校验（RQ-036，设计稿第 10 节）：先调共享的 <see cref="ContentManifestRules"/>，
/// 再检查每个路径与游戏目录组合、<see cref="Path.GetFullPath(string)"/> 规范化后仍落在游戏目录之下。
/// 任何一条不满足，整份版本文件被拒绝。校验只做字符串运算，不访问文件系统。
/// </summary>
public static class ManifestValidator
{
    public static IReadOnlyList<string> Validate(ContentManifest manifest, string gameDirectory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        var errors = new List<string>(ContentManifestRules.Validate(manifest));
        if (manifest.Files is null)
        {
            return errors;
        }

        for (var i = 0; i < manifest.Files.Count; i++)
        {
            var file = manifest.Files[i];
            if (file is not null
                && ContentManifestRules.IsSafeRelativePath(file.Path)
                && !TryResolvePath(gameDirectory, file.Path, out _))
            {
                errors.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"files[{i}] 的路径“{file.Path}”规范化后落在游戏目录之外。"));
            }
        }

        return errors;
    }

    /// <summary>
    /// 把以 <c>/</c> 分隔的相对路径解析为游戏目录下的完整路径。路径不满足
    /// <see cref="ContentManifestRules.IsSafeRelativePath"/>，或规范化后不在游戏目录之下（含等于游戏目录本身）时返回 false。
    /// 应用更新时对每个目标路径再调一次，与校验共用这段代码。
    /// </summary>
    public static bool TryResolvePath(string gameDirectory, string? relativePath, [NotNullWhen(true)] out string? fullPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        fullPath = null;
        if (!ContentManifestRules.IsSafeRelativePath(relativePath))
        {
            return false;
        }

        var full = Path.GetFullPath(gameDirectory);
        var root = Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Join(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (candidate.Length <= root.Length
            || !candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    /// <summary>同 <see cref="TryResolvePath"/>，不合法时抛 <see cref="InvalidOperationException"/>。</summary>
    public static string ResolvePath(string gameDirectory, string relativePath) =>
        TryResolvePath(gameDirectory, relativePath, out var fullPath)
            ? fullPath
            : throw new InvalidOperationException($"路径“{relativePath}”不合法或落在游戏目录之外。");
}

/// <summary><see cref="ContentManifestVerifier.Verify"/> 的结果状态。</summary>
public enum ManifestVerificationStatus
{
    Valid,

    /// <summary>信任根未配置，没有做任何校验。</summary>
    TrustNotConfigured,

    /// <summary>签名缺失、无效或不是信任根签的，或者原文不是合法 JSON。</summary>
    InvalidSignature,

    /// <summary>签名有效，但内容不符合模型或 <see cref="ManifestValidator"/> 的规则。</summary>
    InvalidContent,
}

public sealed record ManifestVerification(
    ManifestVerificationStatus Status,
    VerifiedContentManifest? Manifest,
    IReadOnlyList<string> Errors)
{
    public bool Succeeded => this.Status == ManifestVerificationStatus.Valid && this.Manifest is not null;
}

/// <summary>
/// 已用信任根验签、并通过 <see cref="ManifestValidator"/> 校验的版本文件，附原文（写 <c>installed.json</c> 用）。
/// 只能由 <see cref="ContentManifestVerifier"/> 构造，所以持有它就意味着信任根已配置且校验已通过。
/// </summary>
public sealed class VerifiedContentManifest
{
    internal VerifiedContentManifest(ContentManifest manifest, string json)
    {
        this.Manifest = manifest;
        this.Json = json;
    }

    public ContentManifest Manifest { get; }

    /// <summary>网关返回的原文，未经任何改写。</summary>
    public string Json { get; }

    public string Version => this.Manifest.Version;
}

/// <summary>验签加启动器侧校验：<see cref="SignedDocument.Parse{T}"/> 之后接 <see cref="ManifestValidator.Validate"/>。</summary>
public static class ContentManifestVerifier
{
    public static ManifestVerification Verify(string? json, UpdateTrust trust, string gameDirectory)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        if (!trust.IsConfigured)
        {
            return new ManifestVerification(ManifestVerificationStatus.TrustNotConfigured, null, ["没有配置签名信任根。"]);
        }

        var parsed = SignedDocument.Parse<ContentManifest>(json, trust.Verifier!);
        switch (parsed.Status)
        {
            case SignedDocumentStatus.InvalidSignature:
                return new ManifestVerification(ManifestVerificationStatus.InvalidSignature, null, ["版本文件的签名无效。"]);
            case SignedDocumentStatus.InvalidContent:
                return new ManifestVerification(ManifestVerificationStatus.InvalidContent, null, ["版本文件的内容不符合格式。"]);
        }

        var errors = ManifestValidator.Validate(parsed.Value!, gameDirectory);
        return errors.Count > 0
            ? new ManifestVerification(ManifestVerificationStatus.InvalidContent, null, errors)
            : new ManifestVerification(ManifestVerificationStatus.Valid, new VerifiedContentManifest(parsed.Value!, json!), []);
    }
}
