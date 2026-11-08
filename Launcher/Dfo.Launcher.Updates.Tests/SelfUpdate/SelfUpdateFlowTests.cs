extern alias bootstrapper;

using Dfo.Launcher.Updates.SelfUpdate;
using BootstrapDecision = bootstrapper::Dfo.Launcher.Bootstrapper.BootstrapDecision;
using BootstrapReason = bootstrapper::Dfo.Launcher.Bootstrapper.BootstrapReason;

namespace Dfo.Launcher.Updates.Tests.SelfUpdate;

/// <summary>
/// 自更新库与引导器决策串起来的完整流程（AC-038 的逻辑部分；真实进程的端到端验证在 TASK-11）。
/// "启动某个版本"在这里表示：引导器决定启动它，然后以该版本目录为程序目录构造自更新器。
/// </summary>
public sealed class SelfUpdateFlowTests
{
    [Fact]
    public async Task NewVersionStartsConfirmsAndReplacesBootstrapper()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.InstallVersion("0.9.0");
        CurrentPointer.Write(scenario.PointerPath, new CurrentPointer("1.0.0", "0.9.0", true, 0));
        scenario.Publish("1.1.0", SelfUpdateScenario.LauncherFiles("1.1.0", "bootstrapper 2"));
        var old = scenario.CreateUpdater();
        await old.CheckAsync(CancellationToken.None);
        await old.PrepareAsync(null, CancellationToken.None);
        Assert.True(old.RestartIntoBootstrapper());

        var launch = BootstrapDecision.Decide(scenario.GameDirectory, [LauncherSelfUpdater.FromUpdateArgument]);

        Assert.Equal(BootstrapReason.Unconfirmed, launch.Reason);
        Assert.Equal("1.1.0", launch.Version);
        Assert.Contains(LauncherSelfUpdater.FromUpdateArgument, launch.Arguments);

        var updated = scenario.CreateUpdater(appDirectory: scenario.AppDirectory("1.1.0"));
        Assert.Equal("1.1.0", updated.RunningVersion);
        Assert.Equal(LauncherSelfUpdateState.UpToDate, (await updated.CheckAsync(CancellationToken.None)).State);
        var confirmation = updated.ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.True(confirmation.BootstrapperReplaced);
        Assert.Equal(["app-0.9.0"], confirmation.RemovedDirectories);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", true, 0), scenario.Pointer());
        Assert.Equal(["app-1.0.0", "app-1.1.0", "staging"], scenario.LauncherDirectories());
        Assert.Equal("bootstrapper 2", File.ReadAllText(scenario.BootstrapperPath));

        var next = BootstrapDecision.Decide(scenario.GameDirectory, []);
        Assert.Equal(BootstrapReason.Confirmed, next.Reason);
        Assert.Equal("1.1.0", next.Version);
    }

    [Fact]
    public async Task VersionThatNeverConfirmsIsRolledBackOnTheThirdStart()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0", SelfUpdateScenario.LauncherFiles("1.1.0", "bootstrapper 2"));
        var old = scenario.CreateUpdater();
        await old.CheckAsync(CancellationToken.None);
        await old.PrepareAsync(null, CancellationToken.None);

        // 1.1.0 每次启动即崩溃，从不调用 ConfirmStartup。
        Assert.Equal("1.1.0", BootstrapDecision.Decide(scenario.GameDirectory, []).Version);
        Assert.Equal("1.1.0", BootstrapDecision.Decide(scenario.GameDirectory, []).Version);
        var third = BootstrapDecision.Decide(scenario.GameDirectory, []);

        Assert.Equal(BootstrapReason.RolledBack, third.Reason);
        Assert.Equal("1.0.0", third.Version);

        var restored = scenario.CreateUpdater();
        var confirmation = restored.ConfirmStartup();

        Assert.Equal(LauncherStartupConfirmStatus.Confirmed, confirmation.Status);
        Assert.False(confirmation.BootstrapperReplaced);
        Assert.Equal(["app-1.1.0"], confirmation.RemovedDirectories);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), scenario.Pointer());
        Assert.Equal(["app-1.0.0", "staging"], scenario.LauncherDirectories());
        Assert.Equal("bootstrapper 1", File.ReadAllText(scenario.BootstrapperPath));

        // 一律强制：网关仍是 1.1.0 时，回退后的旧版本会再次要求更新。
        Assert.Equal(LauncherSelfUpdateState.UpdateRequired, (await restored.CheckAsync(CancellationToken.None)).State);
    }
}
