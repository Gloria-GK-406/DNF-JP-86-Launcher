using System.Diagnostics;
using System.Text.Json;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Updates.Tests.Mocks;

[Collection(GameProcessCollection.Name)]
public sealed class FakeGameTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly TempDirectory workspace = new("dfo-fakegame-tests");

    public void Dispose() => this.workspace.Dispose();

    [Fact]
    public async Task RecordsLaunchAndExitsOnStopFile()
    {
        // 从临时副本运行，构建输出里的 DNF.exe 不会被锁住。
        var executable = FakeGameLocator.CopyTo(this.workspace.PathOf("bin"));
        var gameDirectory = Directory.CreateDirectory(this.workspace.PathOf("游戏 目录")).FullName;
        string[] arguments = ["203.0.113.7", "7001", "ticket with space", "--flag=中文"];
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = gameDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        try
        {
            var launchPath = Path.Combine(gameDirectory, FakeGameLocator.LaunchFileName);
            await WaitUntilAsync(() => File.Exists(launchPath), process);

            using var launch = JsonDocument.Parse(await File.ReadAllTextAsync(launchPath));
            var root = launch.RootElement;
            Assert.Equal(arguments, root.GetProperty("args").EnumerateArray().Select(item => item.GetString()));
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(gameDirectory),
                Path.TrimEndingDirectorySeparator(root.GetProperty("workingDirectory").GetString()!),
                ignoreCase: true);
            Assert.Equal(process.Id, root.GetProperty("pid").GetInt32());
            Assert.Contains("ticket with space", root.GetProperty("commandLine").GetString(), StringComparison.Ordinal);
            Assert.InRange(
                root.GetProperty("startedAt").GetDateTimeOffset(),
                DateTimeOffset.UtcNow.AddMinutes(-1),
                DateTimeOffset.UtcNow.AddSeconds(1));
            Assert.False(process.HasExited);

            var stopPath = Path.Combine(gameDirectory, FakeGameLocator.StopFileName);
            await File.WriteAllTextAsync(stopPath, string.Empty);
            using var exited = new CancellationTokenSource(Timeout);
            await process.WaitForExitAsync(exited.Token);

            Assert.Equal(0, process.ExitCode);
            Assert.False(File.Exists(stopPath));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    [Fact]
    public void BuildOutputContainsExecutable()
    {
        Assert.True(File.Exists(FakeGameLocator.ExecutablePath), FakeGameLocator.ExecutablePath);
        Assert.Equal("DNF.exe", Path.GetFileName(FakeGameLocator.ExecutablePath), ignoreCase: true);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Process process)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.False(process.HasExited, $"假游戏提前退出，退出码 {(process.HasExited ? process.ExitCode : 0)}。");
            Assert.True(DateTime.UtcNow < deadline, "等待假游戏写出启动记录超时。");
            await Task.Delay(50);
        }
    }
}
