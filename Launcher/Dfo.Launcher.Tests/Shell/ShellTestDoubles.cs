using Dfo.Launcher.Api;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Content;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;

namespace Dfo.Launcher.Tests.Shell;

/// <summary>Builds a <see cref="LauncherShell"/> over in-memory doubles that tests can inspect and steer.</summary>
internal sealed class ShellHarness
{
    public FakeConfigurationSource Configuration { get; } = new();

    public FakeApiClient Api { get; } = new();

    public MemoryPreferencesStore Preferences { get; } = new();

    public MemorySettingsStore Settings { get; } = new();

    public FakeGameLauncher Game { get; } = new();

    public FakeUpdateService Updates { get; } = new();

    public FakeWindow Window { get; } = new();

    public RecordingEventLog Log { get; } = new();

    public int ClientsCreated { get; private set; }

    public LauncherShell Create() => new(
        @"C:\Games\DNF",
        this.Configuration,
        new Factory(this),
        this.Preferences,
        this.Settings,
        this.Game,
        this.Updates,
        this.Window,
        this.Log);

    public static LauncherLogin ValidLogin() => new(
        "123456",
        new string('A', 32),
        DateTimeOffset.UtcNow.AddMinutes(3),
        new LauncherChannelEndpoint("127.0.0.1", 7001));

    private sealed class Factory(ShellHarness harness) : ILauncherApiClientFactory
    {
        public ILauncherApiClient Create(Uri baseUrl)
        {
            harness.ClientsCreated++;
            return harness.Api;
        }
    }
}

internal sealed class FakeConfigurationSource : ILauncherConfigurationSource
{
    public string? Error { get; set; }

    public LauncherConfiguration Read() => this.Error is { } error
        ? throw new LauncherConfigurationException(error)
        : new LauncherConfiguration(new Uri("https://launcher.example.test/"));
}

internal sealed class FakeApiClient : ILauncherApiClient
{
    public LauncherApiResult<LauncherBootstrap> Bootstrap { get; set; } = new(new LauncherBootstrap("1", "ready", true));

    public LauncherApiResult<string>? Registration { get; set; }

    public LauncherApiResult<LauncherLogin> Login { get; set; } = new(ShellHarness.ValidLogin());

    /// <summary>When set, login waits for this before answering.</summary>
    public TaskCompletionSource? LoginGate { get; set; }

    public List<(string LoginId, string Password)> Logins { get; } = [];

    public List<(string LoginId, string Password)> Registrations { get; } = [];

    public Task<LauncherApiResult<LauncherBootstrap>> GetBootstrapAsync(CancellationToken cancellationToken) =>
        Task.FromResult(this.Bootstrap);

    public Task<LauncherApiResult<string>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken)
    {
        this.Registrations.Add((loginId, password));
        return Task.FromResult(this.Registration ?? new LauncherApiResult<string>(loginId));
    }

    public async Task<LauncherApiResult<LauncherLogin>> LoginAsync(string loginId, string password, CancellationToken cancellationToken)
    {
        this.Logins.Add((loginId, password));
        if (this.LoginGate is { } gate)
        {
            await gate.Task;
        }

        return this.Login;
    }

    public void Dispose() { }
}

internal sealed class MemoryPreferencesStore : ILauncherPreferencesStore
{
    public LauncherPreferences Loaded { get; set; } = LauncherPreferences.Empty;

    public List<LauncherPreferences> Saved { get; } = [];

    public ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.Loaded);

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

    public List<LauncherLogin> Launched { get; } = [];

    public GameLaunchResult Launch(LauncherLogin login)
    {
        this.Launched.Add(login);
        return this.Result;
    }
}

internal sealed class FakeUpdateService : IUpdateService
{
    public UpdateSnapshot Snapshot { get; set; } = UpdateSnapshot.NotConfigured;

    public ValueTask<UpdateSnapshot> CheckAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.Snapshot);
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

    public void Write(string eventCode) => this.Events.Add(eventCode);
}

internal sealed class FixedContentFeed : ILauncherContentFeed
{
    public IReadOnlyList<NewsItem> News { get; set; } = [];

    public IReadOnlyList<ChangelogEntry> Changelog { get; set; } = [];

    public ValueTask<IReadOnlyList<NewsItem>> GetNewsAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.News);

    public ValueTask<IReadOnlyList<ChangelogEntry>> GetChangelogAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(this.Changelog);
}
