using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Dfo.Launcher.Gateway.Admin;

/// <summary>管理 API 自己的错误码（公开 API 的错误码在 <see cref="ApiErrorCodes"/>）。</summary>
public static class AdminErrorCodes
{
    /// <summary>未登录或会话失效（HTTP 401）。</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>密码错误（HTTP 401）。</summary>
    public const string InvalidCredentials = "invalid_credentials";

    /// <summary>还没有后台账号（HTTP 503）。</summary>
    public const string AdminNotInitialized = "admin_not_initialized";

    /// <summary>修改类请求不是 <c>application/json</c>（HTTP 415）。</summary>
    public const string UnsupportedMediaType = "unsupported_media_type";

    /// <summary>登录尝试过于频繁（HTTP 429）。</summary>
    public const string TooManyRequests = "too_many_requests";

    /// <summary>对象不存在（HTTP 404）。</summary>
    public const string NotFound = "not_found";

    /// <summary>网关没有配置签名公钥。</summary>
    public const string SigningKeyNotConfigured = "signing_key_not_configured";

    /// <summary>签名缺失、无效或不是配置的密钥签的。</summary>
    public const string InvalidSignature = "invalid_signature";

    /// <summary>版本文件或启动器配置的内容不合法。</summary>
    public const string InvalidManifest = "invalid_manifest";

    /// <summary>版本号不大于当前有效版本。</summary>
    public const string VersionNotGreater = "version_not_greater";

    /// <summary>抽查的 CDN 对象无法下载。</summary>
    public const string ObjectUnavailable = "object_unavailable";

    /// <summary>启动器安装包无法下载。</summary>
    public const string PackageUnavailable = "package_unavailable";

    /// <summary>启动器安装包的 sha256 或大小与配置不符。</summary>
    public const string PackageMismatch = "package_mismatch";

    /// <summary>绑定：服务端返回 401 或 429。</summary>
    public const string TokenRejected = "token_rejected";

    /// <summary>绑定：能连上但不是约定的服务端。</summary>
    public const string NotAServer = "not_a_server";

    /// <summary>绑定：服务端返回 503。</summary>
    public const string ServerNotReady = "server_not_ready";

    /// <summary>绑定：连接失败或超时。</summary>
    public const string Unreachable = "unreachable";
}

/// <summary>
/// 后台 Cookie 认证（RQ-016）：<c>HttpOnly</c>、<c>SameSite=Strict</c>、12 小时滑动续期。
/// 未登录时返回 401 与 <see cref="ApiError"/>，不重定向。每个请求都核对会话戳，改密码后旧会话立即失效。
/// </summary>
public static class AdminAuthentication
{
    public const string Scheme = "GatewayAdmin";
    public const string CookieName = "dfo_gateway_admin";
    public const string StampClaim = "dfo:stamp";
    public const string CookiePath = "/admin";

    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);

    /// <summary>密码错误时的固定延时，降低暴力尝试的速度。</summary>
    public static readonly TimeSpan LoginFailureDelay = TimeSpan.FromSeconds(1);

    public static IServiceCollection AddAdminAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(Scheme).AddCookie(Scheme, options =>
        {
            options.Cookie.Name = CookieName;
            options.Cookie.Path = CookiePath;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = SessionLifetime;
            options.SlidingExpiration = true;
            options.Events = new CookieAuthenticationEvents
            {
                OnRedirectToLogin = context =>
                    WriteErrorAsync(context.HttpContext, StatusCodes.Status401Unauthorized, AdminErrorCodes.Unauthorized, "未登录或会话已失效。"),
                OnRedirectToAccessDenied = context =>
                    WriteErrorAsync(context.HttpContext, StatusCodes.Status403Forbidden, "forbidden", "没有权限。"),
                OnValidatePrincipal = ValidateStampAsync,
            };
        });
        services.AddAuthorization();
        return services;
    }

    /// <summary>登录：写入带会话戳的 Cookie。</summary>
    public static Task SignInAsync(HttpContext context, string stamp)
    {
        ArgumentNullException.ThrowIfNull(context);
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "admin"), new Claim(StampClaim, stamp)],
            Scheme);
        return context.SignInAsync(Scheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
    }

    public static Task SignOutAsync(HttpContext context) => context.SignOutAsync(Scheme);

    private static async Task ValidateStampAsync(CookieValidatePrincipalContext context)
    {
        var stamp = context.Principal?.FindFirst(StampClaim)?.Value;
        var current = context.HttpContext.RequestServices.GetRequiredService<AdminAccountService>().GetSessionStamp();
        if (stamp is null || current is null || !StampEquals(stamp, current))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(Scheme).ConfigureAwait(false);
        }
    }

    private static bool StampEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));

    private static Task WriteErrorAsync(HttpContext context, int statusCode, string code, string message)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new ApiError(code, message), ContractJson.Options, context.RequestAborted);
    }
}
