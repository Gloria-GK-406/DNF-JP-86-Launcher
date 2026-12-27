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
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Tests.Shell;

/// <summary>Builds a <see cref="LauncherShell"/> over in-memory doubles that tests can inspect and steer.</summary>
internal sealed class ShellHarness
{
    /// <summary>A directory that exists and can be read, so the local startup check passes.</summary>
    public string GameDirectory { get; set; } = AppContext.BaseDirectory;

    public FakeConfigurationSource Configuration { get; } = new();

    public FakeGateway Gateway { get; } = new();

    public FakeContentUpdates Content { get; } = new();

    public FakeSelfUpdates SelfUpdates { get; } = new();

    public MemoryPreferencesStore Preferences { get; } = new();

    public MemorySettingsStore Settings { get; } = new();

    public FakeGameLauncher Game { get; } = new();

    public FakeWindow Window { get; } = new();

    public RecordingEventLog Log { get; } = new();

    public ManualTimeProvider Clock { get; } = new();

    public LauncherShell Create() => new(
        this.GameDirectory,
        this.Configuration,
        this.Gateway,
        this.Content,
        this.SelfUpdates,
        this.Preferences,
        this.Settings,
        this.Game,
        this.Window,
        this.Log,
        this.Clock);

    public static ServerInfo Server(string launch = GameLaunchKinds.A21, bool registration = true) => new()
    {
        Launch = launch,
        Channel = new ChannelEndpoint("127.0.0.1", 7001),
        Registration = registration,
    };

    public static LoginResponse ValidLogin() => new(
        "123456",
        new string('A', 32),
        DateTimeOffset.UtcNow.AddMinutes(3),
        new ChannelEndpoint("127.0.0.1", 7001));
}

internal sealed class FakeConfigurationSource : ILauncherConfigurationSource
{
    public static readonly Uri BaseUrl = new("https://gateway.example.test/");

    public string? Error { get; set; }

    public LauncherConfiguration Read() => this.Error is { } error
        ? throw new LauncherConfigurationException(error)
        : new LauncherConfiguration(BaseUrl);
}

/// <summary>Gateway double: every call answers from a settable result; calls are recorded.</summary>
internal sealed class FakeGateway : ILauncherGateway
{
    public List<Uri> Configured { get; } = [];

    public GatewayResult<GatewayStatus> Status { get; set; } = new(GatewayStatus.Ready(ShellHarness.Server()));

    public int StatusCalls { get; private set; }

    public GatewayResult<RegisterResponse>? Registration { get; set; }

    public GatewayResult<LoginResponse> Login { get; set; } = new(ShellHarness.ValidLogin());

    /// <summary>When set, login waits for this before answering.</summary>
    public TaskCompletionSource? LoginGate { get; set; }

    public List<(string LoginId, string Password)> Logins { get; } = [];

    public List<(string LoginId, string Password)> Registrations { get; } = [];

    public GatewayResult<IReadOnlyList<NoticeItem>> Notices { get; set; } = new([]);

    public GatewayResult<IReadOnlyList<EventItem>> Events { get; set; } = new([]);

    public GatewayResult<ChangelogPage> Changelog { get; set; } =
        new(new ChangelogPage { Items = [], Page = 1, PageSize = 50, Total = 0 });

    public List<(int Page, int PageSize)> ChangelogRequests { get; } = [];

    public static GatewayResult<T> Unreachable<T>()
        where T : class =>
        new(null, GatewayClientErrors.NetworkError, GatewayClientErrors.NetworkErrorMessage);

    public void Configure(Uri baseUrl) => this.Configured.Add(baseUrl);

    public Task<GatewayResult<GatewayStatus>> GetStatusAsync(CancellationToken cancellationToken)
    {
        this.StatusCalls++;
        return Task.FromResult(this.Status);
    }

    public Task<GatewayResult<IReadOnlyList<NoticeItem>>> GetNoticesAsync(CancellationToken cancellationToken) =>
        Task.FromResult(this.Notices);

    public Task<GatewayResult<IReadOnlyList<EventItem>>> GetEventsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(this.Events);

    public Task<GatewayResult<ChangelogPage>> GetChangelogAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        this.ChangelogRequests.Add((page, pageSize));
        return Task.FromResult(this.Changelog);
    }

    public Task<GatewayResult<string>> GetContentManifestJsonAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The shell never reads manifests itself.");

    public Task<GatewayResult<string>> GetLauncherManifestJsonAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The shell never reads manifests itself.");

    public GatewayResult<PasswordChanged> PasswordResult { get; set; } = new(new PasswordChanged());

    public PasswordChangeRequest? LastChange { get; private set; }

    public Task<GatewayResult<PasswordChanged>> ChangePasswordAsync(PasswordChangeRequest request, CancellationToken cancellationToken)
    {
        this.LastChange = request;
        return Task.FromResult(this.PasswordResult);
    }

    public Task<GatewayResult<RegisterResponse>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken)
    {
        this.Registrations.Add((loginId, password));
        return Task.FromResult(this.Registration ?? new GatewayResult<RegisterResponse>(new RegisterResponse(loginId)));
    }

    public async Task<GatewayResult<LoginResponse>> LoginAsync(string loginId, string password, CancellationToken cancellationToken)
    {
        this.Logins.Add((loginId, password));
        if (this.LoginGate is { } gate)
        {
            await gate.Task;
        }

        return this.Login;
    }

    public Task<GatewayResult<DownloadLinksResponse>> RequestDownloadLinksAsync(DownloadLinksRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new GatewayResult<DownloadLinksResponse>(null, ApiErrorCodes.DownloadSigningDisabled, "测试不签发。", null, 404));

    public Task<GatewayResult<LauncherDownloadResponse>> RequestLauncherDownloadAsync(LauncherDownloadRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new GatewayResult<LauncherDownloadResponse>(null, ApiErrorCodes.DownloadSigningDisabled, "测试不签发。", null, 404));

    public void Dispose() { }
}

/// <summary>Content update double: each operation answers with a settable status (or throws), and records the call.</summary>
internal sealed class FakeContentUpdates : IContentUpdates
{
    public ContentStatus CheckResult { get; set; } = new(ContentUpdaterState.UpToDate, "0.2.13", "0.2.13");

    public ContentStatus UpdateResult { get; set; } = new(ContentUpdaterState.UpToDate, "0.2.13", "0.2.13");

    public ContentStatus RepairResult { get; set; } = new(ContentUpdaterState.UpToDate, "0.2.13", "0.2.13");

    /// <summary>When set, <see cref="CheckAsync"/> throws it (e.g. an IO error while reading installed.json).</summary>
    public Exception? CheckException { get; set; }

    public List<string> Calls { get; } = [];

    public List<long> RateLimits { get; } = [];

    public int Pauses { get; private set; }

    public event Action<ContentStatus>? Changed;

    public ContentStatus Current { get; private set; } = ContentStatus.Idle;

    public Task<ContentStatus> CheckAsync(CancellationToken cancellationToken)
    {
        this.Calls.Add("check");
        if (this.CheckException is { } exception)
        {
            return Task.FromException<ContentStatus>(exception);
        }

        return Task.FromResult(this.Publish(this.CheckResult));
    }

    public Task<ContentStatus> UpdateAsync(CancellationToken cancellationToken)
    {
        this.Calls.Add("update");
        return Task.FromResult(this.Publish(this.UpdateResult));
    }

    public Task<ContentStatus> RepairAsync(CancellationToken cancellationToken)
    {
        this.Calls.Add("repair");
        return Task.FromResult(this.Publish(this.RepairResult));
    }

    public void Pause() => this.Pauses++;

    public void SetRateLimit(long bytesPerSecond) => this.RateLimits.Add(bytesPerSecond);

    /// <summary>Simulates the updater raising <see cref="Changed"/> on its own (e.g. download progress).</summary>
    public ContentStatus Publish(ContentStatus status)
    {
        this.Current = status;
        this.Changed?.Invoke(status);
        return status;
    }
}

internal sealed class FakeSelfUpdates : ISelfUpdates
{
    public LauncherSelfUpdateSnapshot CheckResult { get; set; } = new() { State = LauncherSelfUpdateState.NotApplicable };

    public LauncherSelfUpdateSnapshot PrepareResult { get; set; } =
        new() { State = LauncherSelfUpdateState.ReadyToRestart, RunningVersion = "1.0.0", TargetVersion = "1.1.0" };

    /// <summary>When set, <see cref="PrepareAsync"/> waits for it.</summary>
    public TaskCompletionSource? PrepareGate { get; set; }

    public bool RestartResult { get; set; } = true;

    public List<string> Calls { get; } = [];

    public event Action<LauncherSelfUpdateSnapshot>? Changed;

    public LauncherSelfUpdateSnapshot Current { get; private set; } = new() { State = LauncherSelfUpdateState.Idle };

    public Task<LauncherSelfUpdateSnapshot> CheckAsync(CancellationToken cancellationToken)
    {
        this.Calls.Add("check");
        return Task.FromResult(this.Publish(this.CheckResult));
    }

    public async Task<LauncherSelfUpdateSnapshot> PrepareAsync(CancellationToken cancellationToken)
    {
        this.Calls.Add("prepare");
        this.Publish(this.Current with { State = LauncherSelfUpdateState.Downloading, Download = new LauncherDownloadProgress(1000, 0) });
        if (this.PrepareGate is { } gate)
        {
            await gate.Task;
        }

        return this.Publish(this.PrepareResult);
    }

    public bool RestartIntoBootstrapper()
    {
        this.Calls.Add("restart");
        return this.RestartResult;
    }

    public LauncherStartupConfirmation ConfirmStartup()
    {
        this.Calls.Add("confirm");
        return new LauncherStartupConfirmation(LauncherStartupConfirmStatus.Confirmed, [], false);
    }

    public LauncherSelfUpdateSnapshot Publish(LauncherSelfUpdateSnapshot snapshot)
    {
        this.Current = snapshot;
        this.Changed?.Invoke(snapshot);
        return snapshot;
    }
}

internal sealed class MemoryPreferencesStore : ILauncherPreferencesStore
{
    public LauncherPreferences Loaded { get; set; } = LauncherPreferences.Empty;

    public List<LauncherPreferences> Saved { get; } = [];

    public ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken, bool ignoreReadErrors = true) => ValueTask.FromResult(this.Loaded);

    public ValueTask SaveAsync(LauncherPreferences preferences, CancellationToken cancellationToken)
    {
        this.Saved.Add(preferences);
        return ValueTask.CompletedTask;
    }
}

internal sealed class MemorySettingsStore : ILauncherSettingsStore
{
    public LauncherSettings Loaded { get; set; } = LauncherSettings.Default;

    public List<LauncherSettings> Saved { get; } = [];

    public ValueTask<LauncherSettings> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.Loaded);

    public ValueTask SaveAsync(LauncherSettings settings, CancellationToken cancellationToken)
    {
        this.Saved.Add(settings);
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeGameLauncher : IGameLauncher
{
    public GameLaunchResult Result { get; set; } = new(true, Exited: new TaskCompletionSource().Task);

    public List<(string Launch, LoginResponse Login)> Launched { get; } = [];

    public GameLaunchResult Launch(string launch, LoginResponse login)
    {
        this.Launched.Add((launch, login));
        return this.Result;
    }
}

internal sealed class FakeWindow : ILauncherWindow
{
    public int Minimized { get; private set; }

    public int Restored { get; private set; }

    public int Closed { get; private set; }

    public List<string> OpenedFolders { get; } = [];

    public void Minimize() => this.Minimized++;

    public void Restore() => this.Restored++;

    public void Close() => this.Closed++;

    public void OpenFolder(string path) => this.OpenedFolders.Add(path);
}

internal sealed class RecordingEventLog : ILauncherEventLog
{
    public List<string> Events { get; } = [];

    public void Write(string eventCode)
    {
        lock (this.Events)
        {
            this.Events.Add(eventCode);
        }
    }
}

/// <summary>A clock whose timers only fire when the test says so.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly List<ManualTimer> timers = [];

    public IReadOnlyList<TimeSpan> Periods => this.timers.Select(timer => timer.Period).ToList();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state, period);
        this.timers.Add(timer);
        return timer;
    }

    public void FireAll()
    {
        foreach (var timer in this.timers.Where(timer => !timer.Disposed).ToList())
        {
            timer.Fire();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan period) : ITimer
    {
        public TimeSpan Period { get; } = period;

        public bool Disposed { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => this.Disposed = true;

        public ValueTask DisposeAsync()
        {
            this.Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class FixedContentFeed : ILauncherContentFeed
{
    public IReadOnlyList<NewsItem>? News { get; set; } = [];

    public IReadOnlyList<ChangelogItem>? Changelog { get; set; } = [];

    public int NewsRequests { get; private set; }

    public int ChangelogRequests { get; private set; }

    public Task<IReadOnlyList<NewsItem>?> GetNewsAsync(CancellationToken cancellationToken)
    {
        this.NewsRequests++;
        return Task.FromResult(this.News);
    }

    public Task<IReadOnlyList<ChangelogItem>?> GetChangelogAsync(CancellationToken cancellationToken)
    {
        this.ChangelogRequests++;
        return Task.FromResult(this.Changelog);
    }
}
