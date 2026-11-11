using System.Globalization;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Downloads;
using Dfo.Launcher.Gateway.Releases;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Dfo.Launcher.Gateway.Api;

/// <summary>
/// 管理 API（<c>/admin/api/*</c>，BD-005）。除 <c>session</c> 外全部要求登录，未登录返回 401 不重定向；
/// 修改类请求只接受 <c>application/json</c>（415）；校验错误返回 400 <c>{code,message,fieldErrors?}</c>（BD-008）。
/// 不提供删除或修改版本、删除操作记录的端点。
/// </summary>
public static class AdminApi
{
    public const string Prefix = "/admin/api";

    /// <summary>概览里的最近操作记录条数。</summary>
    public const int OverviewAuditCount = 7;

    /// <summary>管理 API 请求体上限：版本文件可能有几千个条目。</summary>
    public const int MaxBodyBytes = 8 * 1024 * 1024;

    public const string NotInMaintenanceWarning = "not_in_maintenance";

    public static IEndpointRouteBuilder MapAdminApi(this IEndpointRouteBuilder routes)
    {
        var anonymous = routes.MapGroup(Prefix).AddEndpointFilter(MapValidationErrors);
        anonymous.MapGet("session", GetSession);
        anonymous.MapPost("session", LoginAsync);
        anonymous.MapDelete("session", LogoutAsync);

        var api = routes.MapGroup(Prefix).RequireAuthorization().AddEndpointFilter(MapValidationErrors);
        api.MapGet("overview", GetOverview);

        api.MapGet("notices", (NoticeService notices) => Json(notices.List()));
        api.MapPost("notices", AddNoticeAsync);
        api.MapDelete("notices/{id:long}", (long id, NoticeService notices) =>
            notices.Delete(id) ? Results.NoContent() : NotFound("公告"));

        api.MapGet("events", (EventService events) => Json(events.List()));
        api.MapPost("events", CreateEventAsync);
        api.MapPut("events/{id:long}", UpdateEventAsync);
        api.MapDelete("events/{id:long}", (long id, EventService events) =>
            events.Delete(id) ? Results.NoContent() : NotFound("活动"));

        api.MapGet("versions/content", (ContentVersionService versions) =>
            Json(versions.List().Select(ContentVersionView.From).ToList()));
        api.MapGet("versions/launcher", (LauncherVersionService versions) =>
            Json(versions.List().Select(LauncherVersionView.From).ToList()));
        api.MapPost("versions/content/preview", PreviewContentAsync);
        api.MapPost("versions/content", AddContentAsync);
        api.MapPost("versions/launcher/preview", PreviewLauncherAsync);
        api.MapPost("versions/launcher", AddLauncherAsync);

        api.MapGet("downloads/credentials", (CosCredentialService credentials) => Json(CosCredentialsView.From(credentials.Current)));
        api.MapPost("downloads/credentials/verify", VerifyCredentialsAsync);
        api.MapPost("downloads/credentials", SaveCredentialsAsync);

        api.MapGet("server", GetServer);
        api.MapPost("server/bind", BindAsync);
        api.MapPost("server/refresh", RefreshAsync);
        api.MapPut("maintenance", SetMaintenanceAsync);

        api.MapGet("audit", GetAudit);
        return routes;
    }

    /// <summary>
    /// <c>/admin/api</c> 下的修改类请求（POST、PUT、PATCH，以及带请求体的 DELETE）必须是 <c>application/json</c>，
    /// 否则 415。放在认证授权之后：未登录的请求先得到 401。
    /// </summary>
    public static IApplicationBuilder UseAdminJsonOnly(this IApplicationBuilder app) =>
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(Prefix, StringComparison.OrdinalIgnoreCase),
            branch => branch.Use(async (context, next) =>
            {
                if (RequiresJson(context.Request) && !IsJson(context.Request.ContentType))
                {
                    await PublicApi.Error(
                            StatusCodes.Status415UnsupportedMediaType,
                            AdminErrorCodes.UnsupportedMediaType,
                            "修改类请求只接受 application/json。")
                        .ExecuteAsync(context)
                        .ConfigureAwait(false);
                    return;
                }

                await next(context).ConfigureAwait(false);
            }));

    private static bool RequiresJson(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        || HttpMethods.IsPut(request.Method)
        || HttpMethods.IsPatch(request.Method)
        || (HttpMethods.IsDelete(request.Method) && (request.ContentLength > 0 || request.Headers.TransferEncoding.Count > 0));

    private static bool IsJson(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var parsed)
        && parsed.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
        && (!parsed.Charset.HasValue || parsed.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase));

    // ---- 会话 ----

    private static IResult GetSession(HttpContext context, AdminAccountService accounts) =>
        Json(new SessionView(context.User.Identity?.IsAuthenticated == true, accounts.IsInitialized));

    private static async Task<IResult> LoginAsync(HttpContext context, AdminAccountService accounts)
    {
        var (request, error) = await ReadAsync<LoginRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        if (!accounts.IsInitialized)
        {
            return PublicApi.Error(
                StatusCodes.Status503ServiceUnavailable,
                AdminErrorCodes.AdminNotInitialized,
                "还没有后台账号：设置 Gateway__Admin__InitialPassword 后重启网关，或运行 reset-admin-password 命令。");
        }

        var stamp = accounts.Verify(request!.Password);
        if (stamp is null)
        {
            await Task.Delay(AdminAuthentication.LoginFailureDelay, context.RequestAborted).ConfigureAwait(false);
            return PublicApi.Error(StatusCodes.Status401Unauthorized, AdminErrorCodes.InvalidCredentials, "密码错误。");
        }

        await AdminAuthentication.SignInAsync(context, stamp).ConfigureAwait(false);
        return Json(new SessionView(true, true));
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, AdminAccountService accounts)
    {
        await AdminAuthentication.SignOutAsync(context).ConfigureAwait(false);
        return Json(new SessionView(false, accounts.IsInitialized));
    }

    // ---- 概览 ----

    private static IResult GetOverview(
        MaintenanceService maintenance,
        ServerMonitor monitor,
        ContentVersionService contentVersions,
        LauncherVersionService launcherVersions,
        NoticeService notices,
        EventService events,
        AuditService audit)
    {
        var server = monitor.GetEffective();
        var content = contentVersions.GetEffective();
        var launcher = launcherVersions.GetEffective();
        return Json(new OverviewView
        {
            Maintenance = maintenance.Get(),
            Server = new ServerSummary
            {
                Bound = server.Binding is not null,
                Name = server.Binding?.Name,
                Health = server.Snapshot is { } snapshot ? ServerRepository.FormatHealth(snapshot.Health) : null,
                HealthDetail = server.Snapshot?.HealthDetail,
            },
            Content = content is null ? null : new VersionSummary(content.Version, content.AddedAt),
            Launcher = launcher is null ? null : new VersionSummary(launcher.Version, launcher.AddedAt),
            NoticeCount = notices.List().Count,
            ActiveEventCount = events.Active().Count,
            RecentAudit = audit.List(1, OverviewAuditCount).Items,
        });
    }

    // ---- 公告、活动 ----

    private static async Task<IResult> AddNoticeAsync(HttpContext context, NoticeService notices)
    {
        var (request, error) = await ReadAsync<NoticeRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var notice = notices.Add(request!.Title!, request.Body!);
        return Json(notice, StatusCodes.Status201Created);
    }

    private static async Task<IResult> CreateEventAsync(HttpContext context, EventService events)
    {
        var (request, error) = await ReadAsync<EventRequest>(context).ConfigureAwait(false);
        return error ?? Json(events.Create(ToInput(request!)), StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateEventAsync(long id, HttpContext context, EventService events)
    {
        var (request, error) = await ReadAsync<EventRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        return events.Update(id, ToInput(request!)) is { } updated ? Json(updated) : NotFound("活动");
    }

    // 名称缺失交给服务层报"不能为空"；简介缺失视为空串；轮播缺失视为不进轮播。
    private static EventInput ToInput(EventRequest request) =>
        new(request.Name ?? string.Empty, request.Summary ?? string.Empty, request.StartsAt, request.EndsAt, request.Carousel ?? false);

    // ---- 版本 ----

    private static async Task<IResult> PreviewContentAsync(HttpContext context, ContentReleaseService releases)
    {
        var (request, error) = await ReadAsync<ManifestRequest>(context).ConfigureAwait(false);
        return error ?? Json(await releases.PreviewAsync(request!.Manifest, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> AddContentAsync(HttpContext context, ContentReleaseService releases, MaintenanceService maintenance)
    {
        var (request, error) = await ReadAsync<ManifestRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var result = await releases.AddAsync(request!.Manifest, request.Notes, context.RequestAborted).ConfigureAwait(false);
        if (result.Record is null)
        {
            return Rejected(result.Preview.Errors, result.Preview);
        }

        var view = new ContentAddView(
            ContentVersionView.From(result.Record),
            result.Preview,
            maintenance.Get() ? null : NotInMaintenanceWarning);
        return Json(view, StatusCodes.Status201Created);
    }

    private static async Task<IResult> PreviewLauncherAsync(HttpContext context, LauncherReleaseService releases)
    {
        var (request, error) = await ReadAsync<ManifestRequest>(context).ConfigureAwait(false);
        return error ?? Json(await releases.PreviewAsync(request!.Manifest, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> AddLauncherAsync(HttpContext context, LauncherReleaseService releases)
    {
        var (request, error) = await ReadAsync<ManifestRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var result = await releases.AddAsync(request!.Manifest, request.Notes, context.RequestAborted).ConfigureAwait(false);
        return result.Record is null
            ? Rejected(result.Preview.Errors, result.Preview)
            : Json(new LauncherAddView(LauncherVersionView.From(result.Record), result.Preview), StatusCodes.Status201Created);
    }

    private static IResult Rejected<TPreview>(IReadOnlyList<ReleaseError> errors, TPreview preview)
    {
        var code = errors.Count > 0 ? errors[0].Code : ApiErrorCodes.InvalidRequest;
        var message = string.Join(" ", errors.Select(item => item.Message));
        return Json(new ReleaseRejection<TPreview>(code, message, preview), StatusCodes.Status400BadRequest);
    }

    // ---- 授权 key ----

    private static async Task<IResult> VerifyCredentialsAsync(HttpContext context, CosCredentialService credentials)
    {
        var (request, error) = await ReadAsync<CosVerifyRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var result = await credentials
            .VerifyAsync(request!.Bucket, request.Region, request.SecretId, request.SecretKey, context.RequestAborted)
            .ConfigureAwait(false);
        return Json(result);
    }

    private static async Task<IResult> SaveCredentialsAsync(HttpContext context, CosCredentialService credentials)
    {
        var (request, error) = await ReadAsync<CosSaveRequest>(context).ConfigureAwait(false);
        return error ?? Json(CosCredentialsView.From(credentials.Save(request!.VerificationId)));
    }

    // ---- 服务端与维护 ----

    private static IResult GetServer(ServerMonitor monitor, MaintenanceService maintenance, ContentVersionService versions) =>
        Json(ServerView.Build(monitor.GetEffective(), maintenance.Get(), versions.GetEffective()));

    private static async Task<IResult> BindAsync(
        HttpContext context,
        [FromServices] ServerBindingService binding, // 它有名为 BindAsync 的实例方法，不标注会被当成自定义参数绑定。
        ServerMonitor monitor,
        MaintenanceService maintenance,
        ContentVersionService versions)
    {
        var (request, error) = await ReadAsync<BindRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var result = await binding.BindAsync(request!.Name ?? string.Empty, request.Address ?? string.Empty, request.Token ?? string.Empty, context.RequestAborted)
            .ConfigureAwait(false);
        return result.Outcome switch
        {
            ServerProbeOutcome.Ok => Json(ServerView.Build(monitor.GetEffective(), maintenance.Get(), versions.GetEffective())),
            ServerProbeOutcome.TokenRejected => PublicApi.Error(
                StatusCodes.Status400BadRequest, AdminErrorCodes.TokenRejected, $"{result.Detail}。"),
            ServerProbeOutcome.NotReady => PublicApi.Error(
                StatusCodes.Status400BadRequest, AdminErrorCodes.ServerNotReady, $"{result.Detail}。"),
            ServerProbeOutcome.NotAServer => PublicApi.Error(
                StatusCodes.Status400BadRequest, AdminErrorCodes.NotAServer, $"这不是合法的游戏服务端：{result.Detail}"),
            _ => PublicApi.Error(
                StatusCodes.Status400BadRequest, AdminErrorCodes.Unreachable, $"连不上服务端：{result.Detail}"),
        };
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext context,
        ServerPoller poller,
        ServerMonitor monitor,
        MaintenanceService maintenance,
        ContentVersionService versions)
    {
        await poller.RefreshAsync(context.RequestAborted).ConfigureAwait(false);
        return Json(ServerView.Build(monitor.GetEffective(), maintenance.Get(), versions.GetEffective()));
    }

    private static async Task<IResult> SetMaintenanceAsync(HttpContext context, MaintenanceService maintenance)
    {
        var (request, error) = await ReadAsync<MaintenanceRequest>(context).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        if (request!.Maintenance is not { } value)
        {
            throw new GatewayValidationException("maintenance", "maintenance 必须是 true 或 false。");
        }

        await maintenance.SetAsync(value, context.RequestAborted).ConfigureAwait(false);
        return Json(new MaintenanceView(maintenance.Get()));
    }

    // ---- 操作记录 ----

    private static IResult GetAudit(HttpRequest request, AuditService audit)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var page = PublicApi.ParseQuery(request, "page", 1, int.MaxValue, 1, errors);
        var pageSize = PublicApi.ParseQuery(request, "pageSize", 1, AuditService.MaxPageSize, 20, errors);
        if (errors.Count > 0)
        {
            return PublicApi.Error(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, "分页参数无效。", errors);
        }

        return Json(audit.List(page, pageSize));
    }

    // ---- 公共 ----

    private static async ValueTask<object?> MapValidationErrors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (GatewayValidationException exception)
        {
            return PublicApi.Error(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, exception.Message, exception.FieldErrors);
        }
    }

    /// <summary>读取并反序列化 JSON 请求体：为空或不是合法 JSON 时 400，超过 <see cref="MaxBodyBytes"/> 时 413。</summary>
    private static async Task<(T? Value, IResult? Error)> ReadAsync<T>(HttpContext context)
        where T : class
    {
        var request = context.Request;
        if (request.ContentLength > MaxBodyBytes)
        {
            return (null, TooLarge());
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, context.RequestAborted).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return (null, TooLarge());
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            return (null, PublicApi.Error(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, "请求体为空。"));
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), ContractJson.Options);
            return value is null
                ? (null, PublicApi.Error(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, "请求体不能是 null。"))
                : (value, null);
        }
        catch (JsonException exception)
        {
            return (null, PublicApi.Error(
                StatusCodes.Status400BadRequest,
                ApiErrorCodes.InvalidRequest,
                "请求体不是合法的 JSON 或字段类型不对：" + exception.Message));
        }

        static IResult TooLarge() => PublicApi.Error(
            StatusCodes.Status413PayloadTooLarge,
            ApiErrorCodes.InvalidRequest,
            string.Create(CultureInfo.InvariantCulture, $"请求体超过 {MaxBodyBytes / 1024 / 1024} MB。"));
    }

    private static IResult NotFound(string label) =>
        PublicApi.Error(StatusCodes.Status404NotFound, AdminErrorCodes.NotFound, $"{label}不存在。");

    private static IResult Json<T>(T value, int statusCode = StatusCodes.Status200OK) =>
        Results.Json(value, ContractJson.Options, "application/json", statusCode);
}
