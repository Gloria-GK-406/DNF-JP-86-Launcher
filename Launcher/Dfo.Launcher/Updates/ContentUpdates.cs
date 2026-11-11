using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Updates;

/// <summary>
/// 界面看到的内容更新状态：<see cref="ContentUpdaterSnapshot"/> 去掉界面用不到的计划细节后的样子，
/// 预览与测试的假服务可以直接构造。
/// </summary>
/// <param name="DownloadBytes">更新计划需下载的字节数（有计划时）。</param>
/// <param name="DownloadFiles">更新计划需下载的文件数（有计划时）。</param>
/// <param name="RepairReason"><see cref="ContentUpdaterState.NeedsRepair"/> 时的原因。</param>
/// <param name="RequiresConfirmation">修复扫描后下载量超过阈值，等玩家确认才下载。</param>
public sealed record ContentStatus(
    ContentUpdaterState State,
    string? InstalledVersion = null,
    string? TargetVersion = null,
    long DownloadBytes = 0,
    int DownloadFiles = 0,
    DownloadProgress? Download = null,
    RepairScanProgress? Scan = null,
    string? ErrorCode = null,
    string? Message = null,
    bool CanRetry = false,
    RepairReason? RepairReason = null,
    bool RequiresConfirmation = false)
{
    public static ContentStatus Idle { get; } = new(ContentUpdaterState.Idle);

    /// <summary>只有 <see cref="ContentUpdaterState.UpToDate"/> 才能开始游戏（与 <see cref="ContentUpdaterSnapshot.CanStartGame"/> 相同）。</summary>
    public bool CanStartGame => this.State == ContentUpdaterState.UpToDate;

    /// <summary>正在执行检查、扫描、下载或应用，不能再发起其他内容操作。</summary>
    public bool IsBusy => this.State is ContentUpdaterState.Checking
        or ContentUpdaterState.Scanning
        or ContentUpdaterState.Downloading
        or ContentUpdaterState.Applying;

    public static ContentStatus From(ContentUpdaterSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new ContentStatus(
            snapshot.State,
            snapshot.InstalledVersion,
            snapshot.TargetVersion,
            snapshot.Plan?.TotalDownloadBytes ?? 0,
            snapshot.Plan?.Downloads.Count ?? 0,
            snapshot.Download,
            snapshot.Scan,
            snapshot.ErrorCode,
            snapshot.Message,
            snapshot.CanRetry,
            snapshot.RepairReason,
            snapshot.RequiresConfirmation);
    }
}

/// <summary>
/// 内容更新（RQ-034、RQ-037）在界面层的接口；真实实现是 <see cref="ContentUpdates"/>（包装 <see cref="ContentUpdater"/>）。
/// 方法的语义与 <see cref="ContentUpdater"/> 相同：失败表示为状态，忙时再调抛 <see cref="InvalidOperationException"/>。
/// </summary>
public interface IContentUpdates
{
    /// <summary>状态变化；可能在任意线程、在实现的内部锁内同步触发，处理程序只能记录状态并异步投递。</summary>
    event Action<ContentStatus>? Changed;

    ContentStatus Current { get; }

    Task<ContentStatus> CheckAsync(CancellationToken cancellationToken);

    Task<ContentStatus> UpdateAsync(CancellationToken cancellationToken);

    Task<ContentStatus> RepairAsync(CancellationToken cancellationToken);

    void Pause();

    /// <summary>字节/秒，0 表示不限。</summary>
    void SetRateLimit(long bytesPerSecond);
}

public sealed class ContentUpdates : IContentUpdates
{
    private readonly ContentUpdater updater;

    public ContentUpdates(ContentUpdater updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        this.updater = updater;
        this.updater.Changed += (_, snapshot) => this.Changed?.Invoke(ContentStatus.From(snapshot));
    }

    public event Action<ContentStatus>? Changed;

    public ContentStatus Current => ContentStatus.From(this.updater.Current);

    public async Task<ContentStatus> CheckAsync(CancellationToken cancellationToken) =>
        ContentStatus.From(await this.updater.CheckAsync(cancellationToken).ConfigureAwait(false));

    public async Task<ContentStatus> UpdateAsync(CancellationToken cancellationToken) =>
        ContentStatus.From(await this.updater.UpdateAsync(cancellationToken).ConfigureAwait(false));

    public async Task<ContentStatus> RepairAsync(CancellationToken cancellationToken) =>
        ContentStatus.From(await this.updater.RepairAsync(cancellationToken).ConfigureAwait(false));

    public void Pause() => this.updater.Pause();

    public void SetRateLimit(long bytesPerSecond) => this.updater.SetRateLimit(bytesPerSecond);
}
