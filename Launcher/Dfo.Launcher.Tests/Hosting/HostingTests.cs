using Dfo.Launcher.Hosting;

namespace Dfo.Launcher.Tests.Hosting;

public sealed class LauncherArgumentsTests
{
    [Fact]
    public void Bootstrapper_arguments_give_the_game_directory_and_the_restart_flag()
    {
        var arguments = LauncherArguments.Parse(["--game-dir", @"D:\Games\DNF 86\", "--from-update"]);

        Assert.Equal(@"D:\Games\DNF 86\", arguments.GameDirectory);
        Assert.True(arguments.FromUpdate);
        Assert.Null(arguments.Preview);
        Assert.Equal(@"D:\Games\DNF 86", arguments.ResolveGameDirectory(@"C:\unused"));
    }

    [Fact]
    public void Without_game_dir_the_program_directory_is_the_game_directory()
    {
        var arguments = LauncherArguments.Parse(["--preview=Maintenance", "--unknown"]);

        Assert.Null(arguments.GameDirectory);
        Assert.False(arguments.FromUpdate);
        Assert.Equal("maintenance", arguments.Preview!.Scenario);
        Assert.Equal(@"C:\Games\DNF", arguments.ResolveGameDirectory(@"C:\Games\DNF\"));
    }

    [Theory]
    [InlineData]
    [InlineData("--game-dir")]
    [InlineData("--game-dir", " ")]
    public void A_missing_or_blank_game_dir_value_is_ignored(params string[] values)
    {
        Assert.Null(LauncherArguments.Parse(values).GameDirectory);
    }
}

public sealed class SingleInstanceTests
{
    [Fact]
    public void Lock_name_is_per_game_directory_and_ignores_case_and_trailing_separators()
    {
        Assert.Equal(SingleInstance.GetName(@"C:\Games\DNF"), SingleInstance.GetName(@"c:\games\dnf\"));
        Assert.NotEqual(SingleInstance.GetName(@"C:\Games\DNF"), SingleInstance.GetName(@"C:\Games\DNF2"));
        Assert.StartsWith(@"Local\DfoLauncher-", SingleInstance.GetName(@"C:\Games\DNF"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_normal_start_gives_up_at_once_when_another_instance_holds_the_lock()
    {
        var name = UniqueName();
        using var holder = await LockHolder.StartAsync(name);

        var started = DateTime.UtcNow;
        var second = await RunOnOwnThreadAsync(() => SingleInstance.Acquire(name, fromUpdate: false, TimeSpan.FromSeconds(10)));

        Assert.Null(second);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_restarted_instance_waits_for_the_old_one_to_exit_and_then_owns_the_lock()
    {
        var name = UniqueName();
        var holder = await LockHolder.StartAsync(name);
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            holder.Dispose();
        });

        var owned = await RunOnOwnThreadAsync(() =>
        {
            using var instance = SingleInstance.Acquire(name, fromUpdate: true, TimeSpan.FromSeconds(10));
            return instance?.Owned;
        });

        Assert.True(owned);
    }

    [Fact]
    public async Task A_restarted_instance_keeps_running_when_the_old_one_never_lets_go()
    {
        var name = UniqueName();
        using var holder = await LockHolder.StartAsync(name);

        var result = await RunOnOwnThreadAsync(() =>
        {
            using var instance = SingleInstance.Acquire(name, fromUpdate: true, TimeSpan.FromMilliseconds(200));
            return instance is null ? (bool?)null : instance.Owned;
        });

        Assert.False(result);
    }

    private static string UniqueName() => $@"Local\DfoLauncherTest-{Guid.NewGuid():N}";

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
