using System.Net.Http.Json;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;

namespace Dfo.Launcher.Updates.Gateway;

/// <summary>
/// 网关调用的结果。成功时 <see cref="Value"/> 非空、<see cref="ErrorCode"/> 为空；失败时反之。
/// <see cref="HttpStatus"/> 是收到的 HTTP 状态码，没有收到响应（网络错误、超时）时为 null。
/// </summary>
public sealed record GatewayResult<T>(
    T? Value,
    string? ErrorCode = null,
    string? Message = null,
    IReadOnlyDictionary<string, string>? FieldErrors = null,
    int? HttpStatus = null)
    where T : class
{
    public bool Succeeded => this.Value is not null && this.ErrorCode is null;
}

/// <summary>客户端自己产生的错误码；其余错误码原样来自网关的 <see cref="ApiError"/>（如 <see cref="ApiErrorCodes.NoVersion"/>）。</summary>
public static class GatewayClientErrors
{
    public const string NetworkError = "network_error";
    public const string RequestTimeout = "request_timeout";
    public const string InvalidResponse = "invalid_response";
    public const string RedirectNotAllowed = "redirect_not_allowed";
    public const string RequestFailed = "request_failed";

    public const string NetworkErrorMessage = "无法连接服务器，请检查网络后重试。";
    public const string RequestTimeoutMessage = "连接服务器超时，请重试。";
    public const string InvalidResponseMessage = "服务器返回了无法识别的响应。";
    public const string RedirectNotAllowedMessage = "服务器返回了不允许的跳转，请检查服务配置后重试。";
    public const string RequestFailedMessage = "服务器拒绝了请求，请重试。";
}

/// <summary>网关公开 API（<see cref="GatewayRoutes"/>，设计稿第 4.2 节）的客户端。</summary>
public interface IGatewayClient : IDisposable
{
    /// <summary>状态；内容自相矛盾（如 <c>ready</c> 却没有 <c>server</c>）时为 <c>invalid_response</c>。</summary>
    Task<GatewayResult<GatewayStatus>> GetStatusAsync(CancellationToken cancellationToken);

    Task<GatewayResult<IReadOnlyList<NoticeItem>>> GetNoticesAsync(CancellationToken cancellationToken);

    Task<GatewayResult<IReadOnlyList<EventItem>>> GetEventsAsync(CancellationToken cancellationToken);

    Task<GatewayResult<ChangelogPage>> GetChangelogAsync(int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>有效游戏版本文件的原文（签名文档，由调用者验签）；没有有效版本时错误码为 <c>no_version</c>。</summary>
    Task<GatewayResult<string>> GetContentManifestJsonAsync(CancellationToken cancellationToken);

    /// <summary>有效启动器配置的原文（签名文档，由调用者验签）；没有有效版本时错误码为 <c>no_version</c>。</summary>
    Task<GatewayResult<string>> GetLauncherManifestJsonAsync(CancellationToken cancellationToken);

    Task<GatewayResult<RegisterResponse>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken);

    Task<GatewayResult<PasswordChanged>> ChangePasswordAsync(PasswordChangeRequest request, CancellationToken cancellationToken);

    Task<GatewayResult<LoginResponse>> LoginAsync(string loginId, string password, CancellationToken cancellationToken);

    /// <summary>为有效版本的对象申请下载链接（<see cref="GatewayRoutes.Downloads"/>）。</summary>
    Task<GatewayResult<DownloadLinksResponse>> RequestDownloadLinksAsync(DownloadLinksRequest request, CancellationToken cancellationToken);

    /// <summary>为有效启动器配置里的安装包申请下载链接（<see cref="GatewayRoutes.LauncherDownload"/>）。</summary>
    Task<GatewayResult<LauncherDownloadResponse>> RequestLauncherDownloadAsync(LauncherDownloadRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 行为与 v1 的 <c>LauncherApiClient</c> 一致：不跟随重定向（3xx 直接报 <c>redirect_not_allowed</c>）；
/// 整个操作（含读响应体）受操作超时约束，超时报 <c>request_timeout</c>；调用者取消时抛出
/// <see cref="OperationCanceledException"/>；连接失败报 <c>network_error</c>；
/// 非 2xx 响应解析 <see cref="ApiError"/>，解析不了时报 <c>request_failed</c>，不回显响应体。
/// 与 v1 不同的是成功响应体无法解析时报 <c>invalid_response</c>（v1 报 <c>network_error</c>）。
/// </summary>
public sealed class GatewayClient : IGatewayClient
{
    /// <summary>默认操作超时。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient httpClient;
    private readonly TimeSpan operationTimeout;

    /// <param name="httpClient">
    /// <see cref="HttpClient.BaseAddress"/> 为网关根地址（以 <c>/</c> 结尾）。调用者负责关闭重定向；
    /// 用 <see cref="Create"/> 构造时已关闭。
    /// </param>
    /// <param name="operationTimeout">为 null 时取 <see cref="HttpClient.Timeout"/>。</param>
    public GatewayClient(HttpClient httpClient, TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        this.httpClient = httpClient;
        this.operationTimeout = operationTimeout ?? httpClient.Timeout;
        if (this.operationTimeout != Timeout.InfiniteTimeSpan && this.operationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(operationTimeout), "操作超时必须为正数或无限。");
        }
    }

    /// <summary>用不跟随重定向的处理器创建客户端。</summary>
    public static GatewayClient Create(Uri baseUrl, TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = baseUrl,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        return new GatewayClient(httpClient, operationTimeout ?? DefaultTimeout);
    }

    public async Task<GatewayResult<GatewayStatus>> GetStatusAsync(CancellationToken cancellationToken)
    {
        var result = await this.GetJsonAsync<GatewayStatus>(GatewayRoutes.Status, cancellationToken).ConfigureAwait(false);
        return result.Succeeded && !IsConsistent(result.Value!)
            ? InvalidResponse<GatewayStatus>(result.HttpStatus)
            : result;
    }

    public async Task<GatewayResult<IReadOnlyList<NoticeItem>>> GetNoticesAsync(CancellationToken cancellationToken)
    {
        var result = await this.GetJsonAsync<List<NoticeItem>>(GatewayRoutes.Notices, cancellationToken).ConfigureAwait(false);
        return ListResult<NoticeItem>(result);
    }

    public async Task<GatewayResult<IReadOnlyList<EventItem>>> GetEventsAsync(CancellationToken cancellationToken)
    {
        var result = await this.GetJsonAsync<List<EventItem>>(GatewayRoutes.Events, cancellationToken).ConfigureAwait(false);
        return ListResult<EventItem>(result);
    }

    public async Task<GatewayResult<ChangelogPage>> GetChangelogAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var result = await this.GetJsonAsync<ChangelogPage>(GatewayRoutes.ChangelogPage(page, pageSize), cancellationToken)
            .ConfigureAwait(false);
        return result.Succeeded && result.Value!.Items.Any(item => item is null)
            ? InvalidResponse<ChangelogPage>(result.HttpStatus)
            : result;
    }

    public Task<GatewayResult<string>> GetContentManifestJsonAsync(CancellationToken cancellationToken) =>
        this.SendAsync(() => new HttpRequestMessage(HttpMethod.Get, GatewayRoutes.Content), ReadTextAsync, cancellationToken);

    public Task<GatewayResult<string>> GetLauncherManifestJsonAsync(CancellationToken cancellationToken) =>
        this.SendAsync(() => new HttpRequestMessage(HttpMethod.Get, GatewayRoutes.Launcher), ReadTextAsync, cancellationToken);

    public Task<GatewayResult<RegisterResponse>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken) =>
        this.SendAsync(
            () => CreateCredentialsRequest(GatewayRoutes.Register, loginId, password),
            ReadJsonAsync<RegisterResponse>,
            cancellationToken);

    public Task<GatewayResult<PasswordChanged>> ChangePasswordAsync(PasswordChangeRequest request, CancellationToken cancellationToken) =>
        this.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.Password)
            {
                Content = JsonContent.Create(request, options: ContractJson.Options),
            },
            static (_, _) => Task.FromResult<PasswordChanged?>(new PasswordChanged()),
            cancellationToken,
            expectedStatus: 204);

    public Task<GatewayResult<LoginResponse>> LoginAsync(string loginId, string password, CancellationToken cancellationToken) =>
        this.SendAsync(
            () => CreateCredentialsRequest(GatewayRoutes.Login, loginId, password),
            ReadJsonAsync<LoginResponse>,
            cancellationToken);

    public Task<GatewayResult<DownloadLinksResponse>> RequestDownloadLinksAsync(DownloadLinksRequest request, CancellationToken cancellationToken) =>
        this.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.Downloads)
            {
                Content = JsonContent.Create(request, options: ContractJson.Options),
            },
            ReadJsonAsync<DownloadLinksResponse>,
            cancellationToken);

    public Task<GatewayResult<LauncherDownloadResponse>> RequestLauncherDownloadAsync(LauncherDownloadRequest request, CancellationToken cancellationToken) =>
        this.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.LauncherDownload)
            {
                Content = JsonContent.Create(request, options: ContractJson.Options),
            },
            ReadJsonAsync<LauncherDownloadResponse>,
            cancellationToken);

    public void Dispose() => this.httpClient.Dispose();

    /// <summary>
    /// <c>ready</c> 必须带 <c>server</c>（且 channel 有主机、端口在 1–65535、launch 非空）；
    /// <c>unavailable</c> 必须带已知的 <c>reason</c>；<c>maintenance</c> 无附加要求；其他状态一律不认。
    /// </summary>
    internal static bool IsConsistent(GatewayStatus status) => status.Status switch
    {
        GatewayStates.Ready => status.Server is { Launch.Length: > 0, Channel: { Host.Length: > 0, Port: > 0 and <= 65535 } },
        GatewayStates.Maintenance => true,
        GatewayStates.Unavailable => status.Reason is UnavailableReasons.Server or UnavailableReasons.Pvf,
        _ => false,
    };

    private static GatewayResult<IReadOnlyList<T>> ListResult<T>(GatewayResult<List<T>> result)
        where T : class =>
        result.Succeeded
            ? result.Value!.Any(item => item is null)
                ? InvalidResponse<IReadOnlyList<T>>(result.HttpStatus)
                : new GatewayResult<IReadOnlyList<T>>(result.Value, HttpStatus: result.HttpStatus)
            : new GatewayResult<IReadOnlyList<T>>(null, result.ErrorCode, result.Message, result.FieldErrors, result.HttpStatus);

    private static HttpRequestMessage CreateCredentialsRequest(string path, string loginId, string password) =>
        new(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new CredentialsRequest(loginId, password), options: ContractJson.Options),
        };

    private static async Task<string?> ReadTextAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            var text = await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (InvalidOperationException)
        {
            // 响应头声明了不认识的字符集。
            return null;
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContent content, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await content.ReadFromJsonAsync<T>(ContractJson.Options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<ApiError> ReadErrorAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            var error = await content.ReadFromJsonAsync<ApiError>(ContractJson.Options, cancellationToken).ConfigureAwait(false);
            return error is { Code.Length: > 0, Message.Length: > 0 } ? error : SafeHttpError;
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return SafeHttpError;
        }
    }

    private static ApiError SafeHttpError { get; } =
        new(GatewayClientErrors.RequestFailed, GatewayClientErrors.RequestFailedMessage);

    private static GatewayResult<T> Failure<T>(string code, string message, int? httpStatus = null)
        where T : class =>
        new(null, code, message, null, httpStatus);

    private static GatewayResult<T> InvalidResponse<T>(int? httpStatus)
        where T : class =>
        Failure<T>(GatewayClientErrors.InvalidResponse, GatewayClientErrors.InvalidResponseMessage, httpStatus);

    private Task<GatewayResult<T>> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
        where T : class =>
        this.SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), ReadJsonAsync<T>, cancellationToken);

    private async Task<GatewayResult<T>> SendAsync<T>(
        Func<HttpRequestMessage> createRequest,
        Func<HttpContent, CancellationToken, Task<T?>> readValue,
        CancellationToken cancellationToken,
        int? expectedStatus = null)
        where T : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (this.operationTimeout != Timeout.InfiniteTimeSpan)
        {
            deadline.CancelAfter(this.operationTimeout);
        }

        var operationToken = deadline.Token;
        try
        {
            using var request = createRequest();
            using var response = await this.httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                operationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 300 and <= 399)
            {
                return Failure<T>(
                    GatewayClientErrors.RedirectNotAllowed,
                    GatewayClientErrors.RedirectNotAllowedMessage,
                    status);
            }

            if (response.IsSuccessStatusCode)
            {
                if (expectedStatus.HasValue && status != expectedStatus)
                {
                    return InvalidResponse<T>(status);
                }

                var value = await readValue(response.Content, operationToken).ConfigureAwait(false);
                return value is null
                    ? InvalidResponse<T>(status)
                    : new GatewayResult<T>(value, HttpStatus: status);
            }

            var error = await ReadErrorAsync(response.Content, operationToken).ConfigureAwait(false);
            return new GatewayResult<T>(null, error.Code, error.Message, error.FieldErrors, status);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure<T>(GatewayClientErrors.RequestTimeout, GatewayClientErrors.RequestTimeoutMessage);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return Failure<T>(GatewayClientErrors.NetworkError, GatewayClientErrors.NetworkErrorMessage);
        }
    }
}
