using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;
using Dfo.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.ReleaseTool;

public sealed class LauncherPublisherTests
{
    private const string UrlBase = "https://cdn.example.com";

    [Fact]
    public void DirectoryInputIsPackedAndManifestIsSigned()
    {
        using var workspace = new ReleaseWorkspace();
        var source = workspace.PathOf("publish");
        ReleaseWorkspace.WriteFile(source, "Dfo.Launcher.exe", ReleaseWorkspace.Random(4096));
        ReleaseWorkspace.WriteFile(source, "Dfo.Launcher.dll", ReleaseWorkspace.Compressible(8192, "dll"));
        ReleaseWorkspace.WriteFile(source, "wwwroot/css/app.css", Encoding.UTF8.GetBytes("body{}"));

        var (exitCode, stdout, stderr) = workspace.Run(
            "launcher", "--source", source, "--version", "1.4.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", UrlBase + "/");

        Assert.True(exitCode == 0, stderr);
        var zipPath = Path.Combine(workspace.Cdn, "launcher", "Dfo.Launcher-1.4.0-win-x64.zip");
        Assert.Contains(zipPath, stdout, StringComparison.Ordinal);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            Assert.Equal(
                new[] { "Dfo.Launcher.dll", "Dfo.Launcher.exe", "wwwroot/css/app.css" },
                archive.Entries.Select(entry => entry.FullName));
            using var reader = new StreamReader(archive.GetEntry("wwwroot/css/app.css")!.Open());
            Assert.Equal("body{}", reader.ReadToEnd());
        }

        var manifest = ReadManifest(workspace, "1.4.0");
        Assert.Equal("1.4.0", manifest.Version);
        Assert.Equal($"{UrlBase}/launcher/Dfo.Launcher-1.4.0-win-x64.zip", manifest.Url);
        AssertMatchesFile(manifest, zipPath);
    }

    [Fact]
    public void ZipInputIsCopiedUnchanged()
    {
        using var workspace = new ReleaseWorkspace();
        var zipSource = workspace.PathOf("build/launcher.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipSource)!);
        using (var archive = ZipFile.Open(zipSource, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("Dfo.Launcher.exe").Open());
            writer.Write("exe");
        }

        var result = workspace.Run(
            "launcher", "--source", zipSource, "--version", "1.4.1", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", UrlBase);

        Assert.True(result.ExitCode == 0, result.Stderr);
        var zipPath = Path.Combine(workspace.Cdn, "launcher", "Dfo.Launcher-1.4.1-win-x64.zip");
        Assert.Equal(File.ReadAllBytes(zipSource), File.ReadAllBytes(zipPath));
        var manifest = ReadManifest(workspace, "1.4.1");
        Assert.Equal($"{UrlBase}/launcher/Dfo.Launcher-1.4.1-win-x64.zip", manifest.Url);
        AssertMatchesFile(manifest, zipPath);
    }

    [Fact]
    public void ManifestTamperingBreaksSignature()
    {
        using var workspace = new ReleaseWorkspace();
        var source = workspace.PathOf("publish");
        ReleaseWorkspace.WriteFile(source, "Dfo.Launcher.exe", ReleaseWorkspace.Random(128));
        Assert.Equal(0, workspace.Run(
            "launcher", "--source", source, "--version", "1.4.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", UrlBase).ExitCode);
        var json = File.ReadAllText(LauncherPublisher.GetManifestPath(workspace.Cdn, "1.4.0"));

        Assert.True(workspace.Verifier.Verify(json));
        Assert.False(workspace.Verifier.Verify(json.Replace("cdn.example.com", "evil.example.com", StringComparison.Ordinal)));
    }

    /// <summary>
    /// B-1：<c>--url-base</c> 按网关与启动器共用的 <see cref="ContentManifestRules.IsAllowedPackageUrl"/> 校验，
    /// 不合格时用法错误退出，不写安装包与配置文件。
    /// </summary>
    [Theory]
    [InlineData("http://cdn.example.com")]
    [InlineData("http://10.0.0.12:8080/cdn")]
    [InlineData("https://cdn.example.com/cdn?sig=1")]
    [InlineData("https://cdn.example.com/cdn#x")]
    [InlineData("https://user:pass@cdn.example.com")]
    [InlineData("ftp://cdn.example.com")]
    [InlineData("cdn.example.com")]
    public void UrlBaseRejectedBySharedRuleWritesNothing(string urlBase)
    {
        Assert.False(ContentManifestRules.IsAllowedPackageUrl(urlBase));
        using var workspace = new ReleaseWorkspace();
        var source = workspace.PathOf("publish");
        ReleaseWorkspace.WriteFile(source, "Dfo.Launcher.exe", ReleaseWorkspace.Random(128));

        var result = workspace.Run(
            "launcher", "--source", source, "--version", "1.4.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", urlBase);

        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
        Assert.Contains("错误：--url-base 必须是", result.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(workspace.Cdn));
    }

    [Theory]
    [InlineData("http://127.0.0.1:18081")]
    [InlineData("http://localhost/cdn/")]
    [InlineData("http://[::1]:8080")]
    public void LoopbackHttpUrlBaseIsAccepted(string urlBase)
    {
        using var workspace = new ReleaseWorkspace();
        var source = workspace.PathOf("publish");
        ReleaseWorkspace.WriteFile(source, "Dfo.Launcher.exe", ReleaseWorkspace.Random(128));

        var result = workspace.Run(
            "launcher", "--source", source, "--version", "1.4.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", urlBase);

        Assert.True(result.ExitCode == 0, result.Stderr);
        var manifest = ReadManifest(workspace, "1.4.0");
        Assert.Equal($"{urlBase.TrimEnd('/')}/launcher/Dfo.Launcher-1.4.0-win-x64.zip", manifest.Url);
        Assert.True(ContentManifestRules.IsAllowedPackageUrl(manifest.Url));
    }

    [Fact]
    public void NonZipFileInputIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        var file = ReleaseWorkspace.WriteFile(workspace.Root, "launcher.exe", [1, 2, 3]);

        var result = workspace.Run(
            "launcher", "--source", file, "--version", "1.4.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", UrlBase);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.False(Directory.Exists(Path.Combine(workspace.Cdn, "launcher")));
    }

    [Fact]
    public void CorruptZipInputIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        var file = ReleaseWorkspace.WriteFile(workspace.Root, "launcher.zip", Encoding.UTF8.GetBytes("not a zip"));

        var result = workspace.Run(
            "launcher", "--source", file, "--version", "1.4.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", UrlBase);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("不是合法的 zip", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingPackageIsNotOverwritten()
    {
        using var workspace = new ReleaseWorkspace();
        var source = workspace.PathOf("publish");
        ReleaseWorkspace.WriteFile(source, "Dfo.Launcher.exe", ReleaseWorkspace.Random(128));
        string[] args =
        [
            "launcher", "--source", source, "--version", "1.4.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--url-base", UrlBase,
        ];
        Assert.Equal(0, workspace.Run(args).ExitCode);

        var result = workspace.Run(args);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("拒绝覆盖", result.Stderr, StringComparison.Ordinal);
    }

    private static LauncherManifest ReadManifest(ReleaseWorkspace workspace, string version)
    {
        var json = File.ReadAllText(LauncherPublisher.GetManifestPath(workspace.Cdn, version));
        var parsed = SignedDocument.Parse<LauncherManifest>(json, workspace.Verifier);
        Assert.Equal(SignedDocumentStatus.Valid, parsed.Status);
        return parsed.Value!;
    }

    private static void AssertMatchesFile(LauncherManifest manifest, string zipPath)
    {
        var bytes = File.ReadAllBytes(zipPath);
        Assert.Equal(bytes.LongLength, manifest.Size);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), manifest.Sha256);
    }
}
