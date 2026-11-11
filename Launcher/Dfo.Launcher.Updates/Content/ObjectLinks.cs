using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Updates.Content;

/// <summary>取不到下载链接且不该重试：错误码见 <see cref="DownloadErrors"/>，消息给玩家看。</summary>
public sealed class DownloadLinkException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// 下载器每次请求对象前向它要地址。直链就是版本文件里的 <c>objectBase</c> + 对象键；
/// 私有存储桶时由网关签发短时效链接（<see cref="GatewayObjectLinks"/>）。
/// </summary>
public interface IObjectLinkSource
{
    /// <summary>
    /// 对象的下载地址。不该重试的情况（额度用完、版本已变）抛 <see cref="DownloadLinkException"/>；
    /// 网络等暂时性问题抛 <see cref="IOException"/>，下载器按普通失败重试。
    /// </summary>
    Task<Uri> GetAsync(PlannedDownload download, CancellationToken cancellationToken);

    /// <summary>链接被拒（403）：丢掉缓存，下次重新申请。</summary>
    void Invalidate(PlannedDownload download);
}

/// <summary>直链：版本文件里的地址原样使用。</summary>
public sealed class DirectObjectLinks : IObjectLinkSource
{
    public static DirectObjectLinks Instance { get; } = new();

    public Task<Uri> GetAsync(PlannedDownload download, CancellationToken cancellationToken) => Task.FromResult(download.ObjectUri);

    public void Invalidate(PlannedDownload download)
    {
    }
}

/// <summary>
/// 网关签发的链接（<see cref="GatewayRoutes.Downloads"/>）。
/// <list type="bullet">
/// <item>按需申请：要某个对象的链接时，连同计划里排在它后面、还没申请过的对象一起申请（最多 <see cref="BatchSize"/> 个），
/// 减少请求次数；申请过的对象只有过期或被拒后才再申请，网关按签发次数记额度。</item>
/// <item>链接离过期不到 <see cref="RefreshMargin"/> 就重新申请；已开始的下载不受过期影响。</item>
/// <item>网关没有启用签发（<c>download_signing_disabled</c>，或旧网关没有这个接口）时，本次会话改用直链。</item>
/// <item>额度用完 → <see cref="DownloadErrors.QuotaExceeded"/>；版本已变 → <see cref="DownloadErrors.ObjectMissing"/>（重新检查更新）。</item>
/// </list>
/// </summary>
public sealed class GatewayObjectLinks : IObjectLinkSource
{
    public const int BatchSize = 16;

    public static readonly TimeSpan RefreshMargin = TimeSpan.FromSeconds(30);

    /// <summary>旧网关没有签发接口时返回的错误码（网关的 404 兜底）。</summary>
    private const string RouteNotFoundCode = "not_found";

    private readonly IGatewayClient gateway;
    private readonly string version;
    private readonly TimeProvider timeProvider;
    private readonly List<string> order;
    private readonly Dictionary<string, (Uri Url, DateTimeOffset ExpiresAt)> links = new(StringComparer.Ordinal);
    private readonly HashSet<string> requested = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool direct;

    public GatewayObjectLinks(IGatewayClient gateway, string version, IReadOnlyList<PlannedDownload> downloads, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentException.ThrowIfNullOrEmpty(version);
        ArgumentNullException.ThrowIfNull(downloads);
        this.gateway = gateway;
        this.version = version;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.order = [.. downloads.Select(download => Key(download)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>本次会话已改用直链（网关没有启用签发）。</summary>
    public bool IsDirect => this.direct;

    public async Task<Uri> GetAsync(PlannedDownload download, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(download);
        if (this.direct)
        {
            return download.ObjectUri;
        }

        var key = Key(download);
        await this.gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (this.direct)
            {
                return download.ObjectUri;
            }

            if (this.TryGetFresh(key) is { } fresh)
            {
                return fresh;
            }

            var batch = this.PickBatch(key);
            var result = await this.gateway
                .RequestDownloadLinksAsync(new DownloadLinksRequest(this.version, batch), cancellationToken)
                .ConfigureAwait(false);
            if (!result.Succeeded)
            {
                switch (result.ErrorCode)
                {
                    case ApiErrorCodes.DownloadSigningDisabled:
                    case RouteNotFoundCode when result.HttpStatus == 404:
                        this.direct = true;
                        return download.ObjectUri;
                    case ApiErrorCodes.DownloadQuotaExceeded:
                        throw new DownloadLinkException(DownloadErrors.QuotaExceeded, result.Message ?? DownloadErrors.QuotaExceededMessage);
                    case ApiErrorCodes.VersionMismatch:
                        throw new DownloadLinkException(DownloadErrors.ObjectMissing, DownloadErrors.ObjectMissingMessage);
                    default:
                        throw new IOException("申请下载链接失败：" + (result.Message ?? result.ErrorCode));
                }
            }

            foreach (var sha in batch)
            {
                this.requested.Add(sha);
            }

            foreach (var link in result.Value!.Links)
            {
                if (Uri.TryCreate(link.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
                {
                    this.links[link.Sha256.ToLowerInvariant()] = (url, result.Value.ExpiresAt);
                }
            }

            return this.TryGetFresh(key) ?? throw new IOException("网关没有返回这个文件的下载链接。");
        }
        finally
        {
            this.gate.Release();
        }
    }

    public void Invalidate(PlannedDownload download)
    {
        ArgumentNullException.ThrowIfNull(download);
        this.gate.Wait();
        try
        {
            this.links.Remove(Key(download));
        }
        finally
        {
            this.gate.Release();
        }
    }

    private Uri? TryGetFresh(string key) =>
        this.links.TryGetValue(key, out var link) && link.ExpiresAt - this.timeProvider.GetUtcNow() > RefreshMargin ? link.Url : null;

    /// <summary>要申请的对象：它自己，加上计划里排在它后面、从没申请过的对象，最多 <see cref="BatchSize"/> 个。</summary>
    private List<string> PickBatch(string key)
    {
        var batch = new List<string> { key };
        var start = this.order.IndexOf(key);
        for (var i = start + 1; i < this.order.Count && batch.Count < BatchSize; i++)
        {
            if (!this.requested.Contains(this.order[i]) && !this.links.ContainsKey(this.order[i]))
            {
                batch.Add(this.order[i]);
            }
        }

        return batch;
    }

    private static string Key(PlannedDownload download) => download.File.Sha256.ToLowerInvariant();
}
