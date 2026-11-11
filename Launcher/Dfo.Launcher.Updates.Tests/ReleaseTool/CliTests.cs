using Dfo.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.ReleaseTool;

public sealed class CliTests
{
    [Theory]
    [InlineData]
    [InlineData("publish")]
    [InlineData("keygen")]
    [InlineData("keygen", "--out")]
    [InlineData("keygen", "out", "x")]
    [InlineData("keygen", "--out", "a", "--out", "b")]
    [InlineData("keygen", "--dir", "x")]
    public void UsageErrorsExitWithUsageCode(params string[] args)
    {
        using var workspace = new ReleaseWorkspace();

        var result = workspace.Run(args);

        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
        Assert.StartsWith("错误：", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("用法", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.x")]
    [InlineData("1.2.3.4.5")]
    [InlineData("v1.0")]
    [InlineData("1.02")]
    [InlineData("1.0-beta")]
    public void InvalidContentVersionIsRejected(string version)
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(workspace.ContentArgs(version));

        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
        Assert.False(Directory.Exists(workspace.Cdn));
    }

    [Fact]
    public void InvalidLauncherVersionIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        var source = workspace.PathOf("publish");
        ReleaseWorkspace.WriteFile(source, "Dfo.Launcher.exe", [1]);

        var result = workspace.Run(
            "launcher", "--source", source, "--version", "1.4.0-rc1", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", "https://cdn.example.com");

        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
        Assert.False(Directory.Exists(workspace.Cdn));
    }

    [Fact]
    public void MissingRequiredContentOptionIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", "1.0", "--key", workspace.KeyPath, "--out", workspace.Cdn);

        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
        Assert.Contains("--object-base", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cdn.example.com/objects/")]
    [InlineData("ftp://cdn.example.com/objects/")]
    [InlineData("https://cdn.example.com/objects/?token=1")]
    public void InvalidObjectBaseIsRejected(string objectBase)
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", "1.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--object-base", objectBase);

        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("/abs")]
    [InlineData("a\\b")]
    [InlineData("a//b")]
    public void InvalidProtectPatternIsRejected(string pattern)
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(workspace.ContentArgs("1.0", "--protect", pattern));

        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
    }

    [Fact]
    public void InvalidPrivateKeyFails()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        var badKey = ReleaseWorkspace.WriteFile(workspace.Root, "bad.key", "bm90LWEta2V5"u8.ToArray());

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", "1.0", "--key", badKey,
            "--out", workspace.Cdn, "--object-base", ReleaseWorkspace.ObjectBase);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("私钥", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingKeyFileFails()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", "1.0", "--key", workspace.PathOf("missing.key"),
            "--out", workspace.Cdn, "--object-base", ReleaseWorkspace.ObjectBase);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("无法读取私钥文件", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingSourceFails()
    {
        using var workspace = new ReleaseWorkspace();

        var result = workspace.Run(workspace.ContentArgs("1.0"));

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("源目录不存在", result.Stderr, StringComparison.Ordinal);
    }
}
