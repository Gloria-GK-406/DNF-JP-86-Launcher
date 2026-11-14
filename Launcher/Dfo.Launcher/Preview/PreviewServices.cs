using System.Net.Http;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Content;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Preview;

/// <summary>
/// <c>--preview[=scenario]</c>: runs the real UI against in-memory fakes and sample content, so the
/// layout can be reviewed without a server. Nothing is read from or written to disk, and no game starts.
/// Scenarios: <c>ready</c> (default), <c>update</c>, <c>downloading</c>, <c>offline</c>, <c>banner</c>,
/// <c>maintenance</c>, <c>pvf</c>, <c>repair</c>（没有版本信息，重建）, <c>largerepair</c>（重建后下载量超过上限，拒绝下载）,
/// <c>largeupdate</c>（版本更新下载量超过上限，拒绝下载）, <c>notgame</c>（不是游戏目录）.
/// </summary>
public sealed record PreviewOptions(string Scenario)
{
    public static IReadOnlyList<string> Scenarios { get; } =
        ["ready", "update", "downloading", "offline", "banner", "maintenance", "pvf", "repair", "largerepair", "largeupdate", "notgame"];

    private const string Prefix = "--preview";

    public static PreviewOptions? Parse(IEnumerable<string> arguments)
    {
        foreach (var argument in arguments)
        {
            if (string.Equals(argument, Prefix, StringComparison.OrdinalIgnoreCase))
            {
                return new("ready");
            }

            if (argument.StartsWith(Prefix + "=", StringComparison.OrdinalIgnoreCase))
            {
                return new(argument[(Prefix.Length + 1)..].Trim().ToLowerInvariant());
            }
        }

        return null;
    }
}

/// <summary>What the preview host registers: the shell and the content feed, both over the same fake gateway.</summary>
public sealed record PreviewEnvironment(LauncherShell Shell, ILauncherContentFeed Feed, IDisposable Resources);

public static class PreviewServices
{
    public static PreviewEnvironment Create(PreviewOptions options, string directory, ILauncherWindow window)
    {
        var scenario = options.Scenario;
        var gateway = new PreviewGateway(scenario);
        var cdn = new HttpClient();
        ISelfUpdates selfUpdates = scenario == "banner"
            ? new PreviewSelfUpdates()
            : new SelfUpdates(new LauncherSelfUpdater(
                gateway,
                UpdateTrust.NotConfigured,
                directory,
                cdn,
                new LauncherSelfUpdaterOptions { Disabled = true }));
        var shell = new LauncherShell(
            directory,
            new FixedConfigurationSource(),
            gateway,
            new PreviewContentUpdates(scenario),
            selfUpdates,
            new MemoryPreferencesStore(),
            new MemorySettingsStore(),
            new PreviewGameLauncher(),
            window,
            NullLauncherEventLog.Instance);
        return new PreviewEnvironment(shell, new GatewayContentFeed(gateway), new Resources(gateway, cdn));
    }

    private sealed class Resources(IDisposable gateway, IDisposable cdn) : IDisposable
    {
        public void Dispose()
        {
            gateway.Dispose();
            cdn.Dispose();
        }
    }

    private sealed class FixedConfigurationSource : ILauncherConfigurationSource
    {
        public LauncherConfiguration Read() => new(new Uri("http://127.0.0.1:8080/"));
    }

    /// <summary>网关的假实现：状态随场景变化，资讯与更新日志是标明【示例】的样例；离线场景一切请求都失败。</summary>
    private sealed class PreviewGateway(string scenario) : ILauncherGateway
    {
        private bool Online => scenario != "offline";

        public void Configure(Uri baseUrl)
        {
        }

        public async Task<GatewayResult<GatewayStatus>> GetStatusAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(600, cancellationToken);
            if (!this.Online)
            {
                return Offline<GatewayStatus>();
            }

            return new(scenario switch
            {
                "maintenance" => GatewayStatus.Maintenance(),
                "pvf" => GatewayStatus.Unavailable(UnavailableReasons.Pvf),
                _ => GatewayStatus.Ready(new ServerInfo
                {
                    Launch = GameLaunchKinds.A21,
                    Channel = new ChannelEndpoint("127.0.0.1", 7001),
                    Registration = true,
                }),
            });
        }

        public async Task<GatewayResult<IReadOnlyList<NoticeItem>>> GetNoticesAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(300, cancellationToken);
            return this.Online
                ? new(
                [
                    new NoticeItem { Id = 3, Title = "【示例】11/12 例行维护", Body = "10:00 – 12:00（JST），维护期间可预下载更新。", PublishedAt = new(2026, 11, 10, 9, 0, 0, TimeSpan.FromHours(9)) },
                    new NoticeItem { Id = 2, Title = "【示例】0.2.13 组队修正", Body = "循环任务队员绑定修复。", PublishedAt = new(2026, 11, 8, 9, 0, 0, TimeSpan.FromHours(9)) },
                    new NoticeItem { Id = 1, Title = "【示例】启动器支持自动更新与文件修复", Body = "启动器会自动更新。", PublishedAt = new(2026, 11, 6, 9, 0, 0, TimeSpan.FromHours(9)) },
                ])
                : Offline<IReadOnlyList<NoticeItem>>();
        }

        public async Task<GatewayResult<IReadOnlyList<EventItem>>> GetEventsAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(300, cancellationToken);
            return this.Online
                ? new(
                [
                    new EventItem { Id = 2, Name = "【示例】周末掉落双倍", Summary = "11/15 – 11/16 全地下城史诗掉率 ×2。", StartsAt = new(2026, 11, 15, 0, 0, 0, TimeSpan.FromHours(9)), EndsAt = new(2026, 11, 17, 0, 0, 0, TimeSpan.FromHours(9)), Carousel = true },
                    new EventItem { Id = 1, Name = "【示例】掉落活动按地下城配置", Summary = "部分地下城掉落倍率提高。", Carousel = true },
                ])
                : Offline<IReadOnlyList<EventItem>>();
        }

        public async Task<GatewayResult<ChangelogPage>> GetChangelogAsync(int page, int pageSize, CancellationToken cancellationToken)
        {
            await Task.Delay(300, cancellationToken);
            if (!this.Online)
            {
                return Offline<ChangelogPage>();
            }

            IReadOnlyList<ChangelogEntry> items =
            [
                new ChangelogEntry { Kind = ChangelogKinds.Content, Version = "0.2.13", AddedAt = new(2026, 11, 12, 10, 0, 0, TimeSpan.FromHours(9)), Notes = "【示例】\n新增\n- 掉落活动支持按地下城配置抽取倍率\n\n修复\n- 循环任务中队员无法绑定任务进度\n- 队长离开后队伍成员状态未刷新" },
                new ChangelogEntry { Kind = ChangelogKinds.Launcher, Version = "1.4.0", AddedAt = new(2026, 11, 10, 10, 0, 0, TimeSpan.FromHours(9)), Notes = "【示例】\n- 启动器自更新：后台下载，重启生效\n- 游戏内容增量更新与断点续传" },
                new ChangelogEntry { Kind = ChangelogKinds.Content, Version = "0.2.12", AddedAt = new(2026, 10, 28, 10, 0, 0, TimeSpan.FromHours(9)), Notes = "【示例】\n- 替换部分界面贴图" },
            ];
            return new(new ChangelogPage { Items = items, Page = page, PageSize = pageSize, Total = items.Count });
        }

        public Task<GatewayResult<string>> GetContentManifestJsonAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new GatewayResult<string>(null, ApiErrorCodes.NoVersion, "预览模式没有版本文件。"));

        public Task<GatewayResult<string>> GetLauncherManifestJsonAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new GatewayResult<string>(null, ApiErrorCodes.NoVersion, "预览模式没有启动器配置。"));

        public async Task<GatewayResult<RegisterResponse>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken)
        {
            await Task.Delay(500, cancellationToken);
            return loginId.Length < 4
                ? new(null, ApiErrorCodes.InvalidRequest, "请求字段无效。", new Dictionary<string, string> { ["loginId"] = "账号至少 4 个字符。" }, 400)
                : new(new RegisterResponse(loginId));
        }

        public async Task<GatewayResult<LoginResponse>> LoginAsync(string loginId, string password, CancellationToken cancellationToken)
        {
            await Task.Delay(500, cancellationToken);
            return password == "wrong"
                ? new(null, "invalid_credentials", "账号或密码错误。", null, 401)
                : new(new LoginResponse("100000", new string('0', 32), DateTimeOffset.UtcNow.AddMinutes(3), new ChannelEndpoint("127.0.0.1", 7001)));
        }

        /// <summary>预览不下载真实对象：按网关没有启用签发处理。</summary>
        public Task<GatewayResult<DownloadLinksResponse>> RequestDownloadLinksAsync(DownloadLinksRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new GatewayResult<DownloadLinksResponse>(null, ApiErrorCodes.DownloadSigningDisabled, "预览不签发下载链接。", null, 404));

        public Task<GatewayResult<LauncherDownloadResponse>> RequestLauncherDownloadAsync(LauncherDownloadRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new GatewayResult<LauncherDownloadResponse>(null, ApiErrorCodes.DownloadSigningDisabled, "预览不签发下载链接。", null, 404));

        public void Dispose()
        {
        }

        private static GatewayResult<T> Offline<T>()
            where T : class =>
            new(null, GatewayClientErrors.NetworkError, GatewayClientErrors.NetworkErrorMessage);
    }

    /// <summary>
    /// 内容更新的假实现：<c>update</c> 有更新，<c>downloading</c> 一打开就在下载，<c>repair</c> 需要修复，<c>offline</c> 检查失败，
    /// 其余已是最新。下载、扫描、安装按时间推进，暂停与继续可用。
    /// </summary>
    private sealed class PreviewContentUpdates(string scenario) : IContentUpdates
    {
        private const string Installed = "0.2.12";
        private const string Target = "0.2.13";
        private const long TotalBytes = 412_600_000;
        private const int TotalFiles = 37;

        private readonly object gate = new();
        private ContentStatus current = ContentStatus.Idle;
        private long downloaded = 152_700_000;
        private bool pauseRequested;
        private bool busy;

        public event Action<ContentStatus>? Changed;

        public ContentStatus Current
        {
            get
            {
                lock (this.gate)
                {
                    return this.current;
                }
            }
        }

        public async Task<ContentStatus> CheckAsync(CancellationToken cancellationToken)
        {
            this.Begin();
            try
            {
                this.Publish(new ContentStatus(ContentUpdaterState.Checking));
                await Task.Delay(800, cancellationToken);
                switch (scenario)
                {
                    case "offline":
                        return this.Publish(new ContentStatus(
                            ContentUpdaterState.GatewayError,
                            ErrorCode: GatewayClientErrors.NetworkError,
                            Message: GatewayClientErrors.NetworkErrorMessage));
                    case "update":
                        this.downloaded = 0;
                        return this.Publish(Available());
                    case "downloading":
                        _ = this.UpdateAsync(CancellationToken.None, alreadyBusy: true);
                        return this.Current;
                    case "largeupdate":
                        return this.Publish(new ContentStatus(
                            ContentUpdaterState.DownloadTooLarge,
                            "0.2.12",
                            Target,
                            3_500_000_000,
                            425,
                            Message: ContentUpdater.DownloadTooLargeMessage(ContentUpdater.DefaultDownloadLimitBytes)));
                    case "repair":
                    case "largerepair":
                        return this.Publish(new ContentStatus(
                            ContentUpdaterState.NeedsRepair,
                            TargetVersion: Target,
                            Message: ContentUpdateChecker.RepairMessage(RepairReason.MissingInstalled),
                            RepairReason: RepairReason.MissingInstalled));
                    case "notgame":
                        return this.Publish(new ContentStatus(ContentUpdaterState.NotGameDirectory, Message: ContentUpdateChecker.NotGameDirectoryMessage));
                    default:
                        return this.Publish(new ContentStatus(ContentUpdaterState.UpToDate, Target, Target));
                }
            }
            finally
            {
                if (scenario != "downloading")
                {
                    this.End();
                }
            }
        }

        public Task<ContentStatus> UpdateAsync(CancellationToken cancellationToken) => this.UpdateAsync(cancellationToken, alreadyBusy: false);

        public async Task<ContentStatus> RepairAsync(CancellationToken cancellationToken)
        {
            this.Begin();
            try
            {
                this.Publish(new ContentStatus(ContentUpdaterState.Checking));
                await Task.Delay(500, cancellationToken);
                const int files = 120;
                const long bytes = 3_200_000_000;
                for (var scanned = 0; scanned <= files; scanned += 8)
                {
                    var done = Math.Min(scanned, files);
                    this.Publish(new ContentStatus(
                        ContentUpdaterState.Scanning,
                        TargetVersion: Target,
                        Scan: new RepairScanProgress(done, files, bytes * done / files, bytes, done < files ? $"ImagePacks2/sprite_{done:000}.NPK" : null)));
                    await Task.Delay(250, cancellationToken);
                }
            }
            catch
            {
                this.End();
                throw;
            }

            if (scenario == "largerepair")
            {
                this.downloaded = 0;
                this.End();
                return this.Publish(new ContentStatus(
                    ContentUpdaterState.DownloadTooLarge,
                    TargetVersion: Target,
                    DownloadBytes: 1_850_000_000,
                    DownloadFiles: 96,
                    Message: ContentUpdater.DownloadTooLargeMessage(ContentUpdater.DefaultDownloadLimitBytes),
                    IsRepair: true));
            }

            this.downloaded = TotalBytes - 24_000_000;
            return await this.UpdateAsync(cancellationToken, alreadyBusy: true);
        }

        public void Pause()
        {
            lock (this.gate)
            {
                this.pauseRequested = this.current.State == ContentUpdaterState.Downloading;
            }
        }

        public void SetRateLimit(long bytesPerSecond)
        {
        }

        private static ContentStatus Available() =>
            new(ContentUpdaterState.UpdateAvailable, Installed, Target, TotalBytes, TotalFiles);

        private async Task<ContentStatus> UpdateAsync(CancellationToken cancellationToken, bool alreadyBusy)
        {
            if (!alreadyBusy)
            {
                this.Begin();
            }

            try
            {
                const double speed = 18_400_000;
                while (true)
                {
                    lock (this.gate)
                    {
                        if (this.pauseRequested)
                        {
                            this.pauseRequested = false;
                            return this.PublishLocked(this.Progress(ContentUpdaterState.Paused, 0));
                        }
                    }

                    this.Publish(this.Progress(ContentUpdaterState.Downloading, speed));
                    if (this.downloaded >= TotalBytes)
                    {
                        break;
                    }

                    await Task.Delay(500, cancellationToken);
                    this.downloaded = Math.Min(TotalBytes, this.downloaded + (long)(speed / 8));
                }

                this.Publish(new ContentStatus(ContentUpdaterState.Applying, Installed, Target, TotalBytes, TotalFiles));
                await Task.Delay(1500, cancellationToken);
                return this.Publish(new ContentStatus(ContentUpdaterState.UpToDate, Target, Target));
            }
            finally
            {
                this.End();
            }
        }

        private ContentStatus Progress(ContentUpdaterState state, double speed)
        {
            var remaining = speed > 0 ? TimeSpan.FromSeconds((TotalBytes - this.downloaded) / speed) : (TimeSpan?)null;
            var completed = (int)(TotalFiles * this.downloaded / TotalBytes);
            return new ContentStatus(
                state,
                Installed,
                Target,
                TotalBytes,
                TotalFiles,
                new DownloadProgress(TotalBytes, this.downloaded, speed, remaining, "ImagePacks2/sprite_character_swordman.NPK", completed, TotalFiles));
        }

        private void Begin()
        {
            lock (this.gate)
            {
                if (this.busy)
                {
                    throw new InvalidOperationException("正在执行其他更新操作。");
                }

                this.busy = true;
            }
        }

        private void End()
        {
            lock (this.gate)
            {
                this.busy = false;
            }
        }

        private ContentStatus Publish(ContentStatus status)
        {
            lock (this.gate)
            {
                return this.PublishLocked(status);
            }
        }

        private ContentStatus PublishLocked(ContentStatus status)
        {
            this.current = status;
            this.Changed?.Invoke(status);
            return status;
        }
    }

    /// <summary><c>banner</c> 场景的自更新：发现新版本、下载几秒后就绪，"立即重启"关闭预览窗口。</summary>
    private sealed class PreviewSelfUpdates : ISelfUpdates
    {
        private const string Running = "1.3.0";
        private const string Target = "1.4.0";
        private const long PackageBytes = 48_000_000;

        private LauncherSelfUpdateSnapshot current = new() { State = LauncherSelfUpdateState.Idle, RunningVersion = Running };

        public event Action<LauncherSelfUpdateSnapshot>? Changed;

        public LauncherSelfUpdateSnapshot Current => Volatile.Read(ref this.current);

        public async Task<LauncherSelfUpdateSnapshot> CheckAsync(CancellationToken cancellationToken)
        {
            this.Publish(this.Current with { State = LauncherSelfUpdateState.Checking });
            await Task.Delay(300, cancellationToken);
            return this.Publish(this.Current with { State = LauncherSelfUpdateState.UpdateRequired, TargetVersion = Target });
        }

        public async Task<LauncherSelfUpdateSnapshot> PrepareAsync(CancellationToken cancellationToken)
        {
            for (long done = 0; done < PackageBytes; done += PackageBytes / 10)
            {
                this.Publish(this.Current with
                {
                    State = LauncherSelfUpdateState.Downloading,
                    Download = new LauncherDownloadProgress(PackageBytes, done),
                });
                await Task.Delay(400, cancellationToken);
            }

            return this.Publish(this.Current with { State = LauncherSelfUpdateState.ReadyToRestart, Download = null });
        }

        public bool RestartIntoBootstrapper() => true;

        public LauncherStartupConfirmation ConfirmStartup() => new(LauncherStartupConfirmStatus.NotApplicable, [], false);

        private LauncherSelfUpdateSnapshot Publish(LauncherSelfUpdateSnapshot snapshot)
        {
            Volatile.Write(ref this.current, snapshot);
            this.Changed?.Invoke(snapshot);
            return snapshot;
        }
    }

    /// <summary>Pretends the game runs for five seconds.</summary>
    private sealed class PreviewGameLauncher : IGameLauncher
    {
        public GameLaunchResult Launch(string launch, LoginResponse login) => new(true, Exited: Task.Delay(5000));
    }

    private sealed class MemoryPreferencesStore : ILauncherPreferencesStore
    {
        private LauncherPreferences saved = LauncherPreferences.Empty;

        public ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.saved);

        public ValueTask SaveAsync(LauncherPreferences preferences, CancellationToken cancellationToken)
        {
            this.saved = preferences;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MemorySettingsStore : ILauncherSettingsStore
    {
        private LauncherSettings saved = new(AfterLaunchBehavior.KeepOpen);

        public ValueTask<LauncherSettings> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.saved);

        public ValueTask SaveAsync(LauncherSettings settings, CancellationToken cancellationToken)
        {
            this.saved = settings;
            return ValueTask.CompletedTask;
        }
    }
}
