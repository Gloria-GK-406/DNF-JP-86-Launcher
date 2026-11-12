using System.Diagnostics;

namespace Dfo.Launcher.Updates.SelfUpdate;

/// <summary><see cref="LauncherSelfUpdater"/> 的状态（RQ-038）。</summary>
public enum LauncherSelfUpdateState
{
    /// <summary>启动器不在 <c>launcher/app-&lt;版本&gt;/</c> 下运行，或没有 <c>current.json</c>（开发运行、预览）：不做自更新。</summary>
    NotApplicable,

    Idle,
    Checking,
    UpToDate,

    /// <summary>网关有效版本高于当前版本，一律强制更新；附 <see cref="LauncherSelfUpdateSnapshot.TargetVersion"/>。</summary>
    UpdateRequired,

    /// <summary>下载、校验、解压中；附 <see cref="LauncherSelfUpdateSnapshot.Download"/>。</summary>
    Downloading,

    /// <summary>新版本已就位、<c>current.json</c> 已指向它，等待"立即重启"。</summary>
    ReadyToRestart,

    /// <summary>准备新版本失败（附错误码），可以再调 <see cref="LauncherSelfUpdater.PrepareAsync"/> 重试。</summary>
    Failed,

    TrustNotConfigured,

    /// <summary>启动器配置签名无效或内容不合法。</summary>
    InvalidManifest,

    GatewayError,
}

/// <summary>下载进度，按安装包字节计。</summary>
public sealed record LauncherDownloadProgress(long TotalBytes, long DownloadedBytes);

/// <summary><see cref="LauncherSelfUpdater"/> 某一时刻的状态，不可变。</summary>
public sealed record LauncherSelfUpdateSnapshot
{
    public required LauncherSelfUpdateState State { get; init; }

    /// <summary>正在运行的版本（取自所在的 <c>app-&lt;版本&gt;</c> 目录名）；不适用时为 null。</summary>
    public string? RunningVersion { get; init; }

    /// <summary>网关有效版本（检查后可知）。</summary>
    public string? TargetVersion { get; init; }

    public LauncherDownloadProgress? Download { get; init; }

    /// <summary><see cref="LauncherSelfUpdateErrors"/> 中的错误码，或网关给出的错误码。</summary>
    public string? ErrorCode { get; init; }

    public string? Message { get; init; }

    /// <summary>
    /// 一律强制更新：已知有新版本、还没切换过去时为 true——<see cref="LauncherSelfUpdateState.UpdateRequired"/>、
    /// <see cref="LauncherSelfUpdateState.Downloading"/>、<see cref="LauncherSelfUpdateState.ReadyToRestart"/>，
    /// 以及准备新版本失败（<see cref="LauncherSelfUpdateState.Failed"/>，新版本仍然存在）。界面据此禁止登录和内容更新。
    /// </summary>
    public bool BlocksLogin => this.State is LauncherSelfUpdateState.UpdateRequired
        or LauncherSelfUpdateState.Downloading
        or LauncherSelfUpdateState.ReadyToRestart
        or LauncherSelfUpdateState.Failed;
}

public static class LauncherSelfUpdateErrors
{
    /// <summary>安装包大小或 sha256 不符、不是合法 zip、含越界条目或缺少启动器程序。</summary>
    public const string PackageInvalid = "package_invalid";

    /// <summary>网络错误，重试后仍失败。</summary>
    public const string DownloadFailed = "download_failed";

    /// <summary>解压、改名或写 <c>current.json</c> 时的本地文件错误。</summary>
    public const string InstallFailed = "install_failed";

    /// <summary>启动器配置签名无效。</summary>
    public const string InvalidSignature = "invalid_signature";

    /// <summary>启动器配置签名有效但内容不合法。</summary>
    public const string InvalidManifest = "invalid_manifest";

    /// <summary>意外错误。</summary>
    public const string UnexpectedError = "unexpected_error";

    /// <summary>申请安装包下载链接时网关的有效启动器版本已经变了：放弃这次准备，等下次检查取新版本。</summary>
    public const string VersionChanged = "version_changed";

    public const string PackageInvalidMessage = "启动器更新包校验失败，请稍后重试。";
    public const string DownloadFailedMessage = "启动器更新下载失败，请检查网络后重试。";
    public const string InstallFailedMessage = "启动器更新安装失败，请关闭占用启动器文件的程序后重试。";
    public const string InvalidSignatureMessage = "启动器更新配置的签名无效。";
    public const string InvalidManifestMessage = "启动器更新配置的内容不合法。";
    public const string UnexpectedErrorMessage = "启动器更新出现意外错误，请重试。";
    public const string VersionChangedMessage = "启动器有新版本，请稍候重新检查。";
    public const string TrustNotConfiguredMessage = "没有配置签名信任根，不能更新。";
}

/// <summary><see cref="LauncherSelfUpdater.ConfirmStartup"/> 的结果。</summary>
public enum LauncherStartupConfirmStatus
{
    /// <summary>不是经引导器运行的版本化启动器，什么也没做。</summary>
    NotApplicable,

    /// <summary><c>current.json</c> 指向的不是正在运行的版本（例如已经准备好了新版本），什么也没做。</summary>
    NotCurrent,

    /// <summary>已写入 <c>confirmed = true</c>、<c>attempts = 0</c>。</summary>
    Confirmed,

    /// <summary>写 <c>current.json</c> 失败；未做清理。下次启动由引导器继续计数。</summary>
    WriteFailed,
}

/// <param name="Status">确认结果。</param>
/// <param name="RemovedDirectories">清理掉的 <c>launcher/</c> 下的目录名。</param>
/// <param name="BootstrapperReplaced">游戏目录中的引导器被替换为当前版本附带的引导器。</param>
public sealed record LauncherStartupConfirmation(
    LauncherStartupConfirmStatus Status,
    IReadOnlyList<string> RemovedDirectories,
    bool BootstrapperReplaced);

/// <summary><see cref="LauncherSelfUpdater"/> 的配置。</summary>
public sealed record LauncherSelfUpdaterOptions
{
    /// <summary>正在运行的启动器所在目录；默认 <see cref="AppContext.BaseDirectory"/>。</summary>
    public string? AppDirectory { get; init; }

    /// <summary>为 true 时一律 <see cref="LauncherSelfUpdateState.NotApplicable"/>（例如预览模式）。</summary>
    public bool Disabled { get; init; }

    /// <summary>下载重试前的等待；元素个数就是重试次数。默认重试 3 次，退避 1s、2s、4s。</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

    /// <summary>响应体连续这么久读不到数据算一次网络错误。</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>进度最多多久汇报一次。</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>启动进程；返回 false 表示没能启动。默认 <see cref="Process.Start(ProcessStartInfo)"/>。测试可注入。</summary>
    public Func<ProcessStartInfo, bool>? ProcessStarter { get; init; }

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
