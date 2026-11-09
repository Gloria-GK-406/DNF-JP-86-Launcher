using Dfo.Launcher.Settings;

namespace Dfo.Launcher.Tests.Settings;

public sealed class LauncherSettingsStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"dfo-launcher-settings-{Guid.NewGuid():N}");

    public LauncherSettingsStoreTests() => Directory.CreateDirectory(this.directory);

    public void Dispose() => Directory.Delete(this.directory, recursive: true);

    [Fact]
    public async Task Download_limit_round_trips_and_older_files_without_it_mean_unlimited()
    {
        var path = Path.Combine(this.directory, JsonLauncherSettingsStore.FileName);
        var store = new JsonLauncherSettingsStore(path);

        await File.WriteAllTextAsync(path, """{"afterLaunch":"Minimize"}""");
        Assert.Equal(new LauncherSettings(AfterLaunchBehavior.Minimize, 0), await store.LoadAsync(CancellationToken.None));

        await store.SaveAsync(new LauncherSettings(AfterLaunchBehavior.KeepOpen, 10_485_760), CancellationToken.None);
        Assert.Equal(new LauncherSettings(AfterLaunchBehavior.KeepOpen, 10_485_760), await store.LoadAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(3_000_000)]
    public async Task Download_limits_other_than_the_settings_page_choices_fall_back_to_unlimited(long limit)
    {
        var path = Path.Combine(this.directory, JsonLauncherSettingsStore.FileName);
        await File.WriteAllTextAsync(path, $$"""{"afterLaunch":"Close","downloadRateLimit":{{limit}}}""");

        var loaded = await new JsonLauncherSettingsStore(path).LoadAsync(CancellationToken.None);

        Assert.Equal(new LauncherSettings(AfterLaunchBehavior.Close, 0), loaded);
    }
}
