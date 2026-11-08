using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Releases;

/// <summary>添加游戏版本的结果：成功时 <see cref="Record"/> 非空。</summary>
public sealed record ContentAddResult(ContentPreview Preview, VersionRecord? Record);

/// <summary>
/// 游戏版本的预检与添加（RQ-014、AC-014、设计稿第 4.6 节）。预检依次校验：
/// <list type="number">
/// <item>签名（公钥为空时 <c>signing_key_not_configured</c>）；</item>
/// <item>结构：<c>schema</c> 为 1、<c>files</c> 无空元素、路径不越界等（<see cref="ManifestRules.ValidateContent"/>）；</item>
/// <item>版本号严格大于有效版本；</item>
/// <item>CDN 抽查：最多 <see cref="MaxSpotChecks"/> 个对象，<c>Script.pvf</c> 优先，其次是相对有效版本新增的对象。</item>
/// </list>
/// 某一步失败就不做后面的步骤；签名通过前不解析内容、不访问任何地址。
/// </summary>
public sealed class ContentReleaseService(
    ContentVersionService versions,
    MaintenanceService maintenance,
    CdnClient cdn,
    IOptions<GatewayOptions> options)
{
    public const int MaxSpotChecks = 3;

    private const string Label = "版本文件";

    public async Task<ContentPreview> PreviewAsync(string? manifestJson, CancellationToken cancellationToken = default)
    {
        var inMaintenance = maintenance.Get();
        ContentPreview Fail(params ReleaseError[] errors) =>
            new() { Valid = false, Errors = errors, Maintenance = inMaintenance };

        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return Fail(ManifestRules.Invalid($"{Label}为空。"));
        }

        if (ManifestRules.CheckSignature(manifestJson, options.Value.SigningPublicKey, Label) is { } signatureError)
        {
            return Fail(signatureError);
        }

        var errors = new List<ReleaseError>();
        var manifest = ManifestRules.Deserialize<ContentManifest>(manifestJson, Label, errors);
        if (manifest is null)
        {
            return Fail([.. errors]);
        }

        errors.AddRange(ManifestRules.ValidateContent(manifest));
        if (errors.Count > 0)
        {
            return Fail([.. errors]);
        }

        var effective = versions.GetEffective();
        var baseManifest = effective is null ? null : TryParse(effective.ManifestJson);
        var preview = Summarize(manifest, baseManifest, effective?.Version) with
        {
            Valid = false,
            Errors = errors,
            Maintenance = inMaintenance,
        };

        if (effective is not null && ReleaseVersion.Parse(manifest.Version) <= ReleaseVersion.Parse(effective.Version))
        {
            errors.Add(new ReleaseError(
                Admin.AdminErrorCodes.VersionNotGreater,
                $"版本号 {manifest.Version} 必须大于当前有效版本 {effective.Version}。"));
            return preview with { Errors = [.. errors] };
        }

        var checks = new List<SpotCheck>();
        foreach (var file in PickSpotChecks(manifest, baseManifest))
        {
            var uri = manifest.GetObjectUri(file);
            var result = await cdn.CheckAsync(uri, cancellationToken).ConfigureAwait(false);
            checks.Add(new SpotCheck(file.Path, file.Sha256.ToLowerInvariant(), uri.AbsoluteUri, result.Ok, result.StatusCode, result.Method, result.Detail));
            if (!result.Ok)
            {
                errors.Add(new ReleaseError(
                    Admin.AdminErrorCodes.ObjectUnavailable,
                    $"CDN 上的 {file.Path}（{uri.AbsoluteUri}）无法下载：{result.Detail}"));
            }
        }

        return preview with { Valid = errors.Count == 0, Errors = [.. errors], SpotChecks = checks };
    }

    /// <summary>
    /// 先跑一遍预检，通过后写入（立即成为有效版本）并写操作记录。<paramref name="notes"/> 原样保存，不能为空白。
    /// 不在维护中也照常添加，由调用方提醒。
    /// </summary>
    public async Task<ContentAddResult> AddAsync(string? manifestJson, string? notes, CancellationToken cancellationToken = default)
    {
        ReleaseNotes.Validate(notes);
        var preview = await this.PreviewAsync(manifestJson, cancellationToken).ConfigureAwait(false);
        if (!preview.Valid)
        {
            return new ContentAddResult(preview, null);
        }

        // 版本号在写事务里会再比较一次，防止两次添加并发时都通过预检。
        var record = versions.Add(manifestJson!, notes!);
        return new ContentAddResult(preview, record);
    }

    /// <summary>
    /// 与有效版本比较（路径忽略大小写，与 <see cref="ContentManifest.FindFile"/> 一致）。
    /// 没有有效版本时所有文件都算新增，没有不再使用的对象。
    /// </summary>
    public static ContentPreview Summarize(ContentManifest manifest, ContentManifest? previous, string? previousVersion)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var previousByPath = new Dictionary<string, ManifestFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in previous?.Files ?? [])
        {
            previousByPath.TryAdd(file.Path, file);
        }

        var currentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = 0;
        long download = 0;
        foreach (var file in manifest.Files)
        {
            currentPaths.Add(file.Path);
            if (!previousByPath.TryGetValue(file.Path, out var old)
                || !string.Equals(old.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                changed++;
                download += file.Zsize ?? file.Size;
            }
        }

        var currentObjects = manifest.Files.Select(file => file.Sha256.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var unused = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var file in previous?.Files ?? [])
        {
            var sha256 = file.Sha256.ToLowerInvariant();
            if (!currentObjects.Contains(sha256))
            {
                unused.TryAdd(sha256, file.Zsize ?? file.Size);
            }
        }

        return new ContentPreview
        {
            Valid = true,
            Errors = [],
            Maintenance = false,
            Version = manifest.Version,
            ObjectBase = manifest.ObjectBase,
            FileCount = manifest.Files.Count,
            TotalSize = manifest.Files.Sum(file => file.Size),
            PvfSha256 = manifest.FindPvf()?.Sha256.ToLowerInvariant(),
            BaseVersion = previousVersion,
            ChangedFiles = changed,
            DownloadBytes = download,
            RemovedFiles = previousByPath.Keys.Count(path => !currentPaths.Contains(path)),
            UnusedObjects = [.. unused.Keys],
            UnusedBytes = unused.Values.Sum(),
        };
    }

    /// <summary>抽查对象：<c>Script.pvf</c> 优先，其次是有效版本里没有的对象（刚上传、最可能漏传），再按文件顺序补足；同一对象只查一次。</summary>
    public static IReadOnlyList<ManifestFile> PickSpotChecks(ContentManifest manifest, ContentManifest? previous)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var previousObjects = (previous?.Files ?? [])
            .Select(file => file.Sha256.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var ordered = new List<ManifestFile>();
        if (manifest.FindPvf() is { } pvf)
        {
            ordered.Add(pvf);
        }

        ordered.AddRange(manifest.Files.Where(file => !previousObjects.Contains(file.Sha256.ToLowerInvariant())));
        ordered.AddRange(manifest.Files);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. ordered.Where(file => seen.Add(file.Sha256.ToLowerInvariant())).Take(MaxSpotChecks)];
    }

    /// <summary>解析有效版本的原文；坏条目（空元素、sha256 不合法）不参与比较。</summary>
    private static ContentManifest? TryParse(string json)
    {
        try
        {
            var parsed = System.Text.Json.JsonSerializer.Deserialize<ContentManifest>(json, ContractJson.Options);
            return parsed is null
                ? null
                : parsed with { Files = [.. parsed.Files.Where(file => file is not null && ManifestRules.IsSha256(file.Sha256))] };
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

/// <summary>更新内容（会出现在启动器的更新日志里）。</summary>
internal static class ReleaseNotes
{
    public static void Validate(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            throw new GatewayValidationException("notes", "更新内容不能为空。");
        }
    }
}
