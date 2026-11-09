using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Dfo.Launcher.Contracts.GameServer;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Servers;

/// <summary>注册或登录转发后服务端的原样响应。</summary>
public sealed record ForwardedResponse(int StatusCode, string ContentType, byte[] Body);

/// <summary>
/// 网关调用游戏服务端的 HTTP 客户端（Document/GameServer-Interface.md）：状态接口与注册、登录转发。
/// 不跟随跳转、不走系统代理；每次调用都有超时；不记录请求体与响应体。
/// </summary>
public sealed class GameServerClient
{
    public const string HttpClientName = "game-server";

    /// <summary>状态响应与转发响应的上限：合法响应只有几百字节，超出说明对方不是约定的服务端。</summary>
    public const int MaxResponseBytes = 64 * 1024;

    private const string JsonContentType = "application/json";

    private readonly IHttpClientFactory httpClientFactory;
    private readonly TimeSpan timeout;

    public GameServerClient(IHttpClientFactory httpClientFactory, IOptions<GatewayOptions> options)
    {
        this.httpClientFactory = httpClientFactory;
        this.timeout = TimeSpan.FromSeconds(options.Value.ServerTimeoutSeconds);
    }

    /// <summary>请求 <c>GET {base}api/gate/v1/status</c> 并按约定分类，不抛连接类异常。</summary>
    public async Task<ServerProbeResult> GetStatusAsync(Uri baseAddress, string token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(this.timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseAddress, GameServerRoutes.Status));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await this.CreateClient()
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                .ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    return ServerProbeResult.TokenRejected();
                case HttpStatusCode.TooManyRequests:
                    return ServerProbeResult.TokenRejected(ServerProbeResult.TokenRateLimitedDetail);
                case HttpStatusCode.NotFound:
                    return ServerProbeResult.NotAServer(ServerProbeResult.GateDisabledDetail);
                case HttpStatusCode.ServiceUnavailable:
                    return ServerProbeResult.NotReady();
            }

            // 约定只有 200；其他 2xx（含 204）同样不是约定的服务端。
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return ServerProbeResult.NotAServer(DescribeStatus(response.StatusCode));
            }

            var body = await ReadLimitedAsync(response.Content, timeoutSource.Token).ConfigureAwait(false);
            if (body is null)
            {
                return ServerProbeResult.NotAServer($"响应超过 {MaxResponseBytes / 1024} KB。");
            }

            var json = Encoding.UTF8.GetString(body);
            var validation = GameServerStatusValidator.Parse(json);
            return validation.IsValid
                ? ServerProbeResult.Ok(validation.Status!, json)
                : ServerProbeResult.NotAServer(string.Join(" ", validation.Errors));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ServerProbeResult.Unreachable($"超时（{this.timeout.TotalSeconds:0} 秒）。");
        }
        catch (HttpRequestException exception) when (IsConnectedButNotHttp(exception.HttpRequestError))
        {
            return ServerProbeResult.NotAServer(DescribeFailure(exception.HttpRequestError));
        }
        catch (HttpRequestException exception)
        {
            return ServerProbeResult.Unreachable(DescribeFailure(exception.HttpRequestError));
        }
        catch (IOException)
        {
            return ServerProbeResult.Unreachable(DescribeFailure(HttpRequestError.Unknown));
        }
    }

    /// <summary>
    /// 能连上、但对方说的不是（约定的）HTTP：判为无效而不是失联。
    /// 连接被拒、DNS 失败（<see cref="HttpRequestError.ConnectionError"/>、<see cref="HttpRequestError.NameResolutionError"/>）、
    /// 对方中途断开（<see cref="HttpRequestError.ResponseEnded"/>）与无法归类的错误仍判为失联。
    /// TLS 握手失败也算"能连上但不是约定的服务"：多半是对 http 端口用了 https，或证书不对。
    /// </summary>
    /// <summary>探测失败原因的中文分类，后台"状态"一行原样显示；不透出 .NET 的英文异常文本。</summary>
    public static string DescribeFailure(HttpRequestError error) => error switch
    {
        HttpRequestError.ConnectionError => "无法连接",
        HttpRequestError.NameResolutionError => "域名解析失败",
        HttpRequestError.ResponseEnded => "对方未返回响应就断开",
        HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError => "对方回应的不是 HTTP",
        HttpRequestError.SecureConnectionError => "TLS 握手失败",
        HttpRequestError.VersionNegotiationError => "HTTP 版本协商失败",
        HttpRequestError.ConfigurationLimitExceeded => "响应超出限制",
        _ => "网络错误",
    };

    public static bool IsConnectedButNotHttp(HttpRequestError error) => error is
        HttpRequestError.InvalidResponse
        or HttpRequestError.HttpProtocolError
        or HttpRequestError.SecureConnectionError
        or HttpRequestError.VersionNegotiationError
        or HttpRequestError.ConfigurationLimitExceeded;

    /// <summary>
    /// 把注册或登录请求体 POST 到 <paramref name="path"/>（相对绑定地址的根），带 Bearer token 与 <c>X-Forwarded-For</c>。
    /// 连接失败、超时或响应过大时返回 null。
    /// </summary>
    public async Task<ForwardedResponse?> ForwardAsync(
        Uri baseAddress,
        string token,
        string path,
        byte[] body,
        string? clientIp,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentException.ThrowIfNullOrEmpty(path);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(this.timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (clientIp is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp);
        }

        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(JsonContentType);
        try
        {
            using var response = await this.CreateClient()
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                .ConfigureAwait(false);
            var responseBody = await ReadLimitedAsync(response.Content, timeoutSource.Token).ConfigureAwait(false);
            if (responseBody is null)
            {
                return null;
            }

            var contentType = response.Content.Headers.ContentType?.ToString() ?? JsonContentType;
            return new ForwardedResponse((int)response.StatusCode, contentType, responseBody);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return null;
        }
    }

    private HttpClient CreateClient() => this.httpClientFactory.CreateClient(HttpClientName);

    private static string DescribeStatus(HttpStatusCode status) =>
        string.Create(CultureInfo.InvariantCulture, $"http {(int)status}");

    /// <summary>读取响应体；超过 <see cref="MaxResponseBytes"/> 时返回 null。</summary>
    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > MaxResponseBytes)
        {
            return null;
        }

        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }
}
