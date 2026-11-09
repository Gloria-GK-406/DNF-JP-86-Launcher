using System.IO.Compression;
using System.Net;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Updates.SelfUpdate;
using Dfo.Launcher.Updates.Tests.Updates;

namespace Dfo.Launcher.Updates.Tests.SelfUpdate;

public sealed class LauncherSelfUpdaterTests
{
    [Fact]
    public async Task NewerVersionIsPreparedIntoVersionedDirectoryAndPointerSwitches()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var files = SelfUpdateScenario.LauncherFiles("1.1.0", "bootstrapper 2");
        var published = scenario.Publish("1.1.0", files);
        var updater = scenario.CreateUpdater();
        var states = new List<LauncherSelfUpdateSnapshot>();
        updater.Changed += states.Add;
        Assert.Equal(LauncherSelfUpdateState.Idle, updater.Snapshot.State);
        Assert.Equal("1.0.0", updater.RunningVersion);

        var checkedSnapshot = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.UpdateRequired, checkedSnapshot.State);
        Assert.Equal("1.1.0", checkedSnapshot.TargetVersion);
        Assert.True(checkedSnapshot.BlocksLogin);

        var progress = new RecordingProgress<LauncherDownloadProgress>();
        var ready = await updater.PrepareAsync(progress, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.True(ready.BlocksLogin);
        Assert.Equal("1.1.0", ready.TargetVersion);
        Assert.Equal(SelfUpdateScenario.Expected(files), SelfUpdateScenario.Files(scenario.AppDirectory("1.1.0")));
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 0), scenario.Pointer());
        Assert.Equal(["app-1.0.0", "app-1.1.0", "staging"], scenario.LauncherDirectories());
        Assert.Empty(scenario.StagingFiles());
        Assert.Equal(published.Manifest.Size, progress.Reports[^1].DownloadedBytes);
        Assert.Equal(published.Manifest.Size, progress.Reports[^1].TotalBytes);

        // 正在运行的版本不受影响，游戏目录中的引导器在确认前不替换。
        Assert.True(File.Exists(Path.Combine(scenario.AppDirectory("1.0.0"), LauncherLayout.LauncherExeName)));
        Assert.Equal("bootstrapper 1", File.ReadAllText(scenario.BootstrapperPath));

        var sequence = states.Select(snapshot => snapshot.State).Distinct().ToList();
        Assert.Equal(
            [LauncherSelfUpdateState.Checking, LauncherSelfUpdateState.UpdateRequired, LauncherSelfUpdateState.Downloading, LauncherSelfUpdateState.ReadyToRestart],
            sequence);
        Assert.All(
            states.Where(snapshot => snapshot.State is LauncherSelfUpdateState.UpdateRequired or LauncherSelfUpdateState.Downloading or LauncherSelfUpdateState.ReadyToRestart),
            snapshot => Assert.True(snapshot.BlocksLogin));
        Assert.False(states.First(snapshot => snapshot.State == LauncherSelfUpdateState.Checking).BlocksLogin);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.0")]
    [InlineData("0.9.9")]
    public async Task SameOrOlderVersionIsUpToDate(string version)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Serve(scenario.Sign(Manifest(version)));
        var updater = scenario.CreateUpdater();

        var snapshot = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.UpToDate, snapshot.State);
        Assert.False(snapshot.BlocksLogin);
        Assert.Throws<InvalidOperationException>(() => updater.PrepareAsync(null, CancellationToken.None).GetAwaiter().GetResult());
    }

    [Fact]
    public async Task NoRemoteVersionIsUpToDate()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Serve(null);

        var snapshot = await scenario.CreateUpdater().CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.UpToDate, snapshot.State);
        Assert.False(snapshot.BlocksLogin);
    }

    [Fact]
    public async Task GatewayFailureIsGatewayErrorAndDoesNotBlock()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var gateway = new StubGatewayHandler(_ => StubGatewayHandler.Json(HttpStatusCode.InternalServerError, """{"code":"boom","message":"坏了"}"""));
        var updater = new LauncherSelfUpdater(
            gateway.CreateClient(),
            scenario.Trust,
            scenario.GameDirectory,
            scenario.Http,
            new LauncherSelfUpdaterOptions { AppDirectory = scenario.AppDirectory(SelfUpdateScenario.RunningVersion) });

        var snapshot = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.GatewayError, snapshot.State);
        Assert.Equal("boom", snapshot.ErrorCode);
        Assert.False(snapshot.BlocksLogin);
    }

    [Fact]
    public async Task TrustNotConfiguredMakesNoRequest()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        var before = scenario.PointerBytes();

        var snapshot = await scenario.CreateUpdater(trust: UpdateTrust.NotConfigured).CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.TrustNotConfigured, snapshot.State);
        Assert.False(snapshot.BlocksLogin);
        Assert.Empty(scenario.Gateway.Requests);
        Assert.Equal(before, scenario.PointerBytes());
    }

    [Fact]
    public async Task InvalidSignatureIsInvalidManifest()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.Publish("1.1.0");
        var updater = scenario.CreateUpdater();

        // 换一把密钥签名。
        var otherKey = new Ed25519Signer(Ed25519KeyPair.Generate().PrivateKey);
        scenario.Serve(otherKey.Sign(System.Text.Json.JsonSerializer.Serialize(published.Manifest, Dfo.Launcher.Contracts.ContractJson.Options)));
        var other = await updater.CheckAsync(CancellationToken.None);

        // 篡改已签字段。
        var json = File.ReadAllText(published.ManifestPath);
        scenario.Serve(json.Replace("\"1.1.0\"", "\"1.2.0\"", StringComparison.Ordinal));
        var tampered = await updater.CheckAsync(CancellationToken.None);

        foreach (var snapshot in new[] { other, tampered })
        {
            Assert.Equal(LauncherSelfUpdateState.InvalidManifest, snapshot.State);
            Assert.Equal(LauncherSelfUpdateErrors.InvalidSignature, snapshot.ErrorCode);
            Assert.False(snapshot.BlocksLogin);
        }

        Assert.Empty(scenario.PackageRequests());
    }

    public static TheoryData<string> InvalidContents => new()
    {
        "http://cdn.example.com/launcher/x.zip",
        "http://10.0.0.12/launcher/x.zip",
        "https://user:pass@cdn.example.com/launcher/x.zip",
        "https://cdn.example.com/launcher/x.zip?token=1",
        "https://cdn.example.com/launcher/x.zip#x",
        "ftp://cdn.example.com/launcher/x.zip",
        "/launcher/x.zip",
        "sha:XYZ",
        "size:0",
        "version:1.1.0-beta",
    };

    [Theory]
    [MemberData(nameof(InvalidContents))]
    public async Task SignedButInvalidContentIsInvalidManifest(string mutation)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var manifest = Manifest("1.1.0");
        manifest = mutation switch
        {
            _ when mutation.StartsWith("sha:", StringComparison.Ordinal) => manifest with { Sha256 = mutation[4..] },
            _ when mutation.StartsWith("size:", StringComparison.Ordinal) => manifest with { Size = long.Parse(mutation[5..], System.Globalization.CultureInfo.InvariantCulture) },
            _ when mutation.StartsWith("version:", StringComparison.Ordinal) => manifest with { Version = mutation[8..] },
            _ => manifest with { Url = mutation },
        };
        scenario.Serve(scenario.Sign(manifest));

        var snapshot = await scenario.CreateUpdater().CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.InvalidManifest, snapshot.State);
        Assert.Equal(LauncherSelfUpdateErrors.InvalidManifest, snapshot.ErrorCode);
        Assert.False(snapshot.BlocksLogin);
        Assert.Empty(scenario.PackageRequests());
    }

    /// <summary>B-1：安装包地址按共享的 <see cref="ContentManifestRules.IsAllowedPackageUrl"/> 放行 https 与本机 http。</summary>
    [Theory]
    [InlineData("https://cdn.example.com/launcher/x.zip")]
    [InlineData("http://127.0.0.1:18081/launcher/x.zip")]
    [InlineData("http://localhost/launcher/x.zip")]
    [InlineData("http://[::1]:8080/launcher/x.zip")]
    public async Task AllowedPackageUrlPassesVerification(string url)
    {
        Assert.True(ContentManifestRules.IsAllowedPackageUrl(url));
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Serve(scenario.Sign(Manifest("1.1.0") with { Url = url }));

        var snapshot = await scenario.CreateUpdater().CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.UpdateRequired, snapshot.State);
        Assert.Equal("1.1.0", snapshot.TargetVersion);
        Assert.Null(snapshot.ErrorCode);
    }

    [Fact]
    public async Task NonVersionedRunIsNotApplicable()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        var outside = scenario.PathOf("bin/Debug");
        var notApp = Path.Combine(scenario.LauncherDirectory, "tools");
        var tempApp = scenario.AppDirectory("1.0.0") + ".tmp";
        var updaters = new[]
        {
            scenario.CreateUpdater(appDirectory: outside),
            scenario.CreateUpdater(appDirectory: notApp),
            scenario.CreateUpdater(appDirectory: tempApp),
            scenario.CreateUpdater(appDirectory: scenario.GameDirectory),
            scenario.CreateUpdater(disabled: true),
        };

        foreach (var updater in updaters)
        {
            Assert.False(updater.IsApplicable);
            Assert.Equal(LauncherSelfUpdateState.NotApplicable, (await updater.CheckAsync(CancellationToken.None)).State);
            Assert.False(updater.Snapshot.BlocksLogin);
            Assert.Equal(LauncherStartupConfirmStatus.NotApplicable, updater.ConfirmStartup().Status);
        }

        // 没有 current.json 也不适用。
        File.Delete(scenario.PointerPath);
        var withoutPointer = scenario.CreateUpdater();
        Assert.Equal(LauncherSelfUpdateState.NotApplicable, (await withoutPointer.CheckAsync(CancellationToken.None)).State);

        Assert.Empty(scenario.Gateway.Requests);
        Assert.False(File.Exists(scenario.PointerPath));
    }

    [Theory]
    [InlineData(0, "sha")]
    [InlineData(1, "size")]
    [InlineData(-1, "size")]
    public async Task PackageMismatchIsPackageInvalidAndPointerUnchanged(int sizeDelta, string kind)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.Publish("1.1.0");
        var manifest = kind == "sha"
            ? published.Manifest with { Sha256 = GameFixture.Sha256(SelfUpdateScenario.Bytes("其他内容")) }
            : published.Manifest with { Size = published.Manifest.Size + sizeDelta };
        scenario.Serve(scenario.Sign(manifest));
        var before = scenario.PointerBytes();
        var updater = scenario.CreateUpdater();
        Assert.Equal(LauncherSelfUpdateState.UpdateRequired, (await updater.CheckAsync(CancellationToken.None)).State);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.Failed, snapshot.State);
        Assert.Equal(LauncherSelfUpdateErrors.PackageInvalid, snapshot.ErrorCode);
        Assert.True(snapshot.BlocksLogin);
        Assert.Equal(before, scenario.PointerBytes());
        Assert.Equal(["app-1.0.0", "staging"], scenario.LauncherDirectories());
        Assert.Empty(scenario.StagingFiles());
    }

    public static TheoryData<string> SlipNames => new()
    {
        "../evil.txt",
        "sub/../../evil.txt",
        "../app-1.1.0.tmp2/evil.txt",
        "../../" + new string('a', 80) + "/evil.txt",
        "..\\evil.txt",
        "/evil.txt",
        "C:/evil.txt",
    };

    [Theory]
    [MemberData(nameof(SlipNames))]
    public async Task ZipSlipFailsAsAWholeAndPointerUnchanged(string name)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.PublishZip("1.1.0", archive =>
        {
            AddEntry(archive, LauncherLayout.LauncherExeName, "launcher exe 1.1.0");
            AddEntry(archive, "Dfo.Launcher.dll", "dll");
            AddEntry(archive, name, "evil");
        });
        var before = scenario.PointerBytes();
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.Failed, snapshot.State);
        Assert.Equal(LauncherSelfUpdateErrors.PackageInvalid, snapshot.ErrorCode);
        Assert.Equal(before, scenario.PointerBytes());
        Assert.Equal(["app-1.0.0", "staging"], scenario.LauncherDirectories());
        Assert.Empty(scenario.StagingFiles());
        Assert.Empty(Directory.EnumerateFiles(scenario.GameDirectory, "evil.txt", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(Path.GetPathRoot(scenario.GameDirectory)!, "evil.txt")));
    }

    [Fact]
    public async Task PackageWithoutLauncherExeIsInvalid()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.PublishZip("1.1.0", archive => AddEntry(archive, "sub/Dfo.Launcher.exe", "nested"));
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateErrors.PackageInvalid, snapshot.ErrorCode);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), scenario.Pointer());
    }

    [Fact]
    public async Task PackageExpandingBeyondTheLimitIsInvalidAndStagedPackageIsDeleted()
    {
        // 4 MiB 的零压缩后只有几 KB：解压后总大小超过安装包大小的 20 倍，在写任何文件之前拒绝。
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.PublishZip("1.1.0", archive =>
        {
            AddEntry(archive, LauncherLayout.LauncherExeName, "launcher exe 1.1.0");
            using var stream = archive.CreateEntry("bomb.dat", CompressionLevel.SmallestSize).Open();
            stream.Write(new byte[4 << 20]);
        });
        Assert.True(published.Manifest.Size * 20 < 4 << 20, $"安装包 {published.Manifest.Size} 字节");
        var before = scenario.PointerBytes();
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.Failed, snapshot.State);
        Assert.Equal(LauncherSelfUpdateErrors.PackageInvalid, snapshot.ErrorCode);
        Assert.Equal(before, scenario.PointerBytes());
        Assert.Equal(["app-1.0.0", "staging"], scenario.LauncherDirectories());
        Assert.Empty(scenario.StagingFiles());
    }

    [Fact]
    public async Task PackageWithinTheExpansionLimitIsInstalled()
    {
        // 同样可压缩、但解压后不到安装包的 20 倍：正常安装（上限只拦超出的）。
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var noise = SelfUpdateScenario.Noise(64 * 1024, "limit");
        var published = scenario.PublishZip("1.1.0", archive =>
        {
            AddEntry(archive, LauncherLayout.LauncherExeName, "launcher exe 1.1.0");
            using (var stream = archive.CreateEntry("noise.dat", CompressionLevel.NoCompression).Open())
            {
                stream.Write(noise);
            }

            using var zeros = archive.CreateEntry("zeros.dat", CompressionLevel.SmallestSize).Open();
            zeros.Write(new byte[512 * 1024]);
        });
        Assert.True(published.Manifest.Size * 20 > (64 + 512) * 1024, $"安装包 {published.Manifest.Size} 字节");
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, snapshot.State);
        Assert.Equal(512 * 1024, new FileInfo(Path.Combine(scenario.AppDirectory("1.1.0"), "zeros.dat")).Length);
    }

    public static TheoryData<string[]> FileDirectoryConflicts => new()
    {
        new[] { "a", "a/b" },
        new[] { "a/b", "A" },
        new[] { "x/a", "X/A/b.txt" },
        new[] { "a/", "a" },
    };

    [Theory]
    [MemberData(nameof(FileDirectoryConflicts))]
    public async Task FileAndDirectoryWithTheSameNameIsPackageInvalid(string[] names)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.PublishZip("1.1.0", archive =>
        {
            AddEntry(archive, LauncherLayout.LauncherExeName, "launcher exe 1.1.0");
            foreach (var name in names)
            {
                if (name.EndsWith('/'))
                {
                    archive.CreateEntry(name);
                }
                else
                {
                    AddEntry(archive, name, name);
                }
            }
        });
        var before = scenario.PointerBytes();
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.Failed, snapshot.State);
        Assert.Equal(LauncherSelfUpdateErrors.PackageInvalid, snapshot.ErrorCode);
        Assert.Equal(before, scenario.PointerBytes());
        Assert.Equal(["app-1.0.0", "staging"], scenario.LauncherDirectories());
        Assert.Empty(scenario.StagingFiles());
    }

    [Fact]
    public async Task PartialDownloadResumesWithRange()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var files = SelfUpdateScenario.LauncherFiles("1.1.0");
        var published = scenario.Publish("1.1.0", files);
        var package = File.ReadAllBytes(published.PackagePath);
        var half = package.Length / 2;
        Directory.CreateDirectory(scenario.StagingDirectory);
        File.WriteAllBytes(Path.Combine(scenario.StagingDirectory, published.Manifest.Sha256 + ".zip.part"), package[..half]);
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, snapshot.State);
        var request = Assert.Single(scenario.PackageRequests());
        Assert.Equal($"bytes={half}-", request.Range);
        Assert.Equal(206, request.StatusCode);
        Assert.Equal(SelfUpdateScenario.Expected(files), SelfUpdateScenario.Files(scenario.AppDirectory("1.1.0")));
    }

    [Fact]
    public async Task InterruptedTransfersAreRetriedAndResumed()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.Publish("1.1.0");
        scenario.Handler.MaxChunk = 4096;
        scenario.Handler.BreakNextBodies(2, 8192);
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, snapshot.State);
        var requests = scenario.PackageRequests();
        Assert.Equal(3, requests.Count);
        Assert.Null(requests[0].Range);
        Assert.Equal("bytes=8192-", requests[1].Range);
        Assert.Equal("bytes=16384-", requests[2].Range);
        Assert.True(published.Manifest.Size > 16384);
    }

    [Fact]
    public async Task DownloadFailureBlocksLoginAndCanBeRetried()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.Publish("1.1.0");
        var hidden = published.PackagePath + ".hidden";
        File.Move(published.PackagePath, hidden);
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var failed = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.Failed, failed.State);
        Assert.Equal(LauncherSelfUpdateErrors.DownloadFailed, failed.ErrorCode);
        Assert.True(failed.BlocksLogin);
        Assert.Equal(4, scenario.PackageRequests().Count);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), scenario.Pointer());

        File.Move(hidden, published.PackagePath);
        var ready = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 0), scenario.Pointer());
    }

    [Fact]
    public async Task LeftoversFromAnInterruptedInstallAreReplaced()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var files = SelfUpdateScenario.LauncherFiles("1.1.0");
        scenario.Publish("1.1.0", files);

        // 上次在改名之后、写指针之前中断：app-1.1.0 已在但指针没切；另有解压到一半的 .tmp。
        scenario.WriteFile("launcher/app-1.1.0/stale.txt", SelfUpdateScenario.Bytes("old"));
        scenario.WriteFile("launcher/app-1.1.0.tmp/half.txt", SelfUpdateScenario.Bytes("half"));
        File.SetAttributes(scenario.WriteFile("launcher/app-1.1.0/readonly.txt", SelfUpdateScenario.Bytes("ro")), FileAttributes.ReadOnly);
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, snapshot.State);
        Assert.Equal(SelfUpdateScenario.Expected(files), SelfUpdateScenario.Files(scenario.AppDirectory("1.1.0")));
        Assert.Equal(["app-1.0.0", "app-1.1.0", "staging"], scenario.LauncherDirectories());
        Assert.Equal(new CurrentPointer("1.1.0", "1.0.0", false, 0), scenario.Pointer());
    }

    [Fact]
    public async Task PointerAlreadyAtTargetIsNotReExtracted()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");

        // 上次已准备好但用户直接打开了旧版本：指针已指向 1.1.0，目录完整。
        scenario.InstallVersion("1.1.0");
        var marker = scenario.WriteFile("launcher/app-1.1.0/marker.txt", SelfUpdateScenario.Bytes("keep"));
        var pointer = new CurrentPointer("1.1.0", "1.0.0", false, 1);
        CurrentPointer.Write(scenario.PointerPath, pointer);
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var snapshot = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, snapshot.State);
        Assert.True(File.Exists(marker));
        Assert.Equal(pointer, scenario.Pointer());
    }

    [Fact]
    public async Task CallerCancellationReturnsToUpdateRequiredAndKeepsPart()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.Publish("1.1.0");
        scenario.Handler.MaxChunk = 4096;
        scenario.Handler.HoldAfterBytes = 8192;
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);
        using var cancel = new CancellationTokenSource();

        var prepare = updater.PrepareAsync(null, cancel.Token);
        await scenario.Handler.HoldReached.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(LauncherSelfUpdateState.Downloading, updater.Snapshot.State);
        Assert.Throws<InvalidOperationException>(() => updater.CheckAsync(CancellationToken.None).GetAwaiter().GetResult());
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => prepare);
        Assert.Equal(LauncherSelfUpdateState.UpdateRequired, updater.Snapshot.State);
        Assert.True(updater.Snapshot.BlocksLogin);
        var part = Path.Combine(scenario.StagingDirectory, published.Manifest.Sha256 + ".zip.part");
        Assert.Equal(8192, new FileInfo(part).Length);
        Assert.Equal(new CurrentPointer("1.0.0", null, true, 0), scenario.Pointer());

        scenario.Handler.Release();
        var ready = await updater.PrepareAsync(null, CancellationToken.None);
        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Equal("bytes=8192-", scenario.PackageRequests()[^1].Range);
    }

    [Fact]
    public async Task CheckAfterReadyKeepsReadyWithoutRequests()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);
        await updater.PrepareAsync(null, CancellationToken.None);
        var requests = scenario.Gateway.Requests.Count;

        var snapshot = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, snapshot.State);
        Assert.Equal(requests, scenario.Gateway.Requests.Count);
    }

    [Fact]
    public async Task RestartStartsBootstrapperWithFromUpdate()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        var updater = scenario.CreateUpdater();
        Assert.Throws<InvalidOperationException>(() => updater.RestartIntoBootstrapper());
        await updater.CheckAsync(CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => updater.RestartIntoBootstrapper());
        await updater.PrepareAsync(null, CancellationToken.None);

        Assert.True(updater.RestartIntoBootstrapper());

        var info = Assert.Single(scenario.Started);
        Assert.Equal(scenario.BootstrapperPath, info.FileName);
        Assert.Equal([LauncherSelfUpdater.FromUpdateArgument], info.ArgumentList);
        Assert.Equal(Path.GetFullPath(scenario.GameDirectory), info.WorkingDirectory);
        Assert.False(info.UseShellExecute);
    }

    [Fact]
    public async Task RestartRestoresMissingBootstrapperFromNewVersion()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0", SelfUpdateScenario.LauncherFiles("1.1.0", "bootstrapper 2"));
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);
        await updater.PrepareAsync(null, CancellationToken.None);
        File.Delete(scenario.BootstrapperPath);

        Assert.True(updater.RestartIntoBootstrapper());

        Assert.Equal("bootstrapper 2", File.ReadAllText(scenario.BootstrapperPath));
        Assert.Single(scenario.Started);
    }

    [Fact]
    public async Task RestartWithoutAnyBootstrapperReturnsFalse()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0", SelfUpdateScenario.LauncherFiles("1.1.0", bootstrapper: null));
        var updater = scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);
        await updater.PrepareAsync(null, CancellationToken.None);
        File.Delete(scenario.BootstrapperPath);

        Assert.False(updater.RestartIntoBootstrapper());
        Assert.Empty(scenario.Started);
    }

    internal static LauncherManifest Manifest(string version) => new()
    {
        Version = version,
        Url = "https://cdn.example.com/launcher/Dfo.Launcher-" + version + "-win-x64.zip",
        Sha256 = new string('a', 64),
        Size = 100,
    };

    private static void AddEntry(ZipArchive archive, string name, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(content);
    }
}
