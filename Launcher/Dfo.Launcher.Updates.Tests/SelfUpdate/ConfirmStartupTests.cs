using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Updates.Tests.SelfUpdate;

public sealed class ConfirmStartupTests
{
    [Fact]
    public async Task ConfirmMarksCurrentAndKeepsOnlyCurrentAndPrevious()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.InstallVersion("0.8.0");
        scenario.InstallVersion("0.9.0");
        scenario.InstallVersion("1.1.0");
        scenario.WriteFile("launcher/app-1.2.0.tmp/half.txt", SelfUpdateScenario.Bytes("half"));
        scenario.WriteFile("launcher/app-junk/x.txt", SelfUpdateScenario.Bytes("x"));
        scenario.WriteFile("launcher/other/keep.txt", SelfUpdateScenario.Bytes("keep"));
        File.SetAttributes(scenario.WriteFile("launcher/app-0.8.0/readonly.txt", SelfUpdateScenario.Bytes("ro")), FileAttributes.ReadOnly);
        scenario.WriteFile("launcher/staging/old.zip.part", SelfUpdateScenario.Bytes("part"));
        scenario.WriteFile("launcher/staging/nested/keep.txt", SelfUpdateScenario.Bytes("nested"));
        scenario.WriteFile("launcher/current.json.0123456789abcdef0123456789abcdef.tmp", SelfUpdateScenario.Bytes("tmp"));
        CurrentPointer.Write(scenario.PointerPath, new CurrentPointer("1.0.0", "0.9.0", false, 1));
        var updater = scenario.CreateUpdater();

        var confirmation = updater.ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.Equal(new CurrentPointer("1.0.0", "0.9.0", true, 0), scenario.Pointer());
        Assert.Equal(["app-0.9.0", "app-1.0.0", "other", "staging"], scenario.LauncherDirectories());
        Assert.Equal(["app-0.8.0", "app-1.1.0", "app-1.2.0.tmp", "app-junk"], confirmation.RemovedDirectories);
        Assert.Empty(scenario.StagingFiles());
        Assert.True(File.Exists(scenario.PathOf("launcher/staging/nested/keep.txt")));
        Assert.Equal([LauncherLayout.CurrentFileName], Directory.EnumerateFiles(scenario.LauncherDirectory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ConfirmRemovesLeftoverBootstrapperTemporaries()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var bootstrapper = File.ReadAllBytes(scenario.BootstrapperPath);
        scenario.WriteFile("DfoLauncher.exe.0123456789abcdef0123456789abcdef.tmp", SelfUpdateScenario.Bytes("half"));
        File.SetAttributes(
            scenario.WriteFile("DFOLAUNCHER.EXE.x.TMP", SelfUpdateScenario.Bytes("readonly")),
            FileAttributes.ReadOnly);
        scenario.WriteFile("DfoLauncher.exe.bak", SelfUpdateScenario.Bytes("keep"));
        scenario.WriteFile("DfoLauncher.exe.tmp", SelfUpdateScenario.Bytes("keep"));
        scenario.WriteFile("other.exe.1.tmp", SelfUpdateScenario.Bytes("keep"));
        scenario.WriteFile("sub/DfoLauncher.exe.1.tmp", SelfUpdateScenario.Bytes("keep"));

        var confirmation = scenario.CreateUpdater().ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.Equal(
            ["DfoLauncher.exe", "DfoLauncher.exe.bak", "DfoLauncher.exe.tmp", "other.exe.1.tmp"],
            Directory.EnumerateFiles(scenario.GameDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(scenario.PathOf("sub/DfoLauncher.exe.1.tmp")));
        Assert.Equal(bootstrapper, File.ReadAllBytes(scenario.BootstrapperPath));
    }

    [Fact]
    public async Task ConfirmWithoutChangesDoesNotRewritePointer()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var written = File.GetLastWriteTimeUtc(scenario.PointerPath);
        var before = scenario.PointerBytes();
        await Task.Delay(50);

        var confirmation = scenario.CreateUpdater().ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.Equal(before, scenario.PointerBytes());
        Assert.Equal(written, File.GetLastWriteTimeUtc(scenario.PointerPath));
    }

    [Fact]
    public async Task ConfirmReplacesDifferentBootstrapper()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.WriteFile("launcher/app-1.0.0/" + LauncherLayout.BootstrapperExeName, SelfUpdateScenario.Bytes("bootstrapper 2"));

        var first = scenario.CreateUpdater().ConfirmStartup();
        var second = scenario.CreateUpdater().ConfirmStartup();

        Assert.True(first.BootstrapperReplaced);
        Assert.False(second.BootstrapperReplaced);
        Assert.Equal("bootstrapper 2", File.ReadAllText(scenario.BootstrapperPath));
        Assert.Empty(Directory.EnumerateFiles(scenario.GameDirectory, "*.tmp"));
    }

    [Fact]
    public async Task ConfirmRestoresMissingBootstrapper()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        File.Delete(scenario.BootstrapperPath);

        Assert.True(scenario.CreateUpdater().ConfirmStartup().BootstrapperReplaced);
        Assert.Equal("bootstrapper 1", File.ReadAllText(scenario.BootstrapperPath));
    }

    [Fact]
    public async Task VersionWithoutBundledBootstrapperLeavesInstalledOneAlone()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        File.Delete(Path.Combine(scenario.AppDirectory("1.0.0"), LauncherLayout.BootstrapperExeName));

        Assert.False(scenario.CreateUpdater().ConfirmStartup().BootstrapperReplaced);
        Assert.Equal("bootstrapper 1", File.ReadAllText(scenario.BootstrapperPath));
    }

    [Fact]
    public async Task LockedBootstrapperIsSkippedAndRetriedNextTime()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.WriteFile("launcher/app-1.0.0/" + LauncherLayout.BootstrapperExeName, SelfUpdateScenario.Bytes("bootstrapper 2"));
        LauncherStartupConfirmation locked;

        // 运行中的 exe 会被系统锁住不让覆盖；这里用不允许删除、写入的句柄模拟。
        using (new FileStream(scenario.BootstrapperPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            locked = scenario.CreateUpdater().ConfirmStartup();
        }

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, locked.Status);
        Assert.False(locked.BootstrapperReplaced);
        Assert.Equal("bootstrapper 1", File.ReadAllText(scenario.BootstrapperPath));
        Assert.Empty(Directory.EnumerateFiles(scenario.GameDirectory, "*.tmp"));

        Assert.True(scenario.CreateUpdater().ConfirmStartup().BootstrapperReplaced);
        Assert.Equal("bootstrapper 2", File.ReadAllText(scenario.BootstrapperPath));
    }

    [Fact]
    public async Task PointerAtAnotherVersionIsLeftUntouched()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);
        await updater.PrepareAsync(null, CancellationToken.None);
        scenario.InstallVersion("0.9.0");
        var before = scenario.PointerBytes();

        // 已经准备好 1.1.0 之后，1.0.0 才完成自检：绝不能把 1.1.0 标成已确认。
        var confirmation = updater.ConfirmStartup();
        var fresh = scenario.CreateUpdater().ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.NotCurrent, confirmation.Status);
        Assert.Equal(LauncherStartupConfirmStatus.NotCurrent, fresh.Status);
        Assert.Equal(before, scenario.PointerBytes());
        Assert.Equal(["app-0.9.0", "app-1.0.0", "app-1.1.0", "staging"], scenario.LauncherDirectories());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("""{"current":"../x","confirmed":true}""")]
    public async Task CorruptPointerIsRebuiltForTheRunningVersion(string content)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.InstallVersion("0.9.0");
        File.WriteAllText(scenario.PointerPath, content);

        var confirmation = scenario.CreateUpdater().ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), scenario.Pointer());
        Assert.Equal(["app-1.0.0"], scenario.LauncherDirectories());
    }

    [Fact]
    public async Task LockedPointerReportsWriteFailedAndSkipsCleanup()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        CurrentPointer.Write(scenario.PointerPath, new CurrentPointer("1.0.0", null, false, 1));
        scenario.InstallVersion("0.8.0");
        LauncherStartupConfirmation confirmation;
        using (new FileStream(scenario.PointerPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            confirmation = scenario.CreateUpdater().ConfirmStartup();
        }

        Assert.Equal(LauncherStartupConfirmStatus.WriteFailed, confirmation.Status);
        Assert.Equal(new CurrentPointer("1.0.0", null, false, 1), scenario.Pointer());
        Assert.Contains("app-0.8.0", scenario.LauncherDirectories());
    }

    [Fact]
    public async Task CleanupKeepsThePendingPackageForResume()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.Publish("1.1.0");
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);
        var part = scenario.WriteFile($"launcher/staging/{published.Manifest.Sha256}.zip.part", SelfUpdateScenario.Bytes("prefix"));
        scenario.WriteFile("launcher/staging/stale.zip.part", SelfUpdateScenario.Bytes("stale"));

        var confirmation = updater.ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.Equal([Path.GetFileName(part)], scenario.StagingFiles());
    }

    [Fact]
    public async Task ConfirmWhilePreparingSkipsCleanupAndPrepareStillCompletes()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var files = SelfUpdateScenario.LauncherFiles("1.1.0");
        scenario.Publish("1.1.0", files);
        scenario.InstallVersion("0.8.0");
        scenario.Handler.MaxChunk = 4096;
        scenario.Handler.HoldAfterBytes = 8192;
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var prepare = updater.PrepareAsync(null, CancellationToken.None);
        await scenario.Handler.HoldReached.WaitAsync(TimeSpan.FromSeconds(10));
        var staging = scenario.StagingFiles();
        var confirmation = updater.ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.Empty(confirmation.RemovedDirectories);
        Assert.Equal(staging, scenario.StagingFiles());
        Assert.Contains("app-0.8.0", scenario.LauncherDirectories());

        scenario.Handler.Release();
        var ready = await prepare;

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Equal(SelfUpdateScenario.Expected(files), SelfUpdateScenario.Files(scenario.AppDirectory("1.1.0")));
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 0), scenario.Pointer());
    }
}
