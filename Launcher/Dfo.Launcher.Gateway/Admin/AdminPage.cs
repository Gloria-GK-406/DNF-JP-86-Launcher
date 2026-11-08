namespace Dfo.Launcher.Gateway.Admin;

/// <summary>
/// 运营后台页面：静态文件在 <c>wwwroot/admin/</c>（<c>index.html</c>、<c>admin.css</c>、<c>admin.js</c>），
/// 数据全部来自 <c>/admin/api/*</c>。<c>/admin</c> 由默认文件中间件重定向到 <c>/admin/</c>，再返回 <c>index.html</c>。
/// 页面本身不需要登录（登录视图就在页面里）。
/// </summary>
public static class AdminPage
{
    public const string Path = "/admin/";

    /// <summary>
    /// 只允许同源脚本与样式（模板里有行内 style 属性，所以 style 放开 unsafe-inline），禁止被嵌入框架。
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; "
        + "connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    public static IApplicationBuilder UseAdminPage(this IApplicationBuilder app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                var headers = context.Context.Response.Headers;
                headers.CacheControl = "no-cache";
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers.ContentSecurityPolicy = ContentSecurityPolicy;
                headers["Referrer-Policy"] = "no-referrer";
            },
        });
        return app;
    }
}
