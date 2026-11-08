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
public sealed record LauncherSettings(AfterLaunchBehavior AfterLaunch)
{
    /// <summary>Closing after launch is what the launcher did before settings existed.</summary>
    public static LauncherSettings Default { get; } = new(AfterLaunchBehavior.Close);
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

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "Launcher.settings.json");

    public async ValueTask<LauncherSettings> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            var value = await JsonSerializer.DeserializeAsync<LauncherSettings>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);
            return value is not null && Enum.IsDefined(value.AfterLaunch) ? value : LauncherSettings.Default;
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
