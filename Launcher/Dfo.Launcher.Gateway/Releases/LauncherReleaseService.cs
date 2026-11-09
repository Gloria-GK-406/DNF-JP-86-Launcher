using System.Globalization;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Releases;

/// <summary>添加启动器版本的结果：成功时 <see cref="Record"/> 非空。</summary>
public sealed record LauncherAddResult(LauncherPreview Preview, VersionRecord? Record);

/// <summary>
/// 启动器版本的预检与添加（RQ-014、AC-014）：签名 → 结构 → 版本号严格大于有效版本 →
/// 下载安装包核对 sha256 与大小。某一步失败就不做后面的步骤；签名通过前不访问任何地址。
/// </summary>
public sealed class LauncherReleaseService(
    LauncherVersionService versions,
    CdnClient cdn,
    IOptions<GatewayOptions> options)
{
    private const string Label = "启动器配置文件";

    public async Task<LauncherPreview> PreviewAsync(string? manifestJson, CancellationToken cancellationToken = default)
    {
        static LauncherPreview Fail(params ReleaseError[] errors) => new() { Valid = false, Errors = errors };

        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return Fail(ManifestRules.Invalid($"{Label}为空。"));
        }

        if (ManifestRules.CheckSignature(manifestJson, options.Value.SigningPublicKey, Label) is { } signatureError)
        {
            return Fail(signatureError);
        }

        var errors = new List<ReleaseError>();
        var manifest = ManifestRules.Deserialize<LauncherManifest>(manifestJson, Label, errors);
        if (manifest is null)
        {
            return Fail([.. errors]);
        }

        errors.AddRange(ManifestRules.ValidateLauncher(manifest));
        if (errors.Count > 0)
        {
            return Fail([.. errors]);
        }

        var effective = versions.GetEffective();
        var preview = new LauncherPreview
        {
            Valid = false,
            Errors = errors,
            Version = manifest.Version,
            Url = manifest.Url,
            Size = manifest.Size,
            Sha256 = manifest.Sha256.ToLowerInvariant(),
            BaseVersion = effective?.Version,
        };

        if (effective is not null && ReleaseVersion.Parse(manifest.Version) <= ReleaseVersion.Parse(effective.Version))
        {
            errors.Add(new ReleaseError(
                Admin.AdminErrorCodes.VersionNotGreater,
                $"版本号 {manifest.Version} 必须大于当前有效版本 {effective.Version}。"));
            return preview with { Errors = [.. errors] };
        }

        var download = await cdn.DownloadAsync(new Uri(manifest.Url, UriKind.Absolute), manifest.Size, cancellationToken).ConfigureAwait(false);
        if (!download.Downloaded)
        {
            errors.Add(new ReleaseError(
                Admin.AdminErrorCodes.PackageUnavailable,
                $"安装包 {manifest.Url} 无法下载：{download.Detail}"));
        }
        else if (download.Detail is not null)
        {
            errors.Add(new ReleaseError(Admin.AdminErrorCodes.PackageMismatch, download.Detail));
        }
        else if (download.Size != manifest.Size)
        {
            errors.Add(new ReleaseError(
                Admin.AdminErrorCodes.PackageMismatch,
                string.Create(CultureInfo.InvariantCulture, $"安装包大小为 {download.Size} 字节，与配置的 {manifest.Size} 不符。")));
        }
        else if (!string.Equals(download.Sha256, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(new ReleaseError(
                Admin.AdminErrorCodes.PackageMismatch,
                $"安装包的 sha256 为 {download.Sha256}，与配置的 {manifest.Sha256.ToLowerInvariant()} 不符。"));
        }

        return preview with { Valid = errors.Count == 0, Errors = [.. errors], PackageVerified = errors.Count == 0 };
    }

    /// <summary>预检通过后写入（立即成为有效版本）并写操作记录。<paramref name="notes"/> 原样保存，不能为空白。</summary>
    public async Task<LauncherAddResult> AddAsync(string? manifestJson, string? notes, CancellationToken cancellationToken = default)
    {
        ReleaseNotes.Validate(notes);
        var preview = await this.PreviewAsync(manifestJson, cancellationToken).ConfigureAwait(false);
        if (!preview.Valid)
        {
            return new LauncherAddResult(preview, null);
        }

        return new LauncherAddResult(preview, versions.Add(manifestJson!, notes!));
    }
}
