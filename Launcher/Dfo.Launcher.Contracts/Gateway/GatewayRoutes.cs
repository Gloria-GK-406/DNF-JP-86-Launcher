namespace Dfo.Launcher.Contracts.Gateway;

/// <summary>
/// 网关公开 API（v2）的相对路径。<see cref="Content"/> 与 <see cref="Launcher"/> 的响应体就是签名文档本身，
/// 没有有效版本时返回 404 与 <see cref="ApiErrorCodes.NoVersion"/>。
/// </summary>
public static class GatewayRoutes
{
    public const string Prefix = "api/launcher/v2/";

    public const string Status = Prefix + "status";
    public const string Notices = Prefix + "notices";
    public const string Events = Prefix + "events";
    public const string Content = Prefix + "content";
    public const string Launcher = Prefix + "launcher";

    /// <summary>查询参数 <c>page</c>、<c>pageSize</c>。</summary>
    public const string Changelog = Prefix + "changelog";

    /// <summary>POST <see cref="DownloadLinksRequest"/>，返回 <see cref="DownloadLinksResponse"/>。</summary>
    public const string Downloads = Prefix + "downloads";

    /// <summary>POST <see cref="LauncherDownloadRequest"/>，返回 <see cref="LauncherDownloadResponse"/>（2026-11-12 加入，启动器 1.0.1 起使用）。</summary>
    public const string LauncherDownload = Prefix + "launcher/download";

    public const string Register = Prefix + "register";
    public const string Password = Prefix + "password";
    public const string Login = Prefix + "login";

    public static string ChangelogPage(int page, int pageSize) =>
        FormattableString.Invariant($"{Changelog}?page={page}&pageSize={pageSize}");
}
