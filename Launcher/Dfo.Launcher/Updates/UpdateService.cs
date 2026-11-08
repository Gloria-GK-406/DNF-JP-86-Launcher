namespace Dfo.Launcher.Updates;

/// <summary>Where the game content stands relative to the latest published version.</summary>
public enum ContentUpdateKind
{
    /// <summary>Hot update is not wired yet (placeholder); content is managed by full client packages.</summary>
    NotConfigured,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Applying,
}

public sealed record ContentUpdateStatus(
    ContentUpdateKind Kind,
    string? InstalledVersion = null,
    string? TargetVersion = null,
    long TotalBytes = 0,
    long DownloadedBytes = 0,
    int TotalFiles = 0,
    int CompletedFiles = 0,
    double BytesPerSecond = 0,
    string? CurrentFile = null)
{
    public static ContentUpdateStatus NotConfigured { get; } = new(ContentUpdateKind.NotConfigured);
}

/// <summary>
/// One look at both update channels: game content and the launcher itself.
/// <see cref="ReadyLauncherVersion"/> is set when a newer launcher has been staged and waits for a restart.
/// </summary>
public sealed record UpdateSnapshot(ContentUpdateStatus Content, string? ReadyLauncherVersion = null)
{
    public static UpdateSnapshot NotConfigured { get; } = new(ContentUpdateStatus.NotConfigured);
}

/// <summary>
/// The update subsystem as the UI sees it. The real implementation (manifest diff, download, apply,
/// repair; see Document/LauncherV2-Design.md section 6) replaces <see cref="NotConfiguredUpdateService"/>.
/// </summary>
public interface IUpdateService
{
    ValueTask<UpdateSnapshot> CheckAsync(CancellationToken cancellationToken);
}

/// <summary>Placeholder until hot update lands: always reports that updates are not configured.</summary>
public sealed class NotConfiguredUpdateService : IUpdateService
{
    public ValueTask<UpdateSnapshot> CheckAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(UpdateSnapshot.NotConfigured);
}
