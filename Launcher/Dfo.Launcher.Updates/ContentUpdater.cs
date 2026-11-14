using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Updates;

/// <summary><see cref="ContentUpdater"/> 的状态（设计稿第 9 节"状态与主按钮对应"的内容更新部分）。</summary>
public enum ContentUpdaterState
{
    Idle,
    Checking,
    UpToDate,

    /// <summary>附 <see cref="ContentUpdaterSnapshot.Plan"/>。</summary>
    UpdateAvailable,

    /// <summary>
    /// 版本更新或修复要下载的量超过 <see cref="ContentUpdater.DownloadLimitBytes"/>：不下载，让玩家去网盘下完整客户端。
    /// 附 <see cref="ContentUpdaterSnapshot.Plan"/> 只为显示下载量（<see cref="ContentUpdatePlan.IsRepair"/> 区分两者），
    /// <see cref="ContentUpdater.UpdateAsync"/> 不接受它。
    /// </summary>
    DownloadTooLarge,

    /// <summary>没有可用的版本信息，需要重建（<see cref="ContentUpdater.RepairAsync"/>），原因见 <see cref="ContentUpdaterSnapshot.RepairReason"/>。</summary>
    NeedsRepair,

    /// <summary>没有版本信息，目录也不像游戏客户端：不提供重建，不能开始游戏。</summary>
    NotGameDirectory,

    /// <summary>附 <see cref="ContentUpdaterSnapshot.Download"/>。</summary>
    Downloading,

    /// <summary>附 <see cref="ContentUpdaterSnapshot.Download"/> 与 <see cref="ContentUpdaterSnapshot.Plan"/>；<see cref="ContentUpdater.UpdateAsync"/> 继续。</summary>
    Paused,

    Applying,

    /// <summary>"检查并修复"的全量哈希扫描，附 <see cref="ContentUpdaterSnapshot.Scan"/>。</summary>
    Scanning,

    /// <summary>附错误码与消息；<see cref="ContentUpdaterSnapshot.CanRetry"/> 为 true 时可直接再调 <see cref="ContentUpdater.UpdateAsync"/>，否则重新检查。</summary>
    Failed,

    TrustNotConfigured,
    NoRemoteVersion,
    InvalidManifest,
    GatewayError,
}

/// <summary><see cref="ContentUpdater"/> 某一时刻的状态，不可变。</summary>
public sealed record ContentUpdaterSnapshot
{
    public required ContentUpdaterState State { get; init; }

    /// <summary>当前的更新或修复计划：<see cref="ContentUpdaterState.UpdateAvailable"/> 以及下载、暂停、应用中；可重试的失败也保留。</summary>
    public ContentUpdatePlan? Plan { get; init; }

    public DownloadProgress? Download { get; init; }

    public RepairScanProgress? Scan { get; init; }

    /// <summary>错误码：<see cref="DownloadErrors"/>、<see cref="ApplyErrors"/>、<see cref="ContentUpdaterErrors"/>，或检查更新给出的网关、版本文件错误码。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>给界面的简短中文消息。</summary>
    public string? Message { get; init; }

    /// <summary><see cref="ContentUpdaterState.Failed"/> 时：可以直接再调 <see cref="ContentUpdater.UpdateAsync"/>。</summary>
    public bool CanRetry { get; init; }

    /// <summary>本地已安装版本（检查后可知）。</summary>
    public string? InstalledVersion { get; init; }

    /// <summary>网关有效版本（检查后可知）。</summary>
    public string? TargetVersion { get; init; }

    /// <summary><see cref="ContentUpdaterState.NeedsRepair"/> 时的原因。</summary>
    public RepairReason? RepairReason { get; init; }

    /// <summary>只有 <see cref="ContentUpdaterState.UpToDate"/> 时才能开始游戏。</summary>
    public bool CanStartGame => this.State == ContentUpdaterState.UpToDate;
}

public static class ContentUpdaterErrors
{
    /// <summary>应用后重新检查，目标版本仍有差异。</summary>
    public const string UpdateIncomplete = "update_incomplete";

    /// <summary>读写本地文件等意外错误。</summary>
    public const string UnexpectedError = "unexpected_error";
}

/// <summary>
/// 内容更新编排（RQ-034、RQ-035、RQ-037，设计稿第 6.5–6.7、9 节）：给界面用的状态机，串起检查更新、下载、应用与"检查并修复"。
/// <list type="bullet">
/// <item>同一时间只执行一个操作；正在执行时再调 <see cref="CheckAsync"/>、<see cref="UpdateAsync"/>、<see cref="RepairAsync"/> 抛
/// <see cref="InvalidOperationException"/>。<see cref="Pause"/>、<see cref="SetRateLimit"/> 随时可调。</item>
/// <item>失败表示为状态（<see cref="ContentUpdaterState.Failed"/> 等），方法正常返回最终快照；只有调用者取消时抛
/// <see cref="OperationCanceledException"/>，此时有计划就停在 <see cref="ContentUpdaterState.Paused"/>，否则回到 <see cref="ContentUpdaterState.Idle"/>。</item>
/// <item><see cref="Changed"/> 在内部锁内同步触发，保证事件顺序与状态顺序一致：处理程序要尽快返回，不要同步等待其他线程
/// （例如 <c>Dispatcher.Invoke</c>），转到界面线程请用异步投递。</item>
/// </list>
/// </summary>
public sealed class ContentUpdater
{
    private static readonly TimeSpan ScanReportInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>下载量上限的默认值：500 MiB（大小一律按 1024 进制）。</summary>
    public const long DefaultDownloadLimitBytes = 500L << 20;

    private readonly string gameDirectory;
    private readonly ContentUpdateChecker checker;
    private readonly ObjectDownloader downloader;
    private readonly ContentApplier applier;
    private readonly ContentRepairPlanner planner;
    private readonly TimeProvider timeProvider;
    private readonly object gate = new();
    private ContentUpdaterSnapshot current = new() { State = ContentUpdaterState.Idle };
    private bool busy;
    private long operation;
    private ContentUpdatePlan? activePlan;
    private long? lastScanReport;
    private readonly Func<ContentUpdatePlan, IObjectLinkSource>? links;

    public ContentUpdater(
        string gameDirectory,
        ContentUpdateChecker checker,
        ObjectDownloader downloader,
        ContentApplier applier,
        ContentRepairPlanner? planner = null,
        TimeProvider? timeProvider = null,
        long downloadLimitBytes = DefaultDownloadLimitBytes,
        Func<ContentUpdatePlan, IObjectLinkSource>? links = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(downloadLimitBytes);
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        ArgumentNullException.ThrowIfNull(checker);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(applier);
        this.gameDirectory = gameDirectory;
        this.checker = checker;
        this.downloader = downloader;
        this.applier = applier;
        this.planner = planner ?? new ContentRepairPlanner();
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.DownloadLimitBytes = downloadLimitBytes;
        this.links = links;
    }

    /// <summary>按默认组件组装：默认进程探测、默认下载配置。</summary>
    public ContentUpdater(
        string gameDirectory,
        IGatewayClient gateway,
        UpdateTrust trust,
        HttpClient cdn,
        ObjectDownloaderOptions? downloaderOptions = null)
        : this(
            gameDirectory,
            new ContentUpdateChecker(gateway, trust),
            new ObjectDownloader(cdn, downloaderOptions),
            new ContentApplier(new GameProcessProbe()),
            links: plan => new GatewayObjectLinks(gateway, plan.TargetVersion, plan.Downloads))
    {
    }

    /// <summary>状态变化（含下载、扫描进度）时触发，参数是新快照。</summary>
    public event EventHandler<ContentUpdaterSnapshot>? Changed;

    public ContentUpdaterSnapshot Current
    {
        get
        {
            lock (this.gate)
            {
                return this.current;
            }
        }
    }

    public bool CanStartGame => this.Current.CanStartGame;

    /// <summary>
    /// 版本更新或修复要下载的字节数超过它时拒绝下载（<see cref="ContentUpdaterState.DownloadTooLarge"/>）：
    /// 差异这么大应从网盘下载完整客户端，也免得耗光对象存储的流量额度。已开始的计划（暂停、可重试的失败）不再判断。
    /// </summary>
    public long DownloadLimitBytes { get; }

    /// <summary><see cref="ContentUpdaterState.DownloadTooLarge"/> 的消息，接在"N 个文件需要更新，"或"N 个文件缺失或不一致，"之后。</summary>
    public static string DownloadTooLargeMessage(long limitBytes) =>
        $"超过 {limitBytes >> 20} MB，启动器不提供下载，请从网盘下载完整客户端。";

    public long RateLimit => this.downloader.RateLimit;

    /// <summary>下载限速，字节/秒，0 表示不限；下载中即时生效。</summary>
    public void SetRateLimit(long bytesPerSecond) => this.downloader.SetRateLimit(bytesPerSecond);

    /// <summary>暂停下载；只在 <see cref="ContentUpdaterState.Downloading"/> 时有效，<see cref="UpdateAsync"/> 随后以 <see cref="ContentUpdaterState.Paused"/> 返回。</summary>
    public void Pause() => this.downloader.Pause();

    /// <summary>
    /// 检查更新。任何空闲状态都可以调用，<see cref="DownloadErrors.ObjectMissing"/> 之后也靠它恢复。
    /// 有更新但下载量超过 <see cref="DownloadLimitBytes"/> 时停在 <see cref="ContentUpdaterState.DownloadTooLarge"/>。
    /// </summary>
    public Task<ContentUpdaterSnapshot> CheckAsync(CancellationToken cancellationToken) =>
        this.RunAsync(_ => null, () => this.CheckCoreAsync(cancellationToken));

    /// <summary>
    /// 从 <see cref="ContentUpdaterState.UpdateAvailable"/>、<see cref="ContentUpdaterState.Paused"/> 或可重试的
    /// <see cref="ContentUpdaterState.Failed"/> 开始：下载、应用，然后重新检查一次，正常结束于 <see cref="ContentUpdaterState.UpToDate"/>。
    /// </summary>
    public Task<ContentUpdaterSnapshot> UpdateAsync(CancellationToken cancellationToken)
    {
        ContentUpdatePlan? plan = null;
        return this.RunAsync(
            snapshot =>
            {
                var resumable = snapshot.State is ContentUpdaterState.UpdateAvailable or ContentUpdaterState.Paused
                    || (snapshot.State == ContentUpdaterState.Failed && snapshot.CanRetry);
                plan = resumable ? snapshot.Plan : null;
                return plan is null ? $"当前状态（{snapshot.State}）不能开始更新。" : null;
            },
            () => this.UpdateCoreAsync(plan!, cancellationToken));
    }

    /// <summary>
    /// "检查并修复"（没有可用版本信息时即"重建版本信息"）：取目标版本文件，全量扫描本地文件，然后下载、应用，再重新检查。
    /// 任何空闲状态都可以调用。需要重建时使用哈希缓存，中断后再来不必重算没变的文件；
    /// 下载量超过 <see cref="DownloadLimitBytes"/> 时不下载，停在 <see cref="ContentUpdaterState.DownloadTooLarge"/>。
    /// 目录不像游戏客户端时不扫描，返回 <see cref="ContentUpdaterState.NotGameDirectory"/>。
    /// </summary>
    public Task<ContentUpdaterSnapshot> RepairAsync(CancellationToken cancellationToken) =>
        this.RunAsync(_ => null, () => this.RepairCoreAsync(cancellationToken));

    private async Task<ContentUpdaterSnapshot> RunAsync(
        Func<ContentUpdaterSnapshot, string?> precondition,
        Func<Task<ContentUpdaterSnapshot>> body)
    {
        lock (this.gate)
        {
            if (this.busy)
            {
                throw new InvalidOperationException("正在执行其他更新操作。");
            }

            if (precondition(this.current) is { } error)
            {
                throw new InvalidOperationException(error);
            }

            this.busy = true;
            this.operation++;
            this.activePlan = null;
        }

        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (this.gate)
            {
                this.PublishLocked(this.activePlan is { } plan
                    ? this.current with
                    {
                        State = ContentUpdaterState.Paused,
                        Plan = plan,
                        Scan = null,
                        ErrorCode = null,
                        Message = null,
                    }
                    : new ContentUpdaterSnapshot { State = ContentUpdaterState.Idle });
            }

            throw;
        }
        catch (Exception exception)
        {
            lock (this.gate)
            {
                // 下载或应用中的意外错误（如磁盘写满）：保留计划，修好后可直接重试；installed.json 未提交，重试是安全的。
                var plan = this.activePlan;
                var failed = new ContentUpdaterSnapshot
                {
                    State = ContentUpdaterState.Failed,
                    Plan = plan,
                    ErrorCode = ContentUpdaterErrors.UnexpectedError,
                    Message = "更新出错：" + exception.Message,
                    CanRetry = plan is not null,
                    InstalledVersion = this.current.InstalledVersion,
                    TargetVersion = this.current.TargetVersion,
                };
                this.PublishLocked(failed);
                return failed;
            }
        }
        finally
        {
            lock (this.gate)
            {
                this.busy = false;
                this.activePlan = null;
            }
        }
    }

    private async Task<ContentUpdaterSnapshot> CheckCoreAsync(CancellationToken cancellationToken)
    {
        this.Publish(new ContentUpdaterSnapshot { State = ContentUpdaterState.Checking });
        var result = await this.checker.CheckAsync(this.gameDirectory, cancellationToken).ConfigureAwait(false);
        var snapshot = FromCheck(result);
        if (snapshot is { State: ContentUpdaterState.UpdateAvailable, Plan: { } plan } && plan.TotalDownloadBytes > this.DownloadLimitBytes)
        {
            snapshot = snapshot with
            {
                State = ContentUpdaterState.DownloadTooLarge,
                Message = DownloadTooLargeMessage(this.DownloadLimitBytes),
            };
        }

        return this.Publish(snapshot);
    }

    private async Task<ContentUpdaterSnapshot> RepairCoreAsync(CancellationToken cancellationToken)
    {
        this.Publish(new ContentUpdaterSnapshot { State = ContentUpdaterState.Checking });
        var check = await this.checker.CheckAsync(this.gameDirectory, cancellationToken).ConfigureAwait(false);
        if (check.Target is null)
        {
            return this.Publish(FromCheck(check));
        }

        long operationId;
        lock (this.gate)
        {
            operationId = this.operation;
            this.lastScanReport = null;
            this.PublishLocked(new ContentUpdaterSnapshot
            {
                State = ContentUpdaterState.Scanning,
                InstalledVersion = check.Installed?.Version,
                TargetVersion = check.Target.Version,
            });
        }

        // 只有重建（没有可用的版本信息）时用哈希缓存；有版本信息时的修复总是重新计算，才能发现被改动的文件。
        var cache = check.Status == ContentCheckStatus.NeedsRepair ? RepairHashCache.Load(this.gameDirectory) : null;
        var plan = await this.planner.PlanAsync(
            this.gameDirectory,
            check.Target,
            check.Installed?.Manifest,
            [.. check.Pending.Select(record => record.Manifest)],
            cache,
            new SyncProgress<RepairScanProgress>(progress => this.ReportScan(operationId, progress)),
            cancellationToken).ConfigureAwait(false);
        if (plan.TotalDownloadBytes > this.DownloadLimitBytes)
        {
            return this.Publish(new ContentUpdaterSnapshot
            {
                State = ContentUpdaterState.DownloadTooLarge,
                Plan = plan,
                Message = DownloadTooLargeMessage(this.DownloadLimitBytes),
                InstalledVersion = check.Installed?.Version,
                TargetVersion = check.Target.Version,
            });
        }

        return await this.UpdateCoreAsync(plan, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ContentUpdaterSnapshot> UpdateCoreAsync(ContentUpdatePlan plan, CancellationToken cancellationToken)
    {
        long operationId;
        lock (this.gate)
        {
            this.activePlan = plan;
            operationId = this.operation;
        }

        var versions = (Installed: plan.InstalledVersion, Target: plan.TargetVersion);
        if (plan.Downloads.Count > 0)
        {
            this.Publish(new ContentUpdaterSnapshot
            {
                State = ContentUpdaterState.Downloading,
                Plan = plan,
                InstalledVersion = versions.Installed,
                TargetVersion = versions.Target,
            });
            var download = await this.downloader.RunAsync(
                this.gameDirectory,
                plan.Downloads,
                this.links?.Invoke(plan),
                new SyncProgress<DownloadProgress>(progress => this.ReportDownload(operationId, progress)),
                cancellationToken).ConfigureAwait(false);
            switch (download.Outcome)
            {
                case DownloadOutcome.Paused:
                    return this.Publish(new ContentUpdaterSnapshot
                    {
                        State = ContentUpdaterState.Paused,
                        Plan = plan,
                        Download = download.Progress,
                        InstalledVersion = versions.Installed,
                        TargetVersion = versions.Target,
                    });
                case DownloadOutcome.Failed:
                    // object_missing：CDN 上的文件已变化，这份计划不能再用，必须重新检查。额度用完时重试也没用。
                    var retry = download.ErrorCode is not (DownloadErrors.ObjectMissing or DownloadErrors.QuotaExceeded);
                    return this.Publish(new ContentUpdaterSnapshot
                    {
                        State = ContentUpdaterState.Failed,
                        Plan = retry ? plan : null,
                        Download = download.Progress,
                        ErrorCode = download.ErrorCode,
                        Message = download.Message,
                        CanRetry = retry,
                        InstalledVersion = versions.Installed,
                        TargetVersion = versions.Target,
                    });
            }
        }

        this.Publish(new ContentUpdaterSnapshot
        {
            State = ContentUpdaterState.Applying,
            Plan = plan,
            InstalledVersion = versions.Installed,
            TargetVersion = versions.Target,
        });
        var apply = await Task.Run(
            () => this.applier.ApplyAsync(this.gameDirectory, plan, progress: null, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (apply.Outcome != ApplyOutcome.Applied)
        {
            return this.Publish(new ContentUpdaterSnapshot
            {
                State = ContentUpdaterState.Failed,
                Plan = plan,
                ErrorCode = apply.ErrorCode,
                Message = apply.Message,
                CanRetry = true,
                InstalledVersion = versions.Installed,
                TargetVersion = versions.Target,
            });
        }

        lock (this.gate)
        {
            // 已提交：之后再取消不应回到"暂停"。
            this.activePlan = null;
        }

        // installed.json 已提交，重建用的哈希缓存不再需要；平时不留缓存，也就不会有过期的缓存。
        RepairHashCache.Delete(this.gameDirectory);

        var check = await this.CheckCoreAsync(cancellationToken).ConfigureAwait(false);
        if (check.State is ContentUpdaterState.UpdateAvailable or ContentUpdaterState.DownloadTooLarge
            && check.TargetVersion == plan.TargetVersion)
        {
            return this.Publish(check with
            {
                State = ContentUpdaterState.Failed,
                Plan = null,
                ErrorCode = ContentUpdaterErrors.UpdateIncomplete,
                Message = "更新后校验未通过，请执行检查并修复",
                CanRetry = false,
            });
        }

        return check;
    }

    private static ContentUpdaterSnapshot FromCheck(ContentCheckResult result)
    {
        var state = result.Status switch
        {
            ContentCheckStatus.TrustNotConfigured => ContentUpdaterState.TrustNotConfigured,
            ContentCheckStatus.GatewayError => ContentUpdaterState.GatewayError,
            ContentCheckStatus.NoRemoteVersion => ContentUpdaterState.NoRemoteVersion,
            ContentCheckStatus.InvalidManifest => ContentUpdaterState.InvalidManifest,
            ContentCheckStatus.NeedsRepair => ContentUpdaterState.NeedsRepair,
            ContentCheckStatus.NotGameDirectory => ContentUpdaterState.NotGameDirectory,
            ContentCheckStatus.UpToDate => ContentUpdaterState.UpToDate,
            ContentCheckStatus.UpdateAvailable => ContentUpdaterState.UpdateAvailable,
            _ => throw new ArgumentOutOfRangeException(nameof(result), result.Status, "未知的检查结果。"),
        };
        return new ContentUpdaterSnapshot
        {
            State = state,
            Plan = result.Plan,
            ErrorCode = result.ErrorCode,
            Message = result.Message,
            InstalledVersion = result.Installed?.Version,
            TargetVersion = result.Target?.Version,
            RepairReason = result.RepairReason,
        };
    }

    private void ReportDownload(long operationId, DownloadProgress progress)
    {
        lock (this.gate)
        {
            if (this.operation == operationId && this.busy && this.current.State == ContentUpdaterState.Downloading)
            {
                this.PublishLocked(this.current with { Download = progress });
            }
        }
    }

    /// <summary>扫描进度按 250ms 节流（文件很多时每个文件都会汇报一次）；扫描结束的那一次总是发出。</summary>
    private void ReportScan(long operationId, RepairScanProgress progress)
    {
        lock (this.gate)
        {
            if (this.operation != operationId || !this.busy || this.current.State != ContentUpdaterState.Scanning)
            {
                return;
            }

            var now = this.timeProvider.GetTimestamp();
            if (progress.CurrentPath is not null
                && this.current.Scan is not null
                && this.lastScanReport is { } last
                && this.timeProvider.GetElapsedTime(last, now) < ScanReportInterval)
            {
                return;
            }

            this.lastScanReport = now;
            this.PublishLocked(this.current with { Scan = progress });
        }
    }

    private ContentUpdaterSnapshot Publish(ContentUpdaterSnapshot snapshot)
    {
        lock (this.gate)
        {
            this.PublishLocked(snapshot);
            return snapshot;
        }
    }

    private void PublishLocked(ContentUpdaterSnapshot snapshot)
    {
        this.current = snapshot;
        this.Changed?.Invoke(this, snapshot);
    }

    /// <summary>同步转发的 <see cref="IProgress{T}"/>：不捕获同步上下文，由本类自己保证顺序与线程安全。</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
