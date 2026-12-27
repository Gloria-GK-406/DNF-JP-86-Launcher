using System.Globalization;
using System.Net;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Downloads;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Status;

namespace Dfo.Launcher.Gateway.Api;

/// <summary>
/// 给启动器的公开 API（<see cref="GatewayRoutes"/>，设计稿第 4.2 节），不要求认证；所有错误都用 <see cref="ApiError"/>。
/// <c>content</c>、<c>launcher</c>、<c>notices</c>、<c>events</c>、<c>changelog</c> 在维护中照常返回。
/// </summary>
public static class PublicApi
{
    /// <summary>注册、登录请求体上限。</summary>
    public const int MaxCredentialsBytes = 4 * 1024;

    // 两份最长密码加上账号，JSON 转义后可能超过 4 KiB，使用 Gate 的上限。
    private const int MaxPasswordChangeBytes = 8 * 1024;

    /// <summary>申请下载链接的请求体上限：最多 500 个 sha256，留足余量。</summary>
    public const int MaxDownloadRequestBytes = 64 * 1024;

    private const string JsonContentType = "application/json";

    public static IEndpointRouteBuilder MapPublicApi(this IEndpointRouteBuilder routes)
    {
        routes.MapGet(GatewayRoutes.Status, (GatewayStatusService status) => Json(status.GetCurrent().Status));
        routes.MapGet(GatewayRoutes.Notices, (NoticeService notices) => Json(notices.Latest()));
        routes.MapGet(GatewayRoutes.Events, (EventService events) => Json(events.Active()));
        routes.MapGet(GatewayRoutes.Content, (ContentVersionService versions) => Manifest(versions.GetEffective()?.ManifestJson, "游戏"));
        routes.MapGet(GatewayRoutes.Launcher, (LauncherVersionService versions) => Manifest(versions.GetEffective()?.ManifestJson, "启动器"));
        routes.MapGet(GatewayRoutes.Changelog, GetChangelog);
        routes.MapPost(GatewayRoutes.Downloads, IssueDownloadsAsync);
        routes.MapPost(GatewayRoutes.LauncherDownload, IssueLauncherDownloadAsync);
        routes.MapPost(GatewayRoutes.Register, (HttpContext context, GatewayStatusService status, GameServerClient client) =>
            ForwardAsync(context, status, client, GameServerRoutes.RegisterPath));
        routes.MapPost(GatewayRoutes.Password, (HttpContext context, GatewayStatusService status, GameServerClient client) =>
            ForwardAsync(context, status, client, GameServerRoutes.PasswordPath, MaxPasswordChangeBytes));
        routes.MapPost(GatewayRoutes.Login, (HttpContext context, GatewayStatusService status, GameServerClient client) =>
            ForwardAsync(context, status, client, GameServerRoutes.LoginPath));
        return routes;
    }

    public static IResult Error(int statusCode, string code, string message, IReadOnlyDictionary<string, string>? fieldErrors = null) =>
        Results.Json(new ApiError(code, message, fieldErrors), ContractJson.Options, JsonContentType, statusCode);

    private static IResult Json<T>(T value) => Results.Json(value, ContractJson.Options, JsonContentType);

    private static IResult Manifest(string? manifestJson, string label) =>
        manifestJson is null
            ? Error(StatusCodes.Status404NotFound, ApiErrorCodes.NoVersion, $"还没有有效的{label}版本。")
            : Results.Text(manifestJson, JsonContentType, System.Text.Encoding.UTF8);

    private static IResult GetChangelog(HttpRequest request, ChangelogService changelog)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var page = ParseQuery(request, "page", 1, int.MaxValue, 1, errors);
        var pageSize = ParseQuery(request, "pageSize", 1, ChangelogService.MaxPageSize, ChangelogService.DefaultPageSize, errors);
        if (errors.Count > 0)
        {
            return Error(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, "分页参数无效。", errors);
        }

        return Json(changelog.GetPage(page, pageSize));
    }

    internal static int ParseQuery(HttpRequest request, string name, int min, int max, int defaultValue, Dictionary<string, string> errors)
    {
        if (!request.Query.TryGetValue(name, out var values))
        {
            return defaultValue;
        }

        if (values.Count == 1
            && int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value >= min
            && value <= max)
        {
            return value;
        }

        errors[name] = string.Create(CultureInfo.InvariantCulture, $"{name} 必须是 {min}–{max} 之间的整数。");
        return defaultValue;
    }

    /// <summary>
    /// 先算 status：不是 ready 就返回 503 与对应错误码，不转发。ready 时把请求体原样转发到服务端，
    /// 原样返回状态码与响应体；转发失败或超时返回 503 <c>server_unavailable</c>。不记录请求体与响应体。
    /// </summary>
    private static async Task<IResult> ForwardAsync(
        HttpContext context,
        GatewayStatusService statusService,
        GameServerClient client,
        Func<string, string> pathFor,
        int bodyLimit = MaxCredentialsBytes)
    {
        var view = statusService.GetCurrent();
        if (GatewayStatusEvaluator.RejectionCode(view.Status) is { } code)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, code, RejectionMessage(code));
        }

        var body = await ReadBodyAsync(context.Request, bodyLimit, context.RequestAborted).ConfigureAwait(false);
        if (body is null)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, ApiErrorCodes.InvalidRequest, FormattableString.Invariant($"请求体超过 {bodyLimit / 1024} KB。"));
        }

        // ready 意味着已绑定且有最后一次成功的状态。
        var binding = view.Server.Binding!;
        var login = view.Server.Snapshot!.LastSuccess!.Login!;
        var response = await client.ForwardAsync(
            binding.Address,
            binding.Token,
            pathFor(login),
            body,
            ClientIp(context),
            context.RequestAborted).ConfigureAwait(false);
        if (response is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, ApiErrorCodes.ServerUnavailable, RejectionMessage(ApiErrorCodes.ServerUnavailable));
        }

        return new RawResult(response);
    }

    /// <summary>签发下载链接（<see cref="DownloadService"/>）。维护中照常签发。</summary>
    private static Task<IResult> IssueDownloadsAsync(HttpContext context, DownloadService downloads) =>
        IssueAsync<DownloadLinksRequest, DownloadLinksResponse>(context, MaxDownloadRequestBytes, downloads.Issue);

    /// <summary>签发启动器安装包的下载链接（<see cref="DownloadService.IssueLauncher"/>）。维护中照常签发。</summary>
    private static Task<IResult> IssueLauncherDownloadAsync(HttpContext context, DownloadService downloads) =>
        IssueAsync<LauncherDownloadRequest, LauncherDownloadResponse>(context, MaxCredentialsBytes, downloads.IssueLauncher);

    private static async Task<IResult> IssueAsync<TRequest, TResponse>(
        HttpContext context,
        int limit,
        Func<string, TRequest?, TResponse> issue)
        where TRequest : class
    {
        var body = await ReadBodyAsync(context.Request, limit, context.RequestAborted).ConfigureAwait(false);
        if (body is null)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, ApiErrorCodes.InvalidRequest, "请求体过大。");
        }

        TRequest? request;
        try
        {
            request = System.Text.Json.JsonSerializer.Deserialize<TRequest>(body, ContractJson.Options);
        }
        catch (System.Text.Json.JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, "请求体不是有效的 JSON。");
        }

        try
        {
            return Json(issue(ClientIp(context) ?? "unknown", request));
        }
        catch (DownloadRejectedException rejected)
        {
            return Error(rejected.StatusCode, rejected.Code, rejected.Message);
        }
    }

    private static string RejectionMessage(string code) => code switch
    {
        ApiErrorCodes.Maintenance => "服务器维护中。",
        ApiErrorCodes.PvfMismatch => "服务器数据与客户端版本不一致，暂时无法登录。",
        _ => "服务器暂不可用。",
    };

    private static string? ClientIp(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return null;
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    /// <summary>读取请求体；超过 <paramref name="limit"/> 时返回 null。</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int limit, CancellationToken cancellationToken)
    {
        if (request.ContentLength > limit)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>原样写出服务端的状态码、Content-Type 与响应体。</summary>
    private sealed class RawResult(ForwardedResponse response) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = response.StatusCode;
            if (response.StatusCode == StatusCodes.Status204NoContent)
            {
                return Task.CompletedTask;
            }

            httpContext.Response.ContentType = response.ContentType;
            httpContext.Response.ContentLength = response.Body.Length;
            return httpContext.Response.Body.WriteAsync(response.Body, httpContext.RequestAborted).AsTask();
        }
    }
}

/// <summary>未处理的异常与没有响应体的错误状态码统一写成 <see cref="ApiError"/>。</summary>
public static class ApiErrorMiddleware
{
    public const string InternalError = "internal_error";
    public const string NotFound = "not_found";
    public const string MethodNotAllowed = "method_not_allowed";

    public static IApplicationBuilder UseApiErrors(this IApplicationBuilder app)
    {
        app.UseExceptionHandler(handler => handler.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return context.Response.WriteAsJsonAsync(
                new ApiError(InternalError, "网关内部错误。"),
                ContractJson.Options,
                context.RequestAborted);
        }));
        app.UseStatusCodePages(async statusContext =>
        {
            var response = statusContext.HttpContext.Response;
            var code = response.StatusCode switch
            {
                StatusCodes.Status404NotFound => NotFound,
                StatusCodes.Status405MethodNotAllowed => MethodNotAllowed,
                _ => string.Create(CultureInfo.InvariantCulture, $"http_{response.StatusCode}"),
            };
            var message = response.StatusCode switch
            {
                StatusCodes.Status404NotFound => "接口不存在。",
                StatusCodes.Status405MethodNotAllowed => "接口不支持该请求方法。",
                _ => string.Create(CultureInfo.InvariantCulture, $"请求失败（HTTP {response.StatusCode}）。"),
            };
            await response.WriteAsJsonAsync(new ApiError(code, message), ContractJson.Options, statusContext.HttpContext.RequestAborted)
                .ConfigureAwait(false);
        });
        return app;
    }
}
