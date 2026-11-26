using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Updates;

internal sealed class NoSelfUpdates : ISelfUpdates
{
    public static NoSelfUpdates Instance { get; } = new();
    public LauncherSelfUpdateSnapshot Current { get; } = new() { State = LauncherSelfUpdateState.NotApplicable };

    public event Action<LauncherSelfUpdateSnapshot>? Changed
    {
        add { }
        remove { }
    }

    public Task<LauncherSelfUpdateSnapshot> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(this.Current);
    public Task<LauncherSelfUpdateSnapshot> PrepareAsync(CancellationToken cancellationToken) => Task.FromResult(this.Current);
    public bool RestartIntoBootstrapper() => false;
    public LauncherStartupConfirmation ConfirmStartup() => new(LauncherStartupConfirmStatus.NotApplicable, [], false);
}
