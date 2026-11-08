using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Services;

/// <summary>
/// 游戏内容版本：只插入与读取，最后添加的一条为有效版本（RQ-014）。
/// 签名、结构、CDN 抽查与差异摘要由 <see cref="Releases.ContentReleaseService"/> 在 <see cref="Add"/> 之前完成；
/// 管理 API 只经由它添加。
/// </summary>
public sealed class ContentVersionService(
    ContentVersionRepository repository,
    GatewayDatabase database,
    AuditService audit,
    TimeProvider timeProvider)
{
    /// <summary>有效版本（含版本文件原文）；还没有任何版本时为 null。</summary>
    public VersionRecord? GetEffective() => repository.GetLatest();

    /// <summary>全部版本，新的在前。</summary>
    public IReadOnlyList<VersionRecord> List() => repository.List();

    /// <summary>
    /// 添加版本：解析版本文件，要求版本号严格大于有效版本，提取 <c>Script.pvf</c> 的 sha256，
    /// 原文与更新内容原样保存。添加后立即成为有效版本。
    /// </summary>
    public VersionRecord Add(string manifestJson, string notes)
    {
        var manifest = VersionRules.Parse<ContentManifest>(manifestJson, "版本文件");
        var version = VersionRules.ParseVersion(manifest.Version);
        ArgumentNullException.ThrowIfNull(notes);
        string? pvfSha256 = null;
        if (manifest.FindPvf() is { } pvf)
        {
            if (pvf.Sha256.Length != 64 || !pvf.Sha256.All(char.IsAsciiHexDigit))
            {
                throw new GatewayValidationException("manifest", $"{ContentManifest.PvfPath} 的 sha256 不是 64 位十六进制。");
            }

            pvfSha256 = pvf.Sha256.ToLowerInvariant();
        }

        return database.Write(transaction =>
        {
            VersionRules.EnsureGreater(version, repository.GetLatest(transaction));
            var record = repository.Insert(transaction, version.ToString(), manifestJson, pvfSha256, notes, timeProvider.GetUtcNow());
            audit.Append(transaction, AuditActions.ContentAdd, record.Version);
            return record;
        });
    }
}

/// <summary>启动器版本：只插入与读取，最后添加的一条为有效版本（RQ-014）。</summary>
public sealed class LauncherVersionService(
    LauncherVersionRepository repository,
    GatewayDatabase database,
    AuditService audit,
    TimeProvider timeProvider)
{
    public VersionRecord? GetEffective() => repository.GetLatest();

    /// <summary>全部版本，新的在前。</summary>
    public IReadOnlyList<VersionRecord> List() => repository.List();

    /// <summary>添加启动器版本：要求版本号严格大于有效版本，原文与更新内容原样保存。</summary>
    public VersionRecord Add(string manifestJson, string notes)
    {
        var manifest = VersionRules.Parse<LauncherManifest>(manifestJson, "启动器配置文件");
        var version = VersionRules.ParseVersion(manifest.Version);
        ArgumentNullException.ThrowIfNull(notes);
        return database.Write(transaction =>
        {
            VersionRules.EnsureGreater(version, repository.GetLatest(transaction));
            var record = repository.Insert(transaction, version.ToString(), manifestJson, notes, timeProvider.GetUtcNow());
            audit.Append(transaction, AuditActions.LauncherAdd, record.Version);
            return record;
        });
    }
}

/// <summary>更新日志的一页（公开 API <c>changelog</c>）。</summary>
public sealed class ChangelogService(ChangelogRepository repository)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public ChangelogPage GetPage(int page, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaxPageSize);
        var (items, total) = repository.Page((long)(page - 1) * pageSize, pageSize);
        return new ChangelogPage { Items = items, Page = page, PageSize = pageSize, Total = total };
    }
}

internal static class VersionRules
{
    public static T Parse<T>(string json, string label)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new GatewayValidationException("manifest", $"{label}为空。");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, ContractJson.Options)
                ?? throw new GatewayValidationException("manifest", $"{label}为空。");
        }
        catch (JsonException exception)
        {
            throw new GatewayValidationException("manifest", $"{label}不是合法的 JSON：{exception.Message}");
        }
    }

    public static ReleaseVersion ParseVersion(string text) =>
        ReleaseVersion.TryParse(text, out var version)
            ? version
            : throw new GatewayValidationException("version", $"版本号“{text}”不合法。");

    public static void EnsureGreater(ReleaseVersion version, VersionRecord? effective)
    {
        if (effective is not null && version <= ReleaseVersion.Parse(effective.Version))
        {
            throw new GatewayValidationException(
                "version",
                $"版本号 {version} 必须大于当前有效版本 {effective.Version}。");
        }
    }
}
