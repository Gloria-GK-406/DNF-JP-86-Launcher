using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;

namespace Dfo.Launcher.Standalone.Gate;

/// <summary>
/// 直连服务端 gate API（Document/GameServer-Interface.md）。由 <see cref="GateClientFactory.Create"/> 构造：
/// 不走代理、不跟随 3xx；整个操作（含读响应体）受超时约束；响应体最多读 <see cref="MaxResponseBytes"/>。
/// 连接失败与超时返回 <see cref="GateOutcome.Unreachable"/>，调用者取消时抛出 <see cref="OperationCanceledException"/>。
/// 没有日志；token 只出现在请求头里。
/// </summary>
public sealed class GateClient : IGateClient
{
    /// <summary>合法响应只有几百字节；超出说明对方不是约定的服务端。</summary>
    public const int MaxResponseBytes = 64 * 1024;

    private const int RegisterSucceeded = 201;
    private const int LoginSucceeded = 200;

    private readonly HttpClient httpClient;
    private readonly Uri baseUrl;
    private readonly string token;
    private readonly TimeSpan timeout;

    /// <param name="httpClient">处理器须由 <see cref="GateClientFactory.CreateHandler"/> 创建；本对象负责释放。</param>
    internal GateClient(HttpClient httpClient, Uri baseUrl, string token, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (!baseUrl.IsAbsoluteUri)
        {
            throw new ArgumentException("服务端地址必须是绝对地址。", nameof(baseUrl));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        this.httpClient = httpClient;
        this.baseUrl = baseUrl;
        this.token = token;
        this.timeout = timeout;
    }

    /// <summary>整个操作的超时，只供测试核对。</summary>
    internal TimeSpan Timeout => this.timeout;

    public Task<GateResult<GameServerStatus>> GetStatusAsync(CancellationToken cancellationToken) =>
        this.SendAsync(
            HttpMethod.Get,
            new Uri(this.baseUrl, GameServerRoutes.Status),
            body: null,
            ClassifyStatusAsync,
            cancellationToken);

    public Task<GateResult<RegisterResponse>> RegisterAsync(string login, CredentialsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = this.Resolve(login, GameServerRoutes.RegisterPath);
        return this.SendAsync(
            HttpMethod.Post,
            uri,
            request,
            (response, token) => ClassifyCredentialsAsync<RegisterResponse>(response, RegisterSucceeded, token),
            cancellationToken);
    }

    public Task<GateResult<PasswordChanged>> ChangePasswordAsync(string login, PasswordChangeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return this.SendAsync(
            HttpMethod.Post,
            this.Resolve(login, GameServerRoutes.PasswordPath),
            request,
            static (response, token) => response.StatusCode == System.Net.HttpStatusCode.NoContent
                ? Task.FromResult(new GateResult<PasswordChanged>(GateOutcome.Ok, new PasswordChanged(), HttpStatus: 204))
                : ClassifyCredentialsAsync<PasswordChanged>(response, 204, token),
            cancellationToken);
    }

    public Task<GateResult<LoginResponse>> LoginAsync(string login, CredentialsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = this.Resolve(login, GameServerRoutes.LoginPath);
        return this.SendAsync(
            HttpMethod.Post,
            uri,
            request,
            (response, token) => ClassifyCredentialsAsync<LoginResponse>(response, LoginSucceeded, token),
            cancellationToken);
    }

    public void Dispose() => this.httpClient.Dispose();

    /// <summary>status：200 且通过 <see cref="GameServerStatusValidator"/> 为成功；401/429、404、503 各有分类；其余一律无效。</summary>
    private static async Task<GateResult<GameServerStatus>> ClassifyStatusAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        switch (status)
        {
            case 401:
            case 429:
                return new GateResult<GameServerStatus>(GateOutcome.TokenRejected, HttpStatus: status);
            case 404:
                return new GateResult<GameServerStatus>(GateOutcome.GateDisabled, HttpStatus: status);
            case 503:
                return new GateResult<GameServerStatus>(GateOutcome.NotReady, HttpStatus: status);
            case 200:
                break;
            default:
                return InvalidResponse<GameServerStatus>(status);
        }

        var body = await ReadLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return InvalidResponse<GameServerStatus>(status);
        }

        var validation = GameServerStatusValidator.Parse(Encoding.UTF8.GetString(body));
        return validation.IsValid
            ? new GateResult<GameServerStatus>(GateOutcome.Ok, validation.Status, HttpStatus: status)
            : InvalidResponse<GameServerStatus>(status);
    }

    /// <summary>
    /// register/login：只有约定的成功状态码且响应体合法才算成功。失败按状态码与 <see cref="ApiError.Code"/> 共同判定，
    /// 对不上约定的组合（含 3xx、500、错误体不是约定 JSON）一律无效，且不带服务端的消息。
    /// </summary>
    private static async Task<GateResult<T>> ClassifyCredentialsAsync<T>(
        HttpResponseMessage response,
        int succeeded,
        CancellationToken cancellationToken)
        where T : class
    {
        var status = (int)response.StatusCode;
        if (status is >= 200 and <= 399)
        {
            if (status != succeeded)
            {
                return InvalidResponse<T>(status);
            }

            var value = Deserialize<T>(await ReadLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false));
            return value is null
                ? InvalidResponse<T>(status)
                : new GateResult<T>(GateOutcome.Ok, value, HttpStatus: status);
        }

        var error = Deserialize<ApiError>(await ReadLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false));
        if (error is not { Code.Length: > 0, Message.Length: > 0 })
        {
            return InvalidResponse<T>(status);
        }

        GateOutcome? outcome = (status, error.Code) switch
        {
            (401, "unauthorized") or (429, "too_many_requests") => GateOutcome.TokenRejected,
            (404, "not_found") => GateOutcome.GateDisabled,
            (503, "service_unavailable") => GateOutcome.NotReady,
            (401, "invalid_credentials") or (400, "invalid_request") or (409, "account_exists") => GateOutcome.Failed,
            _ => null,
        };
        return outcome is { } known
            ? new GateResult<T>(known, Error: error, HttpStatus: status)
            : InvalidResponse<T>(status);
    }

    private static T? Deserialize<T>(byte[]? body)
        where T : class
    {
        if (body is null || body.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body, ContractJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GateResult<T> InvalidResponse<T>(int status)
        where T : class =>
        new(GateOutcome.InvalidResponse, HttpStatus: status, Message: GateClientMessages.InvalidResponse);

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

    /// <summary>
    /// 由 status 的 <c>login</c> 前缀拼出注册或登录地址。前缀必须是以 <c>/</c> 开头、不以 <c>//</c> 开头、
    /// 不含 <c>?</c>、<c>#</c>、<c>\</c> 的路径，拼出的地址必须仍在 <c>BaseUrl</c> 的主机与端口上，token 不会发往别处。
    /// </summary>
    private Uri Resolve(string login, Func<string, string> path)
    {
        ArgumentException.ThrowIfNullOrEmpty(login);
        if (login[0] != '/'
            || login.StartsWith("//", StringComparison.Ordinal)
            || login.IndexOfAny(['?', '#', '\\']) >= 0)
        {
            throw new ArgumentException("login 必须是以 / 开头的相对路径。", nameof(login));
        }

        var uri = new Uri(this.baseUrl, path(login));
        if (Uri.Compare(
                uri,
                this.baseUrl,
                UriComponents.SchemeAndServer,
                UriFormat.UriEscaped,
                StringComparison.OrdinalIgnoreCase) != 0)
        {
            throw new ArgumentException("login 路径超出了服务端地址。", nameof(login));
        }

        return uri;
    }

    private async Task<GateResult<T>> SendAsync<T>(
        HttpMethod method,
        Uri uri,
        object? body,
        Func<HttpResponseMessage, CancellationToken, Task<GateResult<T>>> classify,
        CancellationToken cancellationToken)
        where T : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(this.timeout);
        var operationToken = deadline.Token;
        try
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", this.token);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, options: ContractJson.Options);
            }

            using var response = await this.httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                operationToken).ConfigureAwait(false);
            return await classify(response, operationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GateResult<T>(GateOutcome.Unreachable, Message: GateClientMessages.Timeout);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return new GateResult<T>(GateOutcome.Unreachable, Message: GateClientMessages.NetworkError);
        }
    }
}
