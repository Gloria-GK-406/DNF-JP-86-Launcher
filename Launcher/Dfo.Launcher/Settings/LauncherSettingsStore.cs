using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dfo.Launcher.Settings;

/// <summary>What the launcher window does once the game has started.</summary>
public enum AfterLaunchBehavior
{
    Close,
    Minimize,
    KeepOpen,
}

/// <summary>Launcher settings that are not tied to an account.</summary>
/// <param name="DownloadRateLimit">Content download limit in bytes per second; 0 means unlimited. Only <see cref="DownloadRateLimits"/> are kept.</param>
public sealed record LauncherSettings(AfterLaunchBehavior AfterLaunch, long DownloadRateLimit = 0)
{
    /// <summary>Closing after launch is what the launcher did before settings existed.</summary>
    public static LauncherSettings Default { get; } = new(AfterLaunchBehavior.Close);

    /// <summary>The settings page choices "不限 / 10 MB/s / 5 MB/s / 2 MB/s" (1 MB = 1024 × 1024 bytes, as shown everywhere else).</summary>
    public static IReadOnlyList<long> DownloadRateLimits { get; } = [0, 10L * 1024 * 1024, 5L * 1024 * 1024, 2L * 1024 * 1024];

    public static bool IsValidDownloadRateLimit(long value) => DownloadRateLimits.Contains(value);
}

public interface ILauncherSettingsStore
{
    ValueTask<LauncherSettings> LoadAsync(CancellationToken cancellationToken);

    ValueTask SaveAsync(LauncherSettings settings, CancellationToken cancellationToken);
}

public sealed class JsonLauncherSettingsStore(string path) : ILauncherSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The real launcher keeps this file in the game directory, not in a versioned <c>launcher/app-&lt;v&gt;/</c> directory.</summary>
    public const string FileName = "Launcher.settings.json";

    public async ValueTask<LauncherSettings> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            var value = await JsonSerializer.DeserializeAsync<LauncherSettings>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);
            if (value is null || !Enum.IsDefined(value.AfterLaunch))
            {
                return LauncherSettings.Default;
            }

            return LauncherSettings.IsValidDownloadRateLimit(value.DownloadRateLimit) ? value : value with { DownloadRateLimit = 0 };
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return LauncherSettings.Default;
        }
    }

    public async ValueTask SaveAsync(LauncherSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Settings path must have a directory.");
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
