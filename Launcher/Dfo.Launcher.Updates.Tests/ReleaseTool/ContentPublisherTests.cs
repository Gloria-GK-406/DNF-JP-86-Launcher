using System.Text;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.ReleaseTool;

public sealed class ContentPublisherTests
{
    [Fact]
    public void PublishWritesSignedManifestAndContentAddressedObjects()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var (exitCode, stdout, stderr) = workspace.Run(workspace.ContentArgs("0.2.14"));

        Assert.True(exitCode == 0, stderr);
        Assert.Contains("content-0.2.14.json", stdout, StringComparison.Ordinal);
        var manifest = workspace.ReadContentManifest("0.2.14");
        Assert.Equal(ContentManifest.CurrentSchema, manifest.Schema);
        Assert.Equal("0.2.14", manifest.Version);
        Assert.Equal(ReleaseWorkspace.ObjectBase, manifest.ObjectBase);
        Assert.Equal(TimeSpan.Zero, manifest.CreatedAt.Offset);
        Assert.Equal(ProtectMatcher.DefaultPatterns, manifest.Protect);
        Assert.Equal(
            new[] { "DNF.exe", "ImagePacks2/sprite_a.NPK", "ImagePacks2/sub/sprite_b.NPK", "Script.pvf", "empty.dat", "中文/说明.txt" },
            manifest.Files.Select(file => file.Path));

        foreach (var file in manifest.Files)
        {
            var original = File.ReadAllBytes(Path.Combine(workspace.Client, file.Path));
            Assert.Equal(original.LongLength, file.Size);
            Assert.Equal(ReleaseWorkspace.Sha256(original), file.Sha256);
            Assert.Equal(file.Sha256, ReleaseWorkspace.Sha256(workspace.ReadObject(file)));
        }

        var pvf = manifest.FindPvf()!;
        Assert.NotNull(pvf.Zsize);
        Assert.True(pvf.Zsize < pvf.Size / 2);
        Assert.Null(manifest.FindFile("DNF.exe")!.Zsize);
        Assert.Null(manifest.FindFile("empty.dat")!.Zsize);
        Assert.NotNull(manifest.FindFile("ImagePacks2/sub/sprite_b.NPK")!.Zsize);
    }

    [Fact]
    public void ProtectedFilesAreNeitherListedNorStored()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        Assert.Equal(0, workspace.Run(workspace.ContentArgs("1.0")).ExitCode);

        var manifest = workspace.ReadContentManifest("1.0");
        Assert.Null(manifest.FindFile("Launcher.ini"));
        Assert.DoesNotContain(manifest.Files, file =>
            file.Path.StartsWith("launcher/", StringComparison.OrdinalIgnoreCase)
            || file.Path.StartsWith(".dnfupdate/", StringComparison.Ordinal)
            || file.Path.StartsWith("screenshot/", StringComparison.Ordinal)
            || file.Path.EndsWith(".ini.user", StringComparison.Ordinal));
        var launcherIni = ReleaseWorkspace.Sha256(File.ReadAllBytes(Path.Combine(workspace.Client, "Launcher.ini")));
        Assert.False(File.Exists(workspace.ObjectPath(launcherIni)));
    }

    [Fact]
    public void ExplicitProtectReplacesDefaults()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(workspace.ContentArgs("1.0", "--protect", "Launcher.ini", "--protect", "ImagePacks2/**"));

        Assert.True(result.ExitCode == 0, result.Stderr);
        var manifest = workspace.ReadContentManifest("1.0");
        Assert.Equal(new[] { "Launcher.ini", "ImagePacks2/**" }, manifest.Protect);
        Assert.DoesNotContain(manifest.Files, file => file.Path.StartsWith("ImagePacks2/", StringComparison.Ordinal));
        Assert.NotNull(manifest.FindFile("screenshot/shot.png"));
        Assert.NotNull(manifest.FindFile("user.ini.user"));
    }

    [Fact]
    public void LauncherReservedPathsAreSkippedEvenWhenProtectDoesNotCoverThem()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        WriteReservedFiles(workspace);

        // 显式 protect 整体替换默认值，默认里的 launcher/**、.dnfupdate/**、Launcher.ini 不再生效；保留区照样跳过。
        var result = workspace.Run(workspace.ContentArgs("1.0", "--protect", "screenshot/**"));

        Assert.True(result.ExitCode == 0, result.Stderr);
        var manifest = workspace.ReadContentManifest("1.0");
        Assert.Equal(
            new[]
            {
                "DNF.exe", "ImagePacks2/deep.ini.user", "ImagePacks2/sprite_a.NPK", "ImagePacks2/sub/sprite_b.NPK", "Script.pvf",
                "data/DfoLauncher.exe", "data/launcher/keep.dat", "empty.dat", "user.ini.user", "中文/说明.txt",
            },
            manifest.Files.Select(file => file.Path));
        Assert.Empty(ContentManifestRules.Validate(manifest));
        foreach (var reserved in ReservedFiles)
        {
            var sha256 = ReleaseWorkspace.Sha256(File.ReadAllBytes(Path.Combine(workspace.Client, reserved)));
            Assert.False(File.Exists(workspace.ObjectPath(sha256)), reserved);
        }
    }

    [Fact]
    public void LauncherReservedPathsAreSkippedWithDefaultProtect()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        WriteReservedFiles(workspace);

        var result = workspace.Run(workspace.ContentArgs("1.0"));

        Assert.True(result.ExitCode == 0, result.Stderr);
        var manifest = workspace.ReadContentManifest("1.0");
        Assert.DoesNotContain(manifest.Files, file => ContentManifestRules.IsLauncherReserved(file.Path));
        Assert.NotNull(manifest.FindFile("data/DfoLauncher.exe"));
        Assert.NotNull(manifest.FindFile("data/launcher/keep.dat"));
    }

    [Fact]
    public void LinkInsideLauncherDirectoryIsNotTraversed()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        var target = workspace.PathOf("elsewhere");
        ReleaseWorkspace.WriteFile(target, "secret.txt", Encoding.UTF8.GetBytes("secret"));
        ReleaseWorkspace.CreateDirectoryLink(Path.Combine(workspace.Client, "launcher", "linked"), target);

        var result = workspace.Run(workspace.ContentArgs("1.0", "--protect", "screenshot/**"));

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.DoesNotContain(workspace.ReadContentManifest("1.0").Files, file => file.Path.Contains("secret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CON.txt")]
    [InlineData("ImagePacks2/nul.NPK")]
    [InlineData("data/LAUNCH~1.INI")]
    public void InvalidFileNameIsRejectedWithoutWritingAnything(string relative)
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        // 设备名在旧版 Windows 上用普通路径会打开设备，所以用 \\?\ 前缀创建和删除。
        var fullPath = @"\\?\" + Path.GetFullPath(Path.Combine(workspace.Client, relative.Replace('/', Path.DirectorySeparatorChar)));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, [1, 2, 3]);
        try
        {
            var result = workspace.Run(workspace.ContentArgs("1.0"));

            Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
            Assert.Contains("共用规则", result.Stderr, StringComparison.Ordinal);
            Assert.Contains(relative, result.Stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(workspace.Cdn));
        }
        finally
        {
            File.Delete(fullPath);
        }
    }

    [Fact]
    public void PlainHttpObjectBaseOutsideLoopbackIsRejectedWithoutWritingAnything()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", "1.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--object-base", "http://cdn.example.com/objects/");

        // 与网关、启动器同一条规则（ContentManifestRules.IsAllowedObjectBase），在读源目录之前就按用法错误拒绝。
        Assert.Equal(ReleaseToolCli.UsageError, result.ExitCode);
        Assert.Contains("错误：--object-base 必须是", result.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(workspace.Cdn));
    }

    [Fact]
    public void PlainHttpLoopbackObjectBaseIsAccepted()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", "1.0", "--key", workspace.KeyPath,
            "--out", workspace.Cdn, "--object-base", "http://127.0.0.1:18081/objects/");

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal("http://127.0.0.1:18081/objects/", workspace.ReadContentManifest("1.0").ObjectBase);
    }

    [Fact]
    public void RepublishingSkipsExistingObjects()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        var publisher = new ContentPublisher();
        var first = publisher.Publish(Options(workspace, "0.2.14"));
        var objectFiles = Directory.GetFiles(Path.Combine(workspace.Cdn, "objects"), "*", SearchOption.AllDirectories);
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var path in objectFiles)
        {
            File.SetLastWriteTimeUtc(path, stamp);
        }

        var second = publisher.Publish(Options(workspace, "0.2.15"));

        Assert.Equal(first.Manifest.Files.Count, first.ObjectsWritten);
        Assert.Equal(0, second.ObjectsWritten);
        Assert.Equal(second.Manifest.Files.Count, second.ObjectsSkipped);
        Assert.Equal(first.Manifest.Files, second.Manifest.Files);
        Assert.All(objectFiles, path => Assert.Equal(stamp, File.GetLastWriteTimeUtc(path)));
        Assert.Equal(
            objectFiles.Order(StringComparer.Ordinal),
            Directory.GetFiles(Path.Combine(workspace.Cdn, "objects"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void BaseComparisonReportsDownloadSizeAndUnusedObjects()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        Assert.Equal(0, workspace.Run(workspace.ContentArgs("0.2.13")).ExitCode);
        var previous = workspace.ReadContentManifest("0.2.13");

        ReleaseWorkspace.WriteFile(workspace.Client, "Script.pvf", ReleaseWorkspace.Compressible(1 << 20, "pvf-v2"));
        File.Delete(Path.Combine(workspace.Client, "ImagePacks2", "sprite_a.NPK"));
        ReleaseWorkspace.WriteFile(workspace.Client, "ImagePacks2/sprite_c.NPK", ReleaseWorkspace.Random(4096));
        var basePath = ContentPublisher.GetManifestPath(workspace.Cdn, "0.2.13");

        var (exitCode, stdout, stderr) = workspace.Run(workspace.ContentArgs("0.2.14", "--base", basePath));

        Assert.True(exitCode == 0, stderr);
        var current = workspace.ReadContentManifest("0.2.14");
        var newPvf = current.FindPvf()!;
        var added = current.FindFile("ImagePacks2/sprite_c.NPK")!;
        var expectedDownload = (newPvf.Zsize ?? newPvf.Size) + (added.Zsize ?? added.Size);
        string[] expectedUnused =
        [
            .. new[] { previous.FindPvf()!.Sha256, previous.FindFile("ImagePacks2/sprite_a.NPK")!.Sha256 }
                .Order(StringComparer.Ordinal),
        ];

        var diff = ContentPublisher.Compare(previous, current);
        Assert.Equal(2, diff.ChangedFiles);
        Assert.Equal(1, diff.RemovedFiles);
        Assert.Equal(expectedDownload, diff.DownloadBytes);
        Assert.Equal(expectedUnused, diff.UnusedObjects);

        var unusedFile = File.ReadAllText(ContentPublisher.GetUnusedListPath(workspace.Cdn, "0.2.14"));
        Assert.Equal(string.Concat(expectedUnused.Select(sha256 => sha256 + "\n")), unusedFile);
        Assert.Contains($"新增或变更 2 个文件，需下载 {expectedDownload} 字节", stdout, StringComparison.Ordinal);
        Assert.All(expectedUnused, sha256 => Assert.Contains(sha256, stdout, StringComparison.Ordinal));
    }

    [Fact]
    public void UnusedObjectsExcludeObjectsStillReferencedUnderAnotherPath()
    {
        var shared = new string('a', 64);
        var gone = new string('b', 64);
        var previous = Manifest("1.0", ("x.dat", shared, 10, null), ("y.dat", gone, 20, 5));
        var current = Manifest("1.1", ("renamed.dat", shared, 10, null), ("y.dat", new string('c', 64), 30, 7));

        var diff = ContentPublisher.Compare(previous, current);

        Assert.Equal(2, diff.ChangedFiles);
        Assert.Equal(10 + 7, diff.DownloadBytes);
        Assert.Equal(1, diff.RemovedFiles);
        Assert.Equal(new[] { gone }, diff.UnusedObjects);
    }

    [Fact]
    public void TamperedBaseIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        Assert.Equal(0, workspace.Run(workspace.ContentArgs("0.2.13")).ExitCode);
        var basePath = ContentPublisher.GetManifestPath(workspace.Cdn, "0.2.13");
        File.WriteAllText(basePath, File.ReadAllText(basePath).Replace("\"0.2.13\"", "\"0.2.12\"", StringComparison.Ordinal));

        var result = workspace.Run(workspace.ContentArgs("0.2.14", "--base", basePath));

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("签名无效", result.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(ContentPublisher.GetManifestPath(workspace.Cdn, "0.2.14")));
    }

    [Fact]
    public void BaseSignedWithAnotherKeyIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        using var other = new ReleaseWorkspace();
        workspace.CreateClient();
        var basePath = other.PathOf("base.json");
        var otherSigner = new Dfo.Launcher.Contracts.Signing.Ed25519Signer(File.ReadAllText(other.KeyPath).Trim());
        File.WriteAllText(basePath, otherSigner.Sign(System.Text.Json.JsonSerializer.Serialize(
            Manifest("0.2.13", ("a.dat", new string('a', 64), 1, null)),
            Dfo.Launcher.Contracts.ContractJson.Options)));

        var result = workspace.Run(workspace.ContentArgs("0.2.14", "--base", basePath));

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("签名无效", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.2.13")]
    [InlineData("0.2.12")]
    public void VersionNotGreaterThanBaseIsRejected(string version)
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        Assert.Equal(0, workspace.Run(workspace.ContentArgs("0.2.13")).ExitCode);
        var basePath = ContentPublisher.GetManifestPath(workspace.Cdn, "0.2.13");
        var output = workspace.PathOf("cdn2");

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", version, "--key", workspace.KeyPath,
            "--out", output, "--object-base", ReleaseWorkspace.ObjectBase, "--base", basePath);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("必须大于", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingManifestIsNotOverwritten()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        Assert.Equal(0, workspace.Run(workspace.ContentArgs("1.0")).ExitCode);
        var path = ContentPublisher.GetManifestPath(workspace.Cdn, "1.0");
        var before = File.ReadAllText(path);

        var result = workspace.Run(workspace.ContentArgs("1.0"));

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("拒绝覆盖", result.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void ObjectUrisMatchStoredObjectPaths()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var manifest = new ContentPublisher().Publish(Options(workspace, "1.0")).Manifest;

        var objectsRoot = Path.Combine(workspace.Cdn, "objects");
        var expected = Directory.GetFiles(objectsRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(objectsRoot, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);
        var fromUris = manifest.Files
            .Select(file => manifest.GetObjectUri(file).AbsoluteUri)
            .Select(uri =>
            {
                Assert.StartsWith(ReleaseWorkspace.ObjectBase, uri, StringComparison.Ordinal);
                return uri[ReleaseWorkspace.ObjectBase.Length..];
            })
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected, fromUris);
    }

    [Fact]
    public void ObjectBaseWithoutTrailingSlashIsNormalized()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var options = Options(workspace, "1.0") with { ObjectBase = "https://cdn.example.com/objects" };
        var result = new ContentPublisher().Publish(options);

        Assert.Equal("https://cdn.example.com/objects/", result.Manifest.ObjectBase);
    }

    [Fact]
    public void CreatedAtIsUtcNowTruncatedToSeconds()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        var now = new DateTimeOffset(2026, 11, 12, 12, 0, 0, 123, TimeSpan.FromHours(9));

        new ContentPublisher(new FixedTimeProvider(now)).Publish(Options(workspace, "1.0"));

        var manifest = workspace.ReadContentManifest("1.0");
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 3, 0, 0, TimeSpan.Zero), manifest.CreatedAt);
        Assert.Equal(TimeSpan.Zero, manifest.CreatedAt.Offset);
    }

    [Fact]
    public void ReparsePointInSourceIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        var target = workspace.PathOf("elsewhere");
        ReleaseWorkspace.WriteFile(target, "secret.txt", Encoding.UTF8.GetBytes("secret"));
        ReleaseWorkspace.CreateDirectoryLink(Path.Combine(workspace.Client, "linked"), target);

        var result = workspace.Run(workspace.ContentArgs("1.0"));

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("符号链接或联接点", result.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(ContentPublisher.GetManifestPath(workspace.Cdn, "1.0")));
    }

    [Fact]
    public void OutputInsideSourceIsRejected()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();

        var result = workspace.Run(
            "content", "--source", workspace.Client, "--version", "1.0", "--key", workspace.KeyPath,
            "--out", Path.Combine(workspace.Client, "cdn"), "--object-base", ReleaseWorkspace.ObjectBase);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("输出目录不能位于源目录之内", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void CorruptExistingObjectIsReported()
    {
        using var workspace = new ReleaseWorkspace();
        workspace.CreateClient();
        var sha256 = ReleaseWorkspace.Sha256(File.ReadAllBytes(Path.Combine(workspace.Client, "DNF.exe")));
        ReleaseWorkspace.WriteFile(Path.Combine(workspace.Cdn, "objects", sha256[..2]), sha256, [1, 2, 3]);

        var result = workspace.Run(workspace.ContentArgs("1.0"));

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("已存在的对象与源文件不符", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void CompressionThresholdIsFivePercent()
    {
        Assert.True(ObjectStore.IsWorthCompressing(100, 95));
        Assert.False(ObjectStore.IsWorthCompressing(100, 96));
        Assert.False(ObjectStore.IsWorthCompressing(0, 0));
        Assert.True(ObjectStore.IsWorthCompressing(long.MaxValue / 100, (long.MaxValue / 100) - (long.MaxValue / 1000)));
    }

    /// <summary>根目录下属于启动器的文件与目录（大小写各异），以及子目录里同名、不属于保留区的文件。</summary>
    private static readonly string[] ReservedFiles =
    [
        "DfoLauncher.exe", "LAUNCHER.INI", "Launcher.settings.json", "launcher.Preferences.json",
        "launcher/app-1.0.0/Dfo.Launcher.exe", "Launcher/current.json", ".dnfupdate/installed.json", ".DNFUPDATE/applying.json",
    ];

    private static void WriteReservedFiles(ReleaseWorkspace workspace)
    {
        foreach (var path in ReservedFiles)
        {
            ReleaseWorkspace.WriteFile(workspace.Client, path, ReleaseWorkspace.Random(64));
        }

        ReleaseWorkspace.WriteFile(workspace.Client, "data/DfoLauncher.exe", ReleaseWorkspace.Random(64));
        ReleaseWorkspace.WriteFile(workspace.Client, "data/launcher/keep.dat", ReleaseWorkspace.Random(64));
    }

    private static ContentPublishOptions Options(ReleaseWorkspace workspace, string version) =>
        new(workspace.Client, version, workspace.KeyPath, workspace.Cdn, ReleaseWorkspace.ObjectBase);

    private static ContentManifest Manifest(string version, params (string Path, string Sha256, long Size, long? Zsize)[] files) =>
        new()
        {
            Schema = ContentManifest.CurrentSchema,
            Version = version,
            CreatedAt = DateTimeOffset.UnixEpoch,
            ObjectBase = ReleaseWorkspace.ObjectBase,
            Files = [.. files.Select(file => new ManifestFile { Path = file.Path, Sha256 = file.Sha256, Size = file.Size, Zsize = file.Zsize })],
        };
}
