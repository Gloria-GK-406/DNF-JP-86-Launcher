using Dfo.Launcher.Standalone.Hosting;

namespace Dfo.Launcher.Standalone.Tests.Hosting;

public sealed class StandaloneIdentityTests
{
    [Fact]
    public void Mutex_name_is_per_game_directory_and_ignores_case_and_trailing_separators()
    {
        var name = StandaloneIdentity.MutexName(@"C:\Games\DNF");

        Assert.StartsWith(@"Local\DfoLauncherLocal-", name, StringComparison.Ordinal);
        Assert.Equal(@"Local\DfoLauncherLocal-".Length + 32, name.Length);
        Assert.Equal(name, StandaloneIdentity.MutexName(@"c:\games\dnf\"));
        Assert.NotEqual(name, StandaloneIdentity.MutexName(@"C:\Games\DNF2"));
    }

    [Fact]
    public void Mutex_name_never_collides_with_the_online_launcher_prefix()
    {
        var name = StandaloneIdentity.MutexName(@"C:\Games\DNF");

        // 联网版的锁名形如 Local\DfoLauncher-<hash>：同一游戏目录下两者互不影响。
        Assert.False(name.StartsWith(@"Local\DfoLauncher-", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WebView2_data_and_preferences_are_separate_from_the_online_launcher()
    {
        Assert.Equal(
            @"C:\Users\p\AppData\Local\DfoLauncherLocal\WebView2",
            StandaloneIdentity.WebView2DataDirectory(@"C:\Users\p\AppData\Local"));
        Assert.Equal("Launcher.local.preferences.json", StandaloneIdentity.PreferencesFileName);
        Assert.Equal("Launcher.ini", StandaloneIdentity.ConfigurationFileName);
    }
}

public sealed class StandaloneArgumentsTests
{
    [Fact]
    public void Without_preview_the_launcher_runs_normally_and_other_arguments_are_ignored()
    {
        var arguments = StandaloneArguments.Parse(["--game-dir", @"D:\Other", "--from-update", "--unknown"]);

        Assert.False(arguments.IsPreview);
        Assert.Null(arguments.PreviewScenario);
    }

    [Theory]
    [InlineData("--preview", "ready")]
    [InlineData("--PREVIEW", "ready")]
    [InlineData("--preview=Token", "token")]
    [InlineData("--preview= offline ", "offline")]
    [InlineData("--preview=whatever", "whatever")]
    public void Preview_keeps_the_scenario_as_a_lowercase_string(string argument, string expected)
    {
        var arguments = StandaloneArguments.Parse(["--game-dir", @"D:\Other", argument]);

        Assert.True(arguments.IsPreview);
        Assert.Equal(expected, arguments.PreviewScenario);
    }

    [Fact]
    public void The_game_directory_is_the_program_directory()
    {
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)),
            StandaloneArguments.GameDirectory);
    }
}

public sealed class SingleInstanceTests
{
    [Fact]
    public async Task A_second_start_gives_up_at_once_while_another_instance_holds_the_lock()
    {
        var name = UniqueName();
        using var holder = await LockHolder.StartAsync(name);

        var started = DateTime.UtcNow;
        var second = await RunOnOwnThreadAsync(() =>
        {
            var instance = SingleInstance.Acquire(name);
            instance?.Dispose();
            return instance is not null;
        });

        Assert.False(second);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_lock_can_be_taken_again_after_the_first_instance_releases_it()
    {
        var name = UniqueName();

        var first = await RunOnOwnThreadAsync(() =>
        {
            using var instance = SingleInstance.Acquire(name);
            return instance is not null;
        });
        var second = await RunOnOwnThreadAsync(() =>
        {
            using var instance = SingleInstance.Acquire(name);
            return instance is not null;
        });

        Assert.True(first);
        Assert.True(second);
    }

    private static string UniqueName() => $@"Local\DfoLauncherLocalTest-{Guid.NewGuid():N}";

    /// <summary>Mutexes belong to threads: each acquire runs on a dedicated thread.</summary>
    private static Task<T> RunOnOwnThreadAsync<T>(Func<T> body)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(body());
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        });
        thread.Start();
        return completion.Task;
    }

    /// <summary>Holds a named mutex on its own thread until disposed, like another launcher process would.</summary>
    private sealed class LockHolder : IDisposable
    {
        private readonly ManualResetEventSlim release = new();
        private readonly Thread thread;

        private LockHolder(string name, TaskCompletionSource acquired)
        {
            this.thread = new Thread(() =>
            {
                using var mutex = new Mutex(false, name);
                mutex.WaitOne();
                acquired.SetResult();
                this.release.Wait();
                mutex.ReleaseMutex();
            });
            this.thread.Start();
        }

        public static async Task<LockHolder> StartAsync(string name)
        {
            var acquired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var holder = new LockHolder(name, acquired);
            await acquired.Task;
            return holder;
        }

        public void Dispose()
        {
            this.release.Set();
            this.thread.Join();
        }
    }
}
