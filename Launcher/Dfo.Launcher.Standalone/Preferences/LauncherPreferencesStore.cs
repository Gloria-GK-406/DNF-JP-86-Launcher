using System.IO;
using System.Text.Json;
using Dfo.Launcher.Standalone.Hosting;

namespace Dfo.Launcher.Standalone.Preferences;

public sealed record LauncherPreferences(string? LoginId, string? Password, bool Remember)
{
    public static LauncherPreferences Empty { get; } = new(null, null, false);
}

public interface ILauncherPreferencesStore
{
    ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken, bool ignoreReadErrors = true);

    ValueTask SaveAsync(LauncherPreferences preferences, CancellationToken cancellationToken);
}

/// <summary>"记住账号和密码"的明文 JSON，原子替换写入；不记住时只留空记录。</summary>
public sealed class JsonLauncherPreferencesStore(string path) : ILauncherPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>游戏目录下的 <see cref="StandaloneIdentity.PreferencesFileName"/>。</summary>
    public static JsonLauncherPreferencesStore ForGameDirectory(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        return new JsonLauncherPreferencesStore(Path.Combine(gameDirectory, StandaloneIdentity.PreferencesFileName));
    }

    public async ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken, bool ignoreReadErrors = true)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            var value = await JsonSerializer.DeserializeAsync<LauncherPreferences>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);
            return value is { Remember: true, LoginId: not null }
                ? value
                : LauncherPreferences.Empty;
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException
            || (ignoreReadErrors && exception is IOException or UnauthorizedAccessException or JsonException))
        {
            return LauncherPreferences.Empty;
        }
    }

    public async ValueTask SaveAsync(
        LauncherPreferences preferences,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var safe = preferences.Remember
            ? new LauncherPreferences(preferences.LoginId, preferences.Password, true)
            : LauncherPreferences.Empty;
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Preferences path must have a directory.");
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    safe,
                    JsonOptions,
                    cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
            {
                File.Replace(temporary, path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temporary, path);
            }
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
