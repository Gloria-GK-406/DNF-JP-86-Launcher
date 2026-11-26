using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Updates;

/// <summary>
/// 启动器自更新（RQ-038）在界面层的接口；真实实现是 <see cref="SelfUpdates"/>（包装 <see cref="LauncherSelfUpdater"/>）。
/// </summary>
public interface ISelfUpdates
{
    /// <summary>状态变化；可能在任意线程、在实现的内部锁内同步触发，处理程序只能记录状态并异步投递。</summary>
    event Action<LauncherSelfUpdateSnapshot>? Changed;

    LauncherSelfUpdateSnapshot Current { get; }

    Task<LauncherSelfUpdateSnapshot> CheckAsync(CancellationToken cancellationToken);

    Task<LauncherSelfUpdateSnapshot> PrepareAsync(CancellationToken cancellationToken);

    /// <summary>启动引导器；返回 false 表示没能启动（界面提示手动重新打开）。</summary>
    bool RestartIntoBootstrapper();

    LauncherStartupConfirmation ConfirmStartup();
}

public sealed class SelfUpdates : ISelfUpdates
{
    private readonly LauncherSelfUpdater updater;

    public SelfUpdates(LauncherSelfUpdater updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        this.updater = updater;
        this.updater.Changed += snapshot => this.Changed?.Invoke(snapshot);
    }

    public event Action<LauncherSelfUpdateSnapshot>? Changed;

    public LauncherSelfUpdateSnapshot Current => this.updater.Snapshot;

    public Task<LauncherSelfUpdateSnapshot> CheckAsync(CancellationToken cancellationToken) =>
        this.updater.CheckAsync(cancellationToken);

    /// <summary>下载进度已经写进快照（<see cref="LauncherSelfUpdateSnapshot.Download"/>）并经 <see cref="Changed"/> 发出。</summary>
    public Task<LauncherSelfUpdateSnapshot> PrepareAsync(CancellationToken cancellationToken) =>
        this.updater.PrepareAsync(progress: null, cancellationToken);

    public bool RestartIntoBootstrapper() => this.updater.RestartIntoBootstrapper();

    public LauncherStartupConfirmation ConfirmStartup() => this.updater.ConfirmStartup();
}
