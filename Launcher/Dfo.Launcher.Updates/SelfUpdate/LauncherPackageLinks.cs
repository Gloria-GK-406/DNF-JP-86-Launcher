using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Updates.SelfUpdate;

/// <summary>
/// 安装包下载器每次请求前向它要地址。不该重试的情况（额度用完、版本已变）抛 <see cref="DownloadLinkException"/>；
/// 网络等暂时性问题抛 <see cref="IOException"/>，下载器按普通失败重试。
/// </summary>
internal interface ILauncherPackageLinks
{
    Task<Uri> GetAsync(CancellationToken cancellationToken);

    /// <summary>链接被拒（403）：丢掉缓存，下次重新申请。</summary>
    void Invalidate();
}

/// <summary>
/// 网关签发的安装包链接（<see cref="GatewayRoutes.LauncherDownload"/>）。私有存储桶直接 GET 签名配置里的 <c>url</c> 会得到 403，
/// 所以先向网关申请短时效的签名链接；签名配置里的 <c>url</c>、sha256 与大小都不变，下完照旧校验。
/// <list type="bullet">
/// <item>链接离过期不到 <see cref="GatewayObjectLinks.RefreshMargin"/> 就重新申请；已开始的下载不受过期影响。</item>
/// <item>网关没有启用签发（<c>download_signing_disabled</c>：没有授权 key，或安装包不在授权 key 的存储桶上），
/// 或旧网关没有这个接口（404 <c>not_found</c>）时，本次下载改用签名配置里的 <c>url</c> 直链。</item>
/// <item>额度用完 → <see cref="DownloadErrors.QuotaExceeded"/>；版本已变 → <see cref="LauncherSelfUpdateErrors.VersionChanged"/>。</item>
/// <item>签名链接只接受 https，或回环地址上的 http（本地测试环境，与 <see cref="ContentManifestRules.IsAllowedPackageUrl"/> 一致）。</item>
/// </list>
/// </summary>
internal sealed class GatewayLauncherPackageLinks(IGatewayClient gateway, LauncherManifest manifest, TimeProvider timeProvider)
    : ILauncherPackageLinks
{
    /// <summary>旧网关没有签发接口时返回的错误码（网关的 404 兜底）。</summary>
    private const string RouteNotFoundCode = "not_found";

    private readonly Uri direct = new(manifest.Url);
    private (Uri Url, DateTimeOffset ExpiresAt)? link;
    private bool useDirect;

    /// <summary>本次下载已改用直链。</summary>
    public bool IsDirect => this.useDirect;

    public async Task<Uri> GetAsync(CancellationToken cancellationToken)
    {
        if (this.useDirect)
        {
            return this.direct;
        }

        if (this.link is { } cached && cached.ExpiresAt - timeProvider.GetUtcNow() > GatewayObjectLinks.RefreshMargin)
        {
            return cached.Url;
        }

        var result = await gateway
            .RequestLauncherDownloadAsync(new LauncherDownloadRequest(manifest.Version), cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            switch (result.ErrorCode)
            {
                case ApiErrorCodes.DownloadSigningDisabled:
                case RouteNotFoundCode when result.HttpStatus == 404:
                    this.useDirect = true;
                    return this.direct;
                case ApiErrorCodes.DownloadQuotaExceeded:
                    throw new DownloadLinkException(DownloadErrors.QuotaExceeded, result.Message ?? DownloadErrors.QuotaExceededMessage);
                case ApiErrorCodes.VersionMismatch:
                    throw new DownloadLinkException(LauncherSelfUpdateErrors.VersionChanged, LauncherSelfUpdateErrors.VersionChangedMessage);
                default:
                    throw new IOException("申请安装包下载链接失败：" + (result.Message ?? result.ErrorCode));
            }
        }

        var response = result.Value!;
        if (!string.Equals(response.Version, manifest.Version, StringComparison.Ordinal)
            || !Uri.TryCreate(response.Url, UriKind.Absolute, out var url)
            || !IsAllowedLink(url))
        {
            throw new IOException("网关返回的安装包下载链接无效。");
        }

        this.link = (url, response.ExpiresAt);
        return url;
    }

    public void Invalidate() => this.link = null;

    /// <summary>https，或回环地址上的 http；不带用户信息与片段（签名在查询串里）。</summary>
    internal static bool IsAllowedLink(Uri url) =>
        url.IsAbsoluteUri
        && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && ContentManifestRules.IsLoopback(url)))
        && url.UserInfo.Length == 0
        && url.Fragment.Length == 0;
}
