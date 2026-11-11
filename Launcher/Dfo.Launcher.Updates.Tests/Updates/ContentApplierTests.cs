using System.Diagnostics;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Mocks;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Tests.Mocks;
using Dfo.Launcher.Updates.Tests.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>AC-035 的应用部分：游戏运行检查、移动与删除、protect、installed.json 最后提交、中断后补完。</summary>
[Collection(GameProcessCollection.Name)]
public sealed class ContentApplierTests : IDisposable
{
    private static readonly byte[] Pvf1 = GameFixture.Bytes("pvf v1");
    private static readonly byte[] Pvf2 = GameFixture.Bytes("pvf v2 changed");
    private static readonly byte[] Exe = GameFixture.Bytes("dnf exe");
    private static readonly byte[] NpkA1 = GameFixture.Bytes("npk a v1");
    private static readonly byte[] NpkA2 = GameFixture.Bytes("npk a v2 changed");
    private static readonly byte[] NpkB = GameFixture.Bytes("npk b new");
    private static readonly byte[] Shared = GameFixture.Bytes("same content at two paths");

    private readonly GameFixture game = new();

    public void Dispose() => this.game.Dispose();

    private static Dictionary<string, byte[]> V1Files() => new()
    {
        ["Script.pvf"] = Pvf1,
        ["DNF.exe"] = Exe,
        ["ImagePacks2/a.NPK"] = NpkA1,
        ["removed/old.dat"] = GameFixture.Bytes("old"),
        ["config/user.cfg"] = GameFixture.Bytes("cfg v1"),
    };

    private static Dictionary<string, byte[]> V2Files() => new()
    {
        ["Script.pvf"] = Pvf2,
        ["DNF.exe"] = Exe,
        ["ImagePacks2/a.NPK"] = NpkA2,
        ["ImagePacks2/sub/b.NPK"] = NpkB,
        ["x/shared.dat"] = Shared,
        ["y/shared.dat"] = Shared,
    };

    private static readonly string[] V2Protect = ["Launcher.ini", "launcher/**", ".dnfupdate/**", "screenshot/**", "config/**"];

    /// <summary>装好 v1，取得 v1 → v2 的计划，并把下载集合放进 staging（相当于下载器已完成）。</summary>
    private async Task<(ContentUpdatePlan Plan, string V1, string V2)> PrepareAsync()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFiles(V1Files());
        this.game.WriteInstalled(v1);
        this.game.WriteFile("Launcher.ini", GameFixture.Bytes("[Launcher]"));
        this.game.WriteFile("unmanaged.txt", GameFixture.Bytes("mine"));
        var v2 = this.game.Manifest("1.1", V2Files(), protect: V2Protect);
        var check = await new ContentUpdateChecker(StubGatewayHandler.ServingContent(v2).CreateClient(), this.game.Trust)
            .CheckAsync(this.game.GameDirectory, CancellationToken.None);
        Assert.Equal(ContentCheckStatus.UpdateAvailable, check.Status);
        var plan = check.Plan!;
        foreach (var download in plan.Downloads)
        {
            this.Stage(download.File, V2Files()[download.File.Path]);
        }

        return (plan, v1, v2);
    }

    private void Stage(ManifestFile file, byte[] content)
    {
        var path = ContentStaging.GetFinishedPath(this.game.GameDirectory, file.Sha256);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    private string Staging => ContentStaging.GetDirectory(this.game.GameDirectory);

    private string InstalledJson() => File.ReadAllText(InstallState.GetPath(this.game.GameDirectory));

    private static Task<ApplyResult> ApplyAsync(
        ContentApplier applier,
        string gameDirectory,
        ContentUpdatePlan plan,
        IProgress<ApplyProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        applier.ApplyAsync(gameDirectory, plan, progress, cancellationToken);

    [Fact]
    public async Task AppliesMovesDeletesThenCommitsAndCleansStaging()
    {
        var (plan, _, v2) = await this.PrepareAsync();
        Assert.Equal(["Script.pvf", "ImagePacks2/a.NPK", "ImagePacks2/sub/b.NPK", "x/shared.dat", "y/shared.dat"], plan.Downloads.Select(d => d.File.Path));
        Assert.Equal(["removed/old.dat"], plan.Deletes);
        File.WriteAllBytes(Path.Combine(this.Staging, "leftover.tmp"), [1]);
        File.WriteAllBytes(Path.Combine(this.Staging, new string('a', 64) + ".part"), [2]); // 其他版本留下的半截下载
        this.game.WriteFile(".dnfupdate/staging/sub/keep.dat", [3]);
        using var outside = new TempDirectory("dfo-staging-link-target");
        outside.WriteFile("target.dat", [4]);
        ReleaseWorkspace.CreateDirectoryLink(Path.Combine(this.Staging, "link"), outside.Path);
        var progress = new RecordingProgress<ApplyProgress>();

        var result = await ApplyAsync(new ContentApplier(new StubProbe()), this.game.GameDirectory, plan, progress);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        foreach (var (path, content) in V2Files())
        {
            Assert.Equal(content, File.ReadAllBytes(this.game.PathOf(path)));
        }

        Assert.False(File.Exists(this.game.PathOf("removed/old.dat")));
        Assert.Equal(GameFixture.Bytes("cfg v1"), File.ReadAllBytes(this.game.PathOf("config/user.cfg")));
        Assert.Equal(GameFixture.Bytes("mine"), File.ReadAllBytes(this.game.PathOf("unmanaged.txt")));
        Assert.Equal(GameFixture.Bytes("[Launcher]"), File.ReadAllBytes(this.game.PathOf("Launcher.ini")));
        Assert.Equal(v2, this.InstalledJson());
        Assert.False(File.Exists(InstallState.GetApplyingPath(this.game.GameDirectory)));

        // 提交后清空 staging 顶层文件；子目录与链接（及其指向的内容）不动。
        Assert.Empty(Directory.EnumerateFiles(this.Staging));
        Assert.Equal([3], File.ReadAllBytes(Path.Combine(this.Staging, "sub", "keep.dat")));
        Assert.Equal([4], File.ReadAllBytes(Path.Combine(outside.Path, "target.dat")));
        Assert.True(Directory.Exists(Path.Combine(this.Staging, "link")));
        Directory.Delete(Path.Combine(this.Staging, "link"));
        Assert.Equal(6, progress.Reports.Count);
        Assert.Equal(new ApplyProgress(6, 6, "removed/old.dat"), progress.Reports[^1]);
    }

    [Fact]
    public async Task GameRunningChangesNothing()
    {
        var (plan, v1, _) = await this.PrepareAsync();
        var before = this.game.Snapshot();

        var result = await ApplyAsync(new ContentApplier(new StubProbe(running: true)), this.game.GameDirectory, plan);

        Assert.Equal(ApplyOutcome.GameRunning, result.Outcome);
        Assert.Equal(ApplyErrors.GameRunning, result.ErrorCode);
        Assert.Equal(ApplyErrors.GameRunningMessage, result.Message);
        Assert.Equal(before, this.game.Snapshot());
        Assert.Equal(v1, this.InstalledJson());
    }

    [Fact]
    public async Task ProtectedAndReservedPathsAreNeitherDeletedNorOverwritten()
    {
        var (plan, _, _) = await this.PrepareAsync();
        this.game.WriteFile("screenshot/shot.png", [1, 2, 3]);
        this.game.WriteFile("launcher/app/Dfo.Launcher.exe", [4, 5, 6]);
        this.game.WriteFile("Launcher.settings.json", [7]);
        this.game.WriteFile("Launcher.preferences.json", [8]);
        var evil = new ManifestFile { Path = "Launcher.ini", Size = Exe.Length, Sha256 = GameFixture.Sha256(Exe) };
        this.Stage(evil, Exe);
        var evilSettings = new ManifestFile { Path = "launcher.SETTINGS.json", Size = NpkB.Length, Sha256 = GameFixture.Sha256(NpkB) };

        // 检查器不会产生这样的计划；手工构造一份，验证应用器自己再防一次。
        var tampered = plan with
        {
            Downloads =
            [
                .. plan.Downloads,
                new PlannedDownload(evil, new Uri("https://cdn.example.com/x"), evil.Size),
                new PlannedDownload(evilSettings, new Uri("https://cdn.example.com/y"), evilSettings.Size),
            ],
            Deletes =
            [
                .. plan.Deletes, "config/user.cfg", "Launcher.ini", "screenshot/shot.png", "launcher/app/Dfo.Launcher.exe",
                ".dnfupdate/installed.json", "DNF.exe", "LAUNCHER.PREFERENCES.JSON", "Launcher.settings.json",
            ],
        };

        var result = await ApplyAsync(new ContentApplier(new StubProbe()), this.game.GameDirectory, tampered);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(GameFixture.Bytes("[Launcher]"), File.ReadAllBytes(this.game.PathOf("Launcher.ini")));
        Assert.Equal(GameFixture.Bytes("cfg v1"), File.ReadAllBytes(this.game.PathOf("config/user.cfg")));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(this.game.PathOf("screenshot/shot.png")));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(this.game.PathOf("launcher/app/Dfo.Launcher.exe")));
        Assert.Equal([7], File.ReadAllBytes(this.game.PathOf("Launcher.settings.json")));
        Assert.Equal([8], File.ReadAllBytes(this.game.PathOf("Launcher.preferences.json")));

        // 新版本仍列出的文件不会因为出现在删除集合里而被删。
        Assert.Equal(Exe, File.ReadAllBytes(this.game.PathOf("DNF.exe")));
        Assert.Equal("1.1", InstallState.Read(this.game.GameDirectory)!.Version);
    }

    [Fact]
    public async Task InterruptedApplyKeepsOldInstallStateAndSecondRunCompletes()
    {
        var (plan, v1, v2) = await this.PrepareAsync();
        using var cancellation = new CancellationTokenSource();
        var progress = new RecordingProgress<ApplyProgress>(report =>
        {
            if (report.AppliedFiles == 2)
            {
                cancellation.Cancel();
            }
        });
        var applier = new ContentApplier(new StubProbe());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ApplyAsync(applier, this.game.GameDirectory, plan, progress, cancellation.Token));

        // 前两个文件已到位、成品已用掉，其余还在 staging；提交点没到，installed.json 仍是旧版本。
        Assert.Equal(v1, this.InstalledJson());
        Assert.Equal(Pvf2, File.ReadAllBytes(this.game.PathOf("Script.pvf")));
        Assert.Equal(NpkA2, File.ReadAllBytes(this.game.PathOf("ImagePacks2/a.NPK")));
        Assert.False(File.Exists(this.game.PathOf("ImagePacks2/sub/b.NPK")));
        Assert.True(File.Exists(this.game.PathOf("removed/old.dat")));
        Assert.Equal(2, Directory.EnumerateFiles(this.Staging).Count()); // b.NPK 与 shared 的成品
        Assert.Equal(v2, File.ReadAllText(InstallState.GetApplyingPath(this.game.GameDirectory)));
        Assert.False(File.Exists(ContentStaging.GetFinishedPath(this.game.GameDirectory, plan.Downloads[0].File.Sha256)));

        // 同一份计划再应用一次：已到位的文件按内容判定跳过，其余从 staging 移入。
        var result = await ApplyAsync(applier, this.game.GameDirectory, plan);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        foreach (var (path, content) in V2Files())
        {
            Assert.Equal(content, File.ReadAllBytes(this.game.PathOf(path)));
        }

        Assert.False(File.Exists(this.game.PathOf("removed/old.dat")));
        Assert.Equal(v2, this.InstalledJson());
        Assert.False(File.Exists(InstallState.GetApplyingPath(this.game.GameDirectory)));
    }

    [Fact]
    public async Task MissingStagedFileFailsBeforeAnyChange()
    {
        var (plan, v1, _) = await this.PrepareAsync();
        File.Delete(ContentStaging.GetFinishedPath(this.game.GameDirectory, plan.Downloads[^1].File.Sha256));
        var before = this.game.Snapshot();

        var result = await ApplyAsync(new ContentApplier(new StubProbe()), this.game.GameDirectory, plan);

        Assert.Equal(ApplyOutcome.Failed, result.Outcome);
        Assert.Equal(ApplyErrors.StagingMissing, result.ErrorCode);
        Assert.Equal("x/shared.dat", result.FailedPath);
        Assert.Equal(before, this.game.Snapshot());
        Assert.Equal(v1, this.InstalledJson());
    }

    [Fact]
    public async Task LockedTargetFailsWithoutCommitting()
    {
        var (plan, v1, _) = await this.PrepareAsync();
        ApplyResult result;
        using (new FileStream(this.game.PathOf("ImagePacks2/a.NPK"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await ApplyAsync(new ContentApplier(new StubProbe()), this.game.GameDirectory, plan);
        }

        Assert.Equal(ApplyOutcome.Failed, result.Outcome);
        Assert.Equal(ApplyErrors.ApplyFailed, result.ErrorCode);
        Assert.Equal("ImagePacks2/a.NPK", result.FailedPath);
        Assert.Equal(v1, this.InstalledJson());
        Assert.Equal(Pvf2, File.ReadAllBytes(this.game.PathOf("Script.pvf")));
    }

    [Fact]
    public async Task ReadOnlyTargetIsOverwritten()
    {
        var (plan, _, v2) = await this.PrepareAsync();
        File.SetAttributes(this.game.PathOf("Script.pvf"), FileAttributes.ReadOnly);
        File.SetAttributes(this.game.PathOf("removed/old.dat"), FileAttributes.ReadOnly);

        var result = await ApplyAsync(new ContentApplier(new StubProbe()), this.game.GameDirectory, plan);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(Pvf2, File.ReadAllBytes(this.game.PathOf("Script.pvf")));
        Assert.False(File.Exists(this.game.PathOf("removed/old.dat")));
        Assert.Equal(v2, this.InstalledJson());
    }

    [Fact]
    public async Task PathOutsideGameDirectoryIsRejectedBeforeAnyChange()
    {
        var (plan, v1, _) = await this.PrepareAsync();
        var escape = new ManifestFile { Path = "../escape.dat", Size = 1, Sha256 = GameFixture.Sha256([1]) };
        var tampered = plan with
        {
            Downloads = [.. plan.Downloads, new PlannedDownload(escape, new Uri("https://cdn.example.com/x"), 1)],
        };
        var before = this.game.Snapshot();

        var result = await ApplyAsync(new ContentApplier(new StubProbe()), this.game.GameDirectory, tampered);

        Assert.Equal(ApplyOutcome.Failed, result.Outcome);
        Assert.Equal(ApplyErrors.ApplyFailed, result.ErrorCode);
        Assert.Equal(before, this.game.Snapshot());
        Assert.Equal(v1, this.InstalledJson());
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(this.game.GameDirectory)!, "escape.dat")));
    }

    [Fact]
    public async Task DefaultProbeRecognizesGameRunningFromThisDirectory()
    {
        using var workspace = new TempDirectory("dfo-probe-tests");
        var executable = FakeGameLocator.CopyTo(workspace.PathOf("game"));
        var gameDirectory = Path.GetDirectoryName(executable)!;
        var otherDirectory = Directory.CreateDirectory(workspace.PathOf("other")).FullName;
        var probe = new GameProcessProbe();

        using var process = Process.Start(new ProcessStartInfo(executable)
        {
            WorkingDirectory = gameDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        try
        {
            // 等假游戏写出启动记录：此时进程与主模块都已就绪，避免刚启动时读主模块失败。
            var launchPath = Path.Combine(gameDirectory, FakeGameLocator.LaunchFileName);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (!File.Exists(launchPath))
            {
                Assert.False(process.HasExited, "假游戏提前退出。");
                Assert.True(DateTime.UtcNow < deadline, "等待假游戏启动超时。");
                await Task.Delay(50);
            }

            Assert.True(probe.IsRunning(gameDirectory));
            AssertNotRunningUnlessOthersPresent(probe, otherDirectory, process.Id);
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        AssertNotRunningUnlessOthersPresent(probe, gameDirectory, process.Id);
    }

    /// <summary>
    /// 反例只在探测前后本机都没有别的 <c>DNF</c> 进程时断言。别的 DNF 进程（真实客户端、其他测试进程的假游戏）
    /// 读不到路径时会被保守地判为运行，正在退出的进程也会短暂读不到主模块；只在用例开头查一次不够，
    /// 别的进程可能在用例中途启动或退出。探测前后都没有，就可以认为探测时也没有：假游戏和真实客户端从启动到退出都远长于一次探测。
    /// </summary>
    private static void AssertNotRunningUnlessOthersPresent(GameProcessProbe probe, string gameDirectory, int ownProcessId)
    {
        var before = OtherGameProcessesExist(ownProcessId);
        var running = probe.IsRunning(gameDirectory);
        if (!before && !OtherGameProcessesExist(ownProcessId))
        {
            Assert.False(running);
        }
    }

    private static bool OtherGameProcessesExist(int ownProcessId)
    {
        var processes = Process.GetProcessesByName(GameProcessProbe.ProcessName);
        try
        {
            return processes.Any(process => process.Id != ownProcessId);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}
