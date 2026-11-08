using System.Globalization;
using System.Threading.RateLimiting;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Api;
using Microsoft.AspNetCore.RateLimiting;

namespace Dfo.Launcher.Gateway.Admin;

/// <summary>
/// 后台登录（<c>POST /admin/api/session</c>）限流，只作用于登录请求：
/// 先按远端 IP 固定窗口（每分钟 <see cref="PermitsPerIpPerWindow"/> 次），再过全局并发
/// （同时 <see cref="ConcurrencyLimit"/> 个、排队 <see cref="QueueLimit"/> 个）。任一项超出返回 429 <c>too_many_requests</c>。
/// 并发许可覆盖整个请求（含 PBKDF2 与失败延时），用来限制并发猜密码造成的 CPU 消耗。
/// </summary>
public static class AdminLoginRateLimiting
{
    public const int ConcurrencyLimit = 2;
    public const int QueueLimit = 8;
    public const int PermitsPerIpPerWindow = 10;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private static readonly PathString LoginPath = new(AdminApi.Prefix + "/session");

    public static IServiceCollection AddAdminLoginRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = OnRejectedAsync;
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(PerIp(), Concurrency());
        });
        return services;
    }

    /// <summary>是否为登录请求（忽略大小写与末尾的 <c>/</c>）。</summary>
    public static bool IsLoginRequest(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!HttpMethods.IsPost(request.Method))
        {
            return false;
        }

        var path = request.Path.Value ?? string.Empty;
        return new PathString(path.Length > 1 ? path.TrimEnd('/') : path).Equals(LoginPath, StringComparison.OrdinalIgnoreCase);
    }

    private static PartitionedRateLimiter<HttpContext> PerIp() =>
        PartitionedRateLimiter.Create<HttpContext, string>(context => IsLoginRequest(context.Request)
            ? RateLimitPartition.GetFixedWindowLimiter(RemoteKey(context), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = PermitsPerIpPerWindow,
                Window = Window,
                QueueLimit = 0,
                AutoReplenishment = true,
            })
            : RateLimitPartition.GetNoLimiter(string.Empty));

    private static PartitionedRateLimiter<HttpContext> Concurrency() =>
        PartitionedRateLimiter.Create<HttpContext, string>(context => IsLoginRequest(context.Request)
            ? RateLimitPartition.GetConcurrencyLimiter("login", _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = ConcurrencyLimit,
                QueueLimit = QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            })
            : RateLimitPartition.GetNoLimiter(string.Empty));

    private static string RemoteKey(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "unknown";
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    private static ValueTask OnRejectedAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var response = context.HttpContext.Response;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        return new ValueTask(response.WriteAsJsonAsync(
            new ApiError(AdminErrorCodes.TooManyRequests, "登录尝试过于频繁，请稍后再试。"),
            ContractJson.Options,
            cancellationToken));
    }
}
