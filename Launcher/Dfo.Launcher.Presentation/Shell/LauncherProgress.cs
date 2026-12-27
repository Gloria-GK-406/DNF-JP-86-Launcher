using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Components;

/// <summary>Track: null hides the bar, a negative value is indeterminate, otherwise a percentage.</summary>
public sealed record LauncherProgress(
    string Title,
    IReadOnlyList<string> Meta,
    double? Track = null,
    string? Detail = null,
    string? Extra = null,
    bool IsError = false,
    Func<Task>? Retry = null,
    bool ShowsServer = false);

public static class LauncherProgressPresenter
{
    public static LauncherProgress Describe(LauncherShell shell, string launcherVersion)
    {
        if (shell.LaunchError is { } launchError)
        {
            return new("启动失败", [], Detail: launchError, IsError: true);
        }

        if (shell.Run == GameRunState.Starting)
        {
            return new("正在登录并启动游戏", [], -1);
        }

        if (shell.Run == GameRunState.Running)
        {
            return new("游戏运行中", []);
        }

        var content = shell.Content;
        switch (content.State)
        {
            case ContentUpdaterState.Checking:
                return new("正在检查更新", [], -1);
            case ContentUpdaterState.Scanning when content.Scan is { } scan:
                return new("正在检查文件",
                    [$"{scan.ScannedFiles} / {scan.TotalFiles} 个文件"],
                    Percent(scan.ScannedBytes, scan.TotalBytes), scan.CurrentPath);
            case ContentUpdaterState.Scanning:
                return new("正在检查文件", [], -1);
            case ContentUpdaterState.DownloadTooLarge:
                return new("请从网盘下载完整客户端", [],
                    Detail: $"{(content.IsRepair ? "修复" : $"更新到 {content.TargetVersion} ")}需下载 {Format.Megabytes(content.DownloadBytes)} · {content.DownloadFiles} 个文件",
                    IsError: true);
            case ContentUpdaterState.UpdateAvailable:
                return new($"发现新版本 {content.TargetVersion}",
                    content.InstalledVersion is { } current ? [$"当前 {current}"] : [],
                    Detail: $"需下载 {Format.Megabytes(content.DownloadBytes)} · {content.DownloadFiles} 个文件");
            case ContentUpdaterState.Downloading:
                var download = content.Download ?? new DownloadProgress(content.DownloadBytes, 0, 0, null, null, 0, content.DownloadFiles);
                return new($"正在下载 {content.TargetVersion}",
                    [
                        $"{Format.Megabytes(download.DownloadedBytes)} / {Format.Megabytes(download.TotalBytes)}",
                        Format.Speed(download.BytesPerSecond),
                        $"剩余 {Format.Remaining(download.Remaining)}",
                    ],
                    Percent(download.DownloadedBytes, download.TotalBytes),
                    download.CurrentPath,
                    $"{download.CompletedFiles} / {download.TotalFiles} 个文件");
            case ContentUpdaterState.Paused:
                return new($"已暂停 {content.TargetVersion}",
                    content.Download is { } paused
                        ? [$"{Format.Megabytes(paused.DownloadedBytes)} / {Format.Megabytes(paused.TotalBytes)}"]
                        : []);
            case ContentUpdaterState.Applying:
                return new("正在安装更新", [], -1);
            case ContentUpdaterState.NeedsRepair:
                return new(content.Message ?? "没有找到版本信息", content.TargetVersion is { } latest ? [$"最新 {latest}"] : []);
            case ContentUpdaterState.NotGameDirectory:
                return new(content.Message ?? "当前目录不是游戏客户端", [], IsError: true);
            case ContentUpdaterState.Failed:
                return new("更新失败", [], Detail: content.Message, IsError: true, Retry: () => shell.RetryContentAsync());
            case ContentUpdaterState.GatewayError when shell.Server == ServerState.Unreachable:
                break;
            case ContentUpdaterState.GatewayError:
            case ContentUpdaterState.TrustNotConfigured:
            case ContentUpdaterState.NoRemoteVersion:
            case ContentUpdaterState.InvalidManifest:
                return new("无法检查更新", [], Detail: content.Message, IsError: true, Retry: () => shell.RetryContentAsync());
        }

        // 进度区显示服务器状态时，主按钮下方不再重复同一句提示（ShowsServer）。
        switch (shell.Server)
        {
            case ServerState.Checking:
                return new("正在连接服务器", [], -1, ShowsServer: true);
            case ServerState.ConfigError:
                return new("启动器配置有误", [], Detail: shell.ServerMessage, IsError: true, Retry: () => shell.RetryAsync(), ShowsServer: true);
            case ServerState.Unreachable:
                return new("无法连接服务器", [], Detail: shell.ServerMessage, IsError: true, Retry: () => shell.RetryAsync(), ShowsServer: true);
        }

        if (shell.SelfUpdateCheckFailed)
        {
            return new("无法检查启动器更新", [], Detail: shell.SelfUpdate.Message, IsError: true, Retry: () => shell.RetryAsync());
        }

        switch (shell.Server)
        {
            case ServerState.Maintenance:
                return new(LauncherShell.MaintenanceText, [], ShowsServer: true);
            case ServerState.Unavailable:
                return new(LauncherShell.UnavailableText, [], Retry: () => shell.RetryAsync(), ShowsServer: true);
            case ServerState.PvfMismatch:
                return new(LauncherShell.PvfMismatchText, [], ShowsServer: true);
        }

        return content.State == ContentUpdaterState.UpToDate
            ? new("游戏已是最新", content.InstalledVersion is { } installed ? [installed] : [], Detail: $"启动器 {launcherVersion}")
            : new("正在检查更新", [], -1);
    }

    private static double Percent(long done, long total) => total > 0 ? Math.Min(100, done * 100d / total) : 0;
}
