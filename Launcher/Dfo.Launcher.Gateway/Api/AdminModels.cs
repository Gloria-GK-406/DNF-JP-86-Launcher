using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Gateway.Downloads;
using Dfo.Launcher.Gateway.Releases;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Api;

// ---- 请求体：字段一律可空，缺失时由处理器给出字段错误，而不是让反序列化直接失败。----

public sealed record LoginRequest
{
    public string? Password { get; init; }
}

public sealed record NoticeRequest
{
    public string? Title { get; init; }

    public string? Body { get; init; }
}

public sealed record EventRequest
{
    public string? Name { get; init; }

    public string? Summary { get; init; }

    public DateTimeOffset? StartsAt { get; init; }

    public DateTimeOffset? EndsAt { get; init; }

    public bool? Carousel { get; init; }
}

/// <summary><paramref name="Manifest"/> 是版本文件或启动器配置的原文（字符串），原样保存。</summary>
public sealed record ManifestRequest
{
    public string? Manifest { get; init; }

    public string? Notes { get; init; }
}

public sealed record BindRequest
{
    public string? Name { get; init; }

    public string? Address { get; init; }

    public string? Token { get; init; }
}

public sealed record MaintenanceRequest
{
    public bool? Maintenance { get; init; }
}

/// <summary><c>POST downloads/credentials/verify</c>：要验证的授权 key。</summary>
public sealed record CosVerifyRequest
{
    public string? Bucket { get; init; }

    public string? Region { get; init; }

    public string? SecretId { get; init; }

    public string? SecretKey { get; init; }
}

/// <summary><c>POST downloads/credentials</c>：保存验证通过的那组值。</summary>
public sealed record CosSaveRequest
{
    public string? VerificationId { get; init; }
}

// ---- 响应体 ----

/// <summary><c>GET session</c>：是否已登录、是否已有后台账号。</summary>
public sealed record SessionView(bool Authenticated, bool Initialized);

/// <summary><c>PUT maintenance</c> 的结果。</summary>
public sealed record MaintenanceView(bool Maintenance);

/// <summary>概览里的一个版本。</summary>
public sealed record VersionSummary(string Version, DateTimeOffset AddedAt);

/// <summary>概览里的服务端：只有绑定与健康状况，详情见 <c>GET server</c>。</summary>
public sealed record ServerSummary
{
    public required bool Bound { get; init; }

    public string? Name { get; init; }

    public string? Health { get; init; }

    public string? HealthDetail { get; init; }
}

/// <summary><c>GET overview</c>。</summary>
public sealed record OverviewView
{
    public required bool Maintenance { get; init; }

    public required ServerSummary Server { get; init; }

    public VersionSummary? Content { get; init; }

    public VersionSummary? Launcher { get; init; }

    public required int NoticeCount { get; init; }

    /// <summary>进行中的活动数（与公开 API <c>events</c> 的口径相同）。</summary>
    public required int ActiveEventCount { get; init; }

    /// <summary>最近 <see cref="AdminApi.OverviewAuditCount"/> 条操作记录，新的在前。</summary>
    public required IReadOnlyList<AuditEntry> RecentAudit { get; init; }
}

/// <summary>游戏版本列表的一项。版本文件原文不在列表里返回。</summary>
public sealed record ContentVersionView
{
    public required long Id { get; init; }

    public required string Version { get; init; }

    public required DateTimeOffset AddedAt { get; init; }

    public required string Notes { get; init; }

    public string? ObjectBase { get; init; }

    public int? FileCount { get; init; }

    public long? TotalSize { get; init; }

    public string? PvfSha256 { get; init; }

    public static ContentVersionView From(VersionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var manifest = TryParse<ContentManifest>(record.ManifestJson);
        return new ContentVersionView
        {
            Id = record.Id,
            Version = record.Version,
            AddedAt = record.AddedAt,
            Notes = record.Notes,
            ObjectBase = manifest?.ObjectBase,
            FileCount = manifest?.Files.Count,
            TotalSize = manifest?.Files.Sum(file => file?.Size ?? 0),
            PvfSha256 = record.PvfSha256,
        };
    }

    internal static T? TryParse<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, ContractJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>启动器版本列表的一项。</summary>
public sealed record LauncherVersionView
{
    public required long Id { get; init; }

    public required string Version { get; init; }

    public required DateTimeOffset AddedAt { get; init; }

    public required string Notes { get; init; }

    public string? Url { get; init; }

    public string? Sha256 { get; init; }

    public long? Size { get; init; }

    public static LauncherVersionView From(VersionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var manifest = ContentVersionView.TryParse<LauncherManifest>(record.ManifestJson);
        return new LauncherVersionView
        {
            Id = record.Id,
            Version = record.Version,
            AddedAt = record.AddedAt,
            Notes = record.Notes,
            Url = manifest?.Url,
            Sha256 = manifest?.Sha256,
            Size = manifest?.Size,
        };
    }
}

/// <summary>添加游戏版本成功：新版本、预检结果（含差异摘要与可删除的旧对象清单）、提醒。</summary>
public sealed record ContentAddView(ContentVersionView Version, ContentPreview Preview, string? Warning);

/// <summary>添加启动器版本成功。</summary>
public sealed record LauncherAddView(LauncherVersionView Version, LauncherPreview Preview);

/// <summary>预检失败时 400 的响应体：<c>{code,message,fieldErrors?}</c> 加上完整的预检结果。</summary>
public sealed record ReleaseRejection<TPreview>(string Code, string Message, TPreview Preview);

/// <summary>PVF 比较信息（后台服务端页的"PVF"一行）。</summary>
public sealed record PvfComparison
{
    /// <summary>服务端最后一次成功报告的 PVF sha256。</summary>
    public string? ServerPvf { get; init; }

    /// <summary>当前有效游戏版本号。</summary>
    public string? ClientVersion { get; init; }

    /// <summary>有效版本文件中 <c>Script.pvf</c> 的 sha256。</summary>
    public string? ClientPvf { get; init; }

    /// <summary>两者都有时是否一致（忽略大小写）；缺任意一个时为 null，不做比较。</summary>
    public bool? PvfMatch { get; init; }
}

/// <summary>
/// <c>GET server</c>：绑定、健康状况（已按快照新鲜度修正）、最后一次成功的状态内容、维护状态与 PVF 比较。
/// 绝不含 token 明文，只有掩码。
/// </summary>
public sealed record ServerView
{
    public required bool Bound { get; init; }

    public string? Name { get; init; }

    public string? Address { get; init; }

    public string? TokenMask { get; init; }

    public DateTimeOffset? BoundAt { get; init; }

    /// <summary><c>healthy</c>、<c>invalid</c> 或 <c>unreachable</c>。</summary>
    public string? Health { get; init; }

    public string? HealthDetail { get; init; }

    public DateTimeOffset? LastPolledAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    /// <summary>最后一次成功时状态接口的内容；不健康时它是旧值。</summary>
    public GameServerStatus? LastSuccess { get; init; }

    public required bool Maintenance { get; init; }

    public required PvfComparison Pvf { get; init; }

    public static ServerView Build(ServerState server, bool maintenance, VersionRecord? effectiveContent)
    {
        ArgumentNullException.ThrowIfNull(server);
        var serverPvf = server.Snapshot?.LastSuccess?.PvfSha256;
        var clientPvf = effectiveContent?.PvfSha256;
        var pvf = new PvfComparison
        {
            ServerPvf = serverPvf,
            ClientVersion = effectiveContent?.Version,
            ClientPvf = clientPvf,
            PvfMatch = serverPvf is null || clientPvf is null
                ? null
                : string.Equals(serverPvf, clientPvf, StringComparison.OrdinalIgnoreCase),
        };

        if (server.Binding is not { } binding)
        {
            return new ServerView { Bound = false, Maintenance = maintenance, Pvf = pvf };
        }

        var snapshot = server.Snapshot;
        return new ServerView
        {
            Bound = true,
            Name = binding.Name,
            Address = binding.Address.AbsoluteUri,
            TokenMask = ServerAddress.MaskToken(binding.Token),
            BoundAt = binding.BoundAt,
            Health = snapshot is null ? null : ServerRepository.FormatHealth(snapshot.Health),
            HealthDetail = snapshot?.HealthDetail,
            LastPolledAt = snapshot?.LastPolledAt,
            LastSuccessAt = snapshot?.LastSuccessAt,
            LastSuccess = snapshot?.LastSuccess,
            Maintenance = maintenance,
            Pvf = pvf,
        };
    }
}

/// <summary>
/// <c>GET downloads/credentials</c>：当前生效的授权 key，不含 SecretKey，SecretId 只露首尾。
/// <see cref="Source"/>：<c>admin</c>（后台保存）、<c>config</c>（配置文件或环境变量），未配置时为 null。
/// </summary>
public sealed record CosCredentialsView
{
    public required bool Configured { get; init; }

    public string? Source { get; init; }

    public string? Bucket { get; init; }

    public string? Region { get; init; }

    public string? SecretIdMask { get; init; }

    public DateTimeOffset? SavedAt { get; init; }

    /// <summary>保存前验证时用的游戏版本；还没有版本时为 null。</summary>
    public string? VerifiedVersion { get; init; }

    public static CosCredentialsView From(CosCredentialState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Credentials is not { } credentials
            ? new CosCredentialsView { Configured = false }
            : new CosCredentialsView
            {
                Configured = true,
                Source = state.Source == CosCredentialSource.Admin ? "admin" : "config",
                Bucket = credentials.Bucket,
                Region = credentials.Region,
                SecretIdMask = credentials.SecretIdMask,
                SavedAt = state.SavedAt,
                VerifiedVersion = state.VerifiedVersion,
            };
    }
}
