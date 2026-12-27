using System.Text.Json;
using Dfo.Launcher.Standalone.Preferences;

namespace Dfo.Launcher.Standalone.Tests.Preferences;

public sealed class LauncherPreferencesStoreTests
{
    [Fact]
    public async Task Preferences_live_in_the_game_directory_under_the_standalone_file_name()
    {
        var directory = CreateDirectory();
        try
        {
            var store = JsonLauncherPreferencesStore.ForGameDirectory(directory);
            await store.SaveAsync(new LauncherPreferences("player", "password-secret", true), CancellationToken.None);

            Assert.Equal(
                "Launcher.local.preferences.json",
                Path.GetFileName(Assert.Single(Directory.GetFiles(directory))));
            Assert.Equal(
                new LauncherPreferences("player", "password-secret", true),
                await JsonLauncherPreferencesStore.ForGameDirectory(directory).LoadAsync(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Remembered_preferences_contain_login_id_password_and_remember()
    {
        var directory = CreateDirectory();
        try
        {
            var path = Path.Combine(directory, "preferences.json");
            var store = new JsonLauncherPreferencesStore(path);
            await store.SaveAsync(
                new LauncherPreferences("player", "password-secret", true),
                CancellationToken.None);

            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.Equal(["loginId", "password", "remember"], json.RootElement.EnumerateObject()
                .Select(property => property.Name).Order().ToArray());
            Assert.Equal("player", json.RootElement.GetProperty("loginId").GetString());
            Assert.Equal("password-secret", json.RootElement.GetProperty("password").GetString());
            Assert.True(json.RootElement.GetProperty("remember").GetBoolean());
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Replacing_preferences_is_atomic_and_forgetting_removes_the_login_id()
    {
        var directory = CreateDirectory();
        try
        {
            var path = Path.Combine(directory, "preferences.json");
            var store = new JsonLauncherPreferencesStore(path);
            await store.SaveAsync(
                new LauncherPreferences("first", "first-password", true),
                CancellationToken.None);
            await store.SaveAsync(
                new LauncherPreferences("must-not-remain", "must-not-remain-password", false),
                CancellationToken.None);

            Assert.Equal(LauncherPreferences.Empty, await store.LoadAsync(CancellationToken.None));
            var text = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("must-not-remain", text, StringComparison.Ordinal);
            Assert.DoesNotContain("first-password", text, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Missing_or_malformed_preferences_degrade_to_empty()
    {
        var directory = CreateDirectory();
        try
        {
            var path = Path.Combine(directory, "preferences.json");
            var store = new JsonLauncherPreferencesStore(path);
            Assert.Equal(LauncherPreferences.Empty, await store.LoadAsync(CancellationToken.None));
            Assert.Equal(LauncherPreferences.Empty, await store.LoadAsync(CancellationToken.None, ignoreReadErrors: false));
            await File.WriteAllTextAsync(path, "{not json");
            Assert.Equal(LauncherPreferences.Empty, await store.LoadAsync(CancellationToken.None));
            await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(
                () => store.LoadAsync(CancellationToken.None, ignoreReadErrors: false).AsTask());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string CreateDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dfo-standalone-pref-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
