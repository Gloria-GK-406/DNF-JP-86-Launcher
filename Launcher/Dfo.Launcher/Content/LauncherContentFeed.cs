namespace Dfo.Launcher.Content;

public enum NewsKind
{
    Notice,
    Event,
    Update,
    Maintenance,
}

/// <summary>One announcement. Featured items also appear in the home carousel.</summary>
public sealed record NewsItem(NewsKind Kind, string Title, string? Summary, DateOnly Date, bool Featured = false);

public enum ChangelogKind
{
    Client,
    Launcher,
    Server,
}

public sealed record ChangelogSection(string Heading, IReadOnlyList<string> Items);

public sealed record ChangelogEntry(
    string Version,
    DateOnly Date,
    ChangelogKind Kind,
    string Title,
    IReadOnlyList<ChangelogSection> Sections);

/// <summary>
/// Announcements and changelog shown by the launcher. The gateway-backed implementation
/// (Document/LauncherV2-Design.md section 4.2) replaces <see cref="EmptyLauncherContentFeed"/>.
/// </summary>
public interface ILauncherContentFeed
{
    ValueTask<IReadOnlyList<NewsItem>> GetNewsAsync(CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<ChangelogEntry>> GetChangelogAsync(CancellationToken cancellationToken);
}

/// <summary>Placeholder until the gateway exists: no announcements and no changelog.</summary>
public sealed class EmptyLauncherContentFeed : ILauncherContentFeed
{
    public ValueTask<IReadOnlyList<NewsItem>> GetNewsAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<NewsItem>>([]);

    public ValueTask<IReadOnlyList<ChangelogEntry>> GetChangelogAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<ChangelogEntry>>([]);
}
