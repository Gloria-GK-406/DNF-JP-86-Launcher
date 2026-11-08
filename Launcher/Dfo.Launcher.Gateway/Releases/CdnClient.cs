using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Releases;

/// <summary>一次可下载性检查的结论。</summary>
public sealed record CdnCheckResult(bool Ok, int? StatusCode, string Method, string? Detail);

/// <summary>下载安装包并计算 sha256 的结论。<see cref="Sha256"/> 与 <see cref="Size"/> 只在下载完整时有值。</summary>
public sealed record CdnDownloadResult(bool Downloaded, string? Sha256, long? Size, string? Detail);

/// <summary>
/// 网关访问 CDN：抽查对象可下载、下载启动器安装包核对 sha256。只在签名校验通过之后调用，
/// 所以访问的地址都来自用配置密钥签过的文件。跟随最多 5 次跳转；不带 cookie。
/// </summary>
public sealed class CdnClient
{
    public const string HttpClientName = "cdn";

    private readonly IHttpClientFactory httpClientFactory;
    private readonly TimeSpan checkTimeout;
    private readonly TimeSpan downloadTimeout;

    public CdnClient(IHttpClientFactory httpClientFactory, IOptions<GatewayOptions> options)
    {
        this.httpClientFactory = httpClientFactory;
        this.checkTimeout = TimeSpan.FromSeconds(options.Value.CdnTimeoutSeconds);
        this.downloadTimeout = TimeSpan.FromSeconds(options.Value.LauncherDownloadTimeoutSeconds);
    }

    /// <summary>
    /// 先发 <c>HEAD</c>；对方回 405 或 501（不支持 HEAD）时改用 <c>GET</c> 加 <c>Range: bytes=0-0</c>，
    /// 只读响应头不读正文。最终状态码为 2xx 才算可下载。
    /// </summary>
    public async Task<CdnCheckResult> CheckAsync(Uri uri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(this.checkTimeout);
        var method = HttpMethod.Head.Method;
        try
        {
            using (var head = new HttpRequestMessage(HttpMethod.Head, uri))
            using (var response = await this.Client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token).ConfigureAwait(false))
            {
                if (response.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
                {
                    return Conclude(response.StatusCode, method);
                }
            }

            method = HttpMethod.Get.Method;
            using var get = new HttpRequestMessage(HttpMethod.Get, uri);
            get.Headers.Range = new RangeHeaderValue(0, 0);
            using var ranged = await this.Client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token).ConfigureAwait(false);
            return Conclude(ranged.StatusCode, method);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CdnCheckResult(false, null, method, $"超时（{this.checkTimeout.TotalSeconds:0} 秒）。");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return new CdnCheckResult(false, null, method, exception.Message);
        }
    }

    /// <summary>
    /// 下载 <paramref name="uri"/> 并计算 sha256。要求 200；读到的字节数超过 <paramref name="expectedSize"/> 时立即停止，
    /// 不会因为配置写错而无限下载。
    /// </summary>
    public async Task<CdnDownloadResult> DownloadAsync(Uri uri, long expectedSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(this.downloadTimeout);
        try
        {
            using var response = await this.Client
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new CdnDownloadResult(false, null, null, Describe(response.StatusCode));
            }

            var stream = await response.Content.ReadAsStreamAsync(timeoutSource.Token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, timeoutSource.Token).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > expectedSize)
                    {
                        return new CdnDownloadResult(true, null, total, string.Create(
                            CultureInfo.InvariantCulture,
                            $"安装包超过配置的大小 {expectedSize} 字节。"));
                    }

                    hash.AppendData(buffer, 0, read);
                }

                return new CdnDownloadResult(true, Convert.ToHexStringLower(hash.GetHashAndReset()), total, null);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CdnDownloadResult(false, null, null, $"下载超时（{this.downloadTimeout.TotalSeconds:0} 秒）。");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return new CdnDownloadResult(false, null, null, exception.Message);
        }
    }

    private HttpClient Client => this.httpClientFactory.CreateClient(HttpClientName);

    private static CdnCheckResult Conclude(HttpStatusCode status, string method) =>
        (int)status is >= 200 and <= 299
            ? new CdnCheckResult(true, (int)status, method, null)
            : new CdnCheckResult(false, (int)status, method, Describe(status));

    private static string Describe(HttpStatusCode status) =>
        string.Create(CultureInfo.InvariantCulture, $"http {(int)status}");
}
