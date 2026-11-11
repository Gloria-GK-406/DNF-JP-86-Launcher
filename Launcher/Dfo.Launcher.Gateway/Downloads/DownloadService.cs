using System.Globalization;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Downloads;

/// <summary>签发被拒绝：HTTP 状态码、错误码（<see cref="ApiErrorCodes"/>）与给玩家看的消息。</summary>
public sealed class DownloadRejectedException(int statusCode, string code, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public string Code { get; } = code;
}

/// <summary>
/// 下载链接签发（LauncherV2-COS-Distribution 第 3 节）。
/// <list type="bullet">
/// <item>只为当前有效版本的版本文件里列出的对象签名，地址由版本文件的 <c>objectBase</c> 加对象键得出；
/// <c>objectBase</c> 不在配置的存储桶上时拒绝（不为任意地址签名）。</item>
/// <item>签发前按 IP 当天、全局当月的已签发字节数检查额度（北京时间切分），通过后在同一个写事务里记账，
/// 并发请求不会一起越过额度。</item>
/// <item>同一请求里重复的对象只算一次。维护中照常签发：开服前可以先下载更新。</item>
/// </list>
/// </summary>
public sealed class DownloadService(
    CosUrlSigner signer,
    ContentVersionService versions,
    DownloadGrantRepository grants,
    GatewayDatabase database,
    IOptions<GatewayOptions> options,
    TimeProvider timeProvider)
{
    /// <summary>北京时间：额度的"天"与"月"按它切分。</summary>
    public static readonly TimeSpan QuotaOffset = TimeSpan.FromHours(8);

    private readonly DownloadQuotaOptions quota = options.Value.Downloads;
    private volatile ManifestIndex? index;

    public DownloadLinksResponse Issue(string ip, DownloadLinksRequest? request)
    {
        ArgumentException.ThrowIfNullOrEmpty(ip);
        // 整个请求用同一把授权 key：后台中途更换时，这次签发仍然前后一致。
        var credentials = signer.Credentials;
        var generation = signer.Generation;
        if (credentials is null)
        {
            throw new DownloadRejectedException(StatusCodes.Status404NotFound, ApiErrorCodes.DownloadSigningDisabled, "网关没有启用下载签发，请直接下载。");
        }

        if (request?.Version is not { Length: > 0 } version || request.Objects is not { Count: > 0 } objects)
        {
            throw new DownloadRejectedException(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, "缺少版本号或对象列表。");
        }

        if (objects.Count > DownloadLimits.MaxObjectsPerRequest)
        {
            throw new DownloadRejectedException(
                StatusCodes.Status400BadRequest,
                ApiErrorCodes.InvalidRequest,
                string.Create(CultureInfo.InvariantCulture, $"一次最多申请 {DownloadLimits.MaxObjectsPerRequest} 个对象。"));
        }

        var current = this.GetIndex(credentials, generation);
        if (current is null || !string.Equals(current.Version, version, StringComparison.Ordinal))
        {
            throw new DownloadRejectedException(StatusCodes.Status409Conflict, ApiErrorCodes.VersionMismatch, "版本已更新，请重新检查更新。");
        }

        var wanted = new Dictionary<string, ManifestObject>(StringComparer.Ordinal);
        foreach (var sha in objects)
        {
            var key = sha?.ToLowerInvariant();
            if (key is null || !current.Objects.TryGetValue(key, out var entry))
            {
                throw new DownloadRejectedException(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, "请求的对象不在当前版本中。");
            }

            wanted.TryAdd(key, entry);
        }

        var bytes = wanted.Values.Sum(entry => entry.Bytes);
        var now = timeProvider.GetUtcNow();
        database.Write(transaction =>
        {
            if (this.quota.MonthlyBytes > 0 && grants.SumSince(transaction, MonthStart(now), ip: null) + bytes > this.quota.MonthlyBytes)
            {
                throw new DownloadRejectedException(
                    StatusCodes.Status429TooManyRequests, ApiErrorCodes.DownloadQuotaExceeded, "本月的更新流量已用完，请从网盘下载完整客户端或联系管理员。");
            }

            if (this.quota.PerIpDailyBytes > 0 && grants.SumSince(transaction, DayStart(now), ip) + bytes > this.quota.PerIpDailyBytes)
            {
                throw new DownloadRejectedException(
                    StatusCodes.Status429TooManyRequests, ApiErrorCodes.DownloadQuotaExceeded, "今天的下载额度已用完，请明天再试或从网盘下载完整客户端。");
            }

            grants.Insert(transaction, now, ip, version, wanted.Count, bytes);
        });

        var links = new List<DownloadLink>(wanted.Count);
        var expiresAt = now + signer.LinkLifetime;
        foreach (var (sha, entry) in wanted)
        {
            var (url, expires) = signer.Sign(entry.Uri, credentials, trafficLimit: true);
            expiresAt = expires < expiresAt ? expires : expiresAt;
            links.Add(new DownloadLink(sha, url.AbsoluteUri));
        }

        return new DownloadLinksResponse(expiresAt, links);
    }

    /// <summary>当天（北京时间）0 点对应的 UTC 时刻。</summary>
    public static DateTimeOffset DayStart(DateTimeOffset now)
    {
        var local = now.ToOffset(QuotaOffset);
        return new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, QuotaOffset);
    }

    /// <summary>当月（北京时间）1 日 0 点对应的 UTC 时刻。</summary>
    public static DateTimeOffset MonthStart(DateTimeOffset now)
    {
        var local = now.ToOffset(QuotaOffset);
        return new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, QuotaOffset);
    }

    /// <summary>有效版本的对象索引；版本或授权 key 变了才重新解析版本文件。没有有效版本时为 null。</summary>
    private ManifestIndex? GetIndex(CosCredentials credentials, long generation)
    {
        var record = versions.GetEffective();
        if (record is null)
        {
            return null;
        }

        var cached = this.index;
        if (cached is not null && cached.RecordId == record.Id && cached.Generation == generation)
        {
            return cached;
        }

        var manifest = VersionRules.Parse<ContentManifest>(record.ManifestJson, "版本文件");
        var objects = new Dictionary<string, ManifestObject>(StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            var uri = manifest.GetObjectUri(file);
            if (!CosUrlSigner.CanSign(uri, credentials))
            {
                throw new DownloadRejectedException(
                    StatusCodes.Status409Conflict, ApiErrorCodes.DownloadSigningDisabled, "当前版本的对象不在授权 key 的存储桶上，请直接下载。");
            }

            objects.TryAdd(file.Sha256.ToLowerInvariant(), new ManifestObject(uri, file.Zsize ?? file.Size));
        }

        cached = new ManifestIndex(record.Id, generation, manifest.Version, objects);
        this.index = cached;
        return cached;
    }

    private sealed record ManifestObject(Uri Uri, long Bytes);

    private sealed record ManifestIndex(long RecordId, long Generation, string Version, IReadOnlyDictionary<string, ManifestObject> Objects);
}
