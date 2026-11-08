extern alias bootstrapper;

using Dfo.Launcher.Updates.SelfUpdate;
using Dfo.Launcher.Updates.Tests.Mocks;
using BootstrapDecision = bootstrapper::Dfo.Launcher.Bootstrapper.BootstrapDecision;
using BootstrapReason = bootstrapper::Dfo.Launcher.Bootstrapper.BootstrapReason;
using BootstrapResult = bootstrapper::Dfo.Launcher.Bootstrapper.BootstrapResult;

namespace Dfo.Launcher.Updates.Tests.SelfUpdate;

/// <summary>
/// 引导器决策（直接引用引导器项目，按 JIT 方式测试）。引导器里的 <c>CurrentPointer</c> 与 Updates 里的是同一份源文件，
/// 这里一律用 Updates 的类型读写 <c>current.json</c>，顺带验证两边对同一文件的理解一致。
/// </summary>
public sealed class BootstrapDecisionTests : IDisposable
{
    private readonly TempDirectory game = new("dfo-bootstrap-tests");

    private string GameDirectory => this.game.Path;

    private string PointerPath => LauncherLayout.GetCurrentPath(this.GameDirectory);

    public void Dispose() => this.game.Dispose();

    [Fact]
    public void UnconfirmedVersionIsTriedTwiceThenRolledBack()
    {
        this.Install("1.0.0");
        this.Install("1.1.0");
        this.WritePointer(new CurrentPointer("1.1.0", "1.0.0", false, 0));

        var first = this.Decide();
        Assert.Equal(BootstrapReason.Unconfirmed, first.Reason);
        Assert.Equal("1.1.0", first.Version);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 1), this.ReadPointer());

        var second = this.Decide();
        Assert.Equal(BootstrapReason.Unconfirmed, second.Reason);
        Assert.Equal("1.1.0", second.Version);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 2), this.ReadPointer());

        var third = this.Decide();
        Assert.Equal(BootstrapReason.RolledBack, third.Reason);
        Assert.Equal("1.0.0", third.Version);
        Assert.True(third.PointerWritten);
        Assert.Equal(LauncherLayout.GetLauncherExePath(this.GameDirectory, "1.0.0"), third.ExecutablePath);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), this.ReadPointer());

        var fourth = this.Decide();
        Assert.Equal(BootstrapReason.Confirmed, fourth.Reason);
        Assert.Equal("1.0.0", fourth.Version);
    }

    [Fact]
    public void ConfirmedVersionLaunchesWithoutRewritingPointer()
    {
        this.Install("1.0.0");
        this.Install("1.1.0");
        this.WritePointer(new CurrentPointer("1.1.0", "1.0.0", true, 0));
        var before = File.ReadAllBytes(this.PointerPath);
        var written = File.GetLastWriteTimeUtc(this.PointerPath);

        var result = this.Decide();

        Assert.Equal(BootstrapReason.Confirmed, result.Reason);
        Assert.Equal("1.1.0", result.Version);
        Assert.False(result.PointerWritten);
        Assert.Equal(before, File.ReadAllBytes(this.PointerPath));
        Assert.Equal(written, File.GetLastWriteTimeUtc(this.PointerPath));
    }

    [Fact]
    public void MissingPointerPicksHighestLaunchableVersion()
    {
        this.Install("1.2");
        this.Install("1.9.0");
        this.Install("1.10.0");
        Directory.CreateDirectory(LauncherLayout.GetAppDirectory(this.GameDirectory, "2.0.0"));
        this.game.WriteFile("launcher/app-3.0.0.tmp/Dfo.Launcher.exe", [1]);
        this.game.WriteFile("launcher/app-x/Dfo.Launcher.exe", [1]);

        var result = this.Decide();

        Assert.Equal(BootstrapReason.Recovered, result.Reason);
        Assert.Equal("1.10.0", result.Version);
        Assert.True(result.PointerWritten);

        // 有多个版本：最高版本按未确认启动（本次计 1 次），次高版本作回退目标。
        Assert.Equal(new CurrentPointer("1.10.0", "1.9.0", false, 1), this.ReadPointer());
    }

    [Fact]
    public void RecoveryWithOneVersionIsConfirmed()
    {
        this.Install("1.0.0");
        Directory.CreateDirectory(LauncherLayout.GetAppDirectory(this.GameDirectory, "2.0.0"));

        var result = this.Decide();

        Assert.Equal(BootstrapReason.Recovered, result.Reason);
        Assert.Equal("1.0.0", result.Version);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), this.ReadPointer());
    }

    [Fact]
    public void RecoveredHighestVersionStillRollsBackWhenItNeverConfirms()
    {
        this.Install("1.0.0");
        this.Install("1.1.0");
        this.game.WriteFile("launcher/current.json", [0x7B]);

        var recovered = this.Decide();
        Assert.Equal(BootstrapReason.Recovered, recovered.Reason);
        Assert.Equal("1.1.0", recovered.Version);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 1), this.ReadPointer());

        var second = this.Decide();
        Assert.Equal(BootstrapReason.Unconfirmed, second.Reason);
        Assert.Equal("1.1.0", second.Version);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 2), this.ReadPointer());

        // 与正常更新一样，最高版本共启动 2 次仍未确认，第 3 次回退。
        var third = this.Decide();
        Assert.Equal(BootstrapReason.RolledBack, third.Reason);
        Assert.Equal("1.0.0", third.Version);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), this.ReadPointer());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("""{"current":"../../evil","confirmed":true}""")]
    [InlineData("""{"current":"1.0.0"}""")]
    [InlineData("""{"current":"1.0.0","confirmed":false,"attempts":-3}""")]
    public void CorruptPointerIsTreatedAsMissing(string content)
    {
        this.Install("1.0.0");
        this.Install("1.1.0");
        this.game.WriteFile("launcher/current.json", System.Text.Encoding.UTF8.GetBytes(content));

        var result = this.Decide();

        Assert.Equal(BootstrapReason.Recovered, result.Reason);
        Assert.Equal("1.1.0", result.Version);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 1), this.ReadPointer());
    }

    [Fact]
    public void MissingExecutableRollsBackToPrevious()
    {
        this.Install("1.0.0");
        Directory.CreateDirectory(LauncherLayout.GetAppDirectory(this.GameDirectory, "1.1.0"));
        this.WritePointer(new CurrentPointer("1.1.0", "1.0.0", true, 0));

        var result = this.Decide();

        Assert.Equal(BootstrapReason.RolledBack, result.Reason);
        Assert.Equal("1.0.0", result.Version);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), this.ReadPointer());
    }

    [Fact]
    public void MissingExecutableWithoutPreviousFallsBackToHighestInstalled()
    {
        this.Install("0.9.0");
        this.WritePointer(new CurrentPointer("1.1.0", "1.0.0", false, 0));

        var result = this.Decide();

        Assert.Equal(BootstrapReason.Recovered, result.Reason);
        Assert.Equal("0.9.0", result.Version);
        Assert.Equal(new CurrentPointer("0.9.0", null, true, 0), this.ReadPointer());
    }

    [Fact]
    public void NothingInstalledIsMissing()
    {
        this.WritePointer(new CurrentPointer("1.0.0", null, true, 0));

        var withPointer = this.Decide();
        File.Delete(this.PointerPath);
        var withoutPointer = this.Decide();

        foreach (var result in new[] { withPointer, withoutPointer })
        {
            Assert.Equal(BootstrapReason.Missing, result.Reason);
            Assert.Null(result.ExecutablePath);
            Assert.Null(result.Version);
        }

        Assert.False(File.Exists(this.PointerPath));
    }

    [Fact]
    public void UnconfirmedWithoutRollbackTargetKeepsCountingAndLaunching()
    {
        this.Install("1.1.0");
        this.WritePointer(new CurrentPointer("1.1.0", "1.0.0", false, 2));

        var result = this.Decide();

        Assert.Equal(BootstrapReason.Unconfirmed, result.Reason);
        Assert.Equal("1.1.0", result.Version);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 3), this.ReadPointer());
    }

    [Fact]
    public void PreviousEqualToCurrentIsNotARollbackTarget()
    {
        this.Install("1.1.0");
        this.WritePointer(new CurrentPointer("1.1.0", "1.1.0", false, 2));

        var result = this.Decide();

        Assert.Equal(BootstrapReason.Unconfirmed, result.Reason);
        Assert.Equal("1.1.0", result.Version);
    }

    [Fact]
    public void ArgumentsCarryGameDirectoryThenUserArgumentsVerbatim()
    {
        this.Install("1.0.0");
        this.WritePointer(new CurrentPointer("1.0.0", null, true, 0));

        var result = BootstrapDecision.Decide(this.GameDirectory + Path.DirectorySeparatorChar, ["--from-update", "a b", "\"q\""]);

        Assert.Equal(
            ["--game-dir", Path.GetFullPath(this.GameDirectory), "--from-update", "a b", "\"q\""],
            result.Arguments);
        Assert.Equal(LauncherLayout.GetLauncherExePath(Path.GetFullPath(this.GameDirectory), "1.0.0"), result.ExecutablePath);
    }

    [Fact]
    public void UnreadablePointerLaunchesHighestWithoutRewriting()
    {
        this.Install("1.0.0");
        this.Install("1.1.0");
        this.WritePointer(new CurrentPointer("1.0.0", null, false, 1));
        var before = File.ReadAllBytes(this.PointerPath);
        BootstrapResult result;
        using (new FileStream(this.PointerPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = this.Decide();
        }

        Assert.Equal(BootstrapReason.Recovered, result.Reason);
        Assert.Equal("1.1.0", result.Version);
        Assert.False(result.PointerWritten);
        Assert.Equal(before, File.ReadAllBytes(this.PointerPath));
    }

    [Fact]
    public void LockedPointerStillLaunchesButReportsNotWritten()
    {
        this.Install("1.0.0");
        this.Install("1.1.0");
        this.WritePointer(new CurrentPointer("1.1.0", "1.0.0", false, 0));
        BootstrapResult result;
        using (new FileStream(this.PointerPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = this.Decide();
        }

        Assert.Equal(BootstrapReason.Unconfirmed, result.Reason);
        Assert.Equal("1.1.0", result.Version);
        Assert.False(result.PointerWritten);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 0), this.ReadPointer());
    }

    private BootstrapResult Decide() => BootstrapDecision.Decide(this.GameDirectory, []);

    private void Install(string version) =>
        this.game.WriteFile($"launcher/app-{version}/{LauncherLayout.LauncherExeName}", [0x4D, 0x5A]);

    private void WritePointer(CurrentPointer pointer) => CurrentPointer.Write(this.PointerPath, pointer);

    private CurrentPointer? ReadPointer() => CurrentPointer.Read(this.PointerPath).Pointer;
}
