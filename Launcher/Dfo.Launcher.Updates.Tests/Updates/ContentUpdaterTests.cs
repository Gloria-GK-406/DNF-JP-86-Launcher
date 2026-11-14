using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.Tests.ReleaseTool;
using static Dfo.Launcher.Updates.ContentUpdaterState;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>
/// 编排器与端到端流程：检查 → 下载 → 应用 → 再检查（AC-034、AC-035），"检查并修复"（AC-037），
/// 中断与 404 后的恢复，以及 <see cref="ContentUpdater.CanStartGame"/>。
/// </summary>
public sealed class ContentUpdaterTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private ContentScenario scenario = null!;

    public async Task InitializeAsync() => this.scenario = await ContentScenario.StartAsync();

    public async Task DisposeAsync() => await this.scenario.DisposeAsync();

    private static Dictionary<string, byte[]> V1Files() => new()
    {
        ["Script.pvf"] = ReleaseWorkspace.Compressible(300 * 1024, "pvf v1"),
        ["DNF.exe"] = ReleaseWorkspace.Random(32 * 1024),
        ["ImagePacks2/a.NPK"] = ReleaseWorkspace.Random(48 * 1024),
        ["ImagePacks2/b.NPK"] = ReleaseWorkspace.Random(48 * 1024),
        ["removed/old.dat"] = ReleaseWorkspace.Random(1024),
    };

    /// <summary>v2：PVF、a、b 变更，新增 c，删除 removed/old.dat，DNF.exe 不变。</summary>
    private static Dictionary<string, byte[]> V2Files(IReadOnlyDictionary<string, byte[]> v1) => new()
    {
        ["Script.pvf"] = ReleaseWorkspace.Compressible(320 * 1024, "pvf v2"),
        ["DNF.exe"] = v1["DNF.exe"],
        ["ImagePacks2/a.NPK"] = ReleaseWorkspace.Random(48 * 1024),
        ["ImagePacks2/b.NPK"] = ReleaseWorkspace.Random(48 * 1024),
        ["ImagePacks2/c.NPK"] = ReleaseWorkspace.Random(48 * 1024),
    };

    /// <summary>装好 v1，发布 v2 作为有效版本。</summary>
    private (PublishedVersion V1, PublishedVersion V2) InstallV1AndPublishV2()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        this.scenario.Install(v1);
        var v2 = this.scenario.Publish("1.1", V2Files(v1.Files));
        this.scenario.ClearRequests();
        return (v1, v2);
    }

    private void AssertGameMatches(PublishedVersion version)
    {
        foreach (var (path, content) in version.Files)
        {
            Assert.Equal(content, this.scenario.ReadGameFile(path));
        }

        Assert.Equal(version.Json, this.scenario.InstalledJson());
    }

    [Fact]
    public async Task UpdateRunsThroughExpectedStatesAndEndsUpToDate()
    {
        var (_, v2) = this.InstallV1AndPublishV2();
        this.scenario.WriteGameFile("unmanaged.txt", [9]);
        var updater = this.scenario.CreateUpdater();
        var recorder = new StateRecorder(updater);
        Assert.Equal(Idle, updater.Current.State);
        Assert.False(updater.CanStartGame);

        var checkedState = await updater.CheckAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpdateAvailable, checkedState.State);
        Assert.Equal([Checking, UpdateAvailable], recorder.States());
        Assert.False(updater.CanStartGame);
        Assert.Equal("1.0", checkedState.InstalledVersion);
        Assert.Equal("1.1", checkedState.TargetVersion);
        Assert.Equal(["ImagePacks2/a.NPK", "ImagePacks2/b.NPK", "ImagePacks2/c.NPK", "Script.pvf"], checkedState.Plan!.Downloads.Select(d => d.File.Path));
        Assert.Equal(["removed/old.dat"], checkedState.Plan.Deletes);
        recorder.Clear();

        var final = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        Assert.True(updater.CanStartGame);
        Assert.Equal([Downloading, Applying, Checking, UpToDate], recorder.States());
        Assert.All(recorder.Snapshots, snapshot => Assert.Equal(snapshot.State == UpToDate, snapshot.CanStartGame));
        var downloading = recorder.Snapshots.Where(snapshot => snapshot.State == Downloading && snapshot.Download is not null).ToList();
        Assert.NotEmpty(downloading);
        Assert.Equal(downloading[^1].Download!.TotalBytes, downloading[^1].Download!.DownloadedBytes);
        this.AssertGameMatches(v2);
        Assert.False(File.Exists(this.scenario.GamePath("removed/old.dat")));
        Assert.Equal([9], this.scenario.ReadGameFile("unmanaged.txt"));
        Assert.Empty(this.scenario.StagingFiles());

        // DNF.exe 未变，不下载。
        Assert.Empty(this.scenario.RequestsFor(v2.File("DNF.exe")));
    }

    [Fact]
    public async Task UpdateCannotStartFromOtherStates()
    {
        this.scenario.Publish("1.0", V1Files());
        this.scenario.WriteGameFile("DNF.exe", [1]);
        var updater = this.scenario.CreateUpdater();

        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.UpdateAsync(CancellationToken.None));
        Assert.Equal(NeedsRepair, (await updater.CheckAsync(CancellationToken.None)).State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.UpdateAsync(CancellationToken.None));
    }

    [Fact]
    public async Task PauseThenResumeContinuesWithRange()
    {
        var (_, v2) = this.InstallV1AndPublishV2();
        var updater = this.scenario.CreateUpdater(options: ContentScenario.FastOptions with { MaxConcurrency = 1 });
        await updater.CheckAsync(CancellationToken.None);
        this.scenario.Handler.HoldAfterBytes = 20_000;

        var running = updater.UpdateAsync(CancellationToken.None);
        await this.scenario.Handler.HoldReached.WaitAsync(Timeout);

        // 下载中不能开始其他操作。
        Assert.Equal(Downloading, updater.Current.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.CheckAsync(CancellationToken.None));
        updater.Pause();
        var paused = await running.WaitAsync(Timeout);

        Assert.Equal(Paused, paused.State);
        Assert.NotNull(paused.Plan);
        Assert.Equal(20_000, paused.Download!.DownloadedBytes);
        Assert.False(updater.CanStartGame);
        Assert.Equal("1.0", InstallState.Read(this.scenario.GameDirectory)!.Version);

        this.scenario.Handler.Release();
        var final = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        this.AssertGameMatches(v2);
        Assert.Contains(this.scenario.Requests, request => request.Range == "bytes=20000-");
    }

    [Fact]
    public async Task CallerCancellationLeavesResumablePausedState()
    {
        var (_, v2) = this.InstallV1AndPublishV2();
        var updater = this.scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);
        this.scenario.Handler.HoldAfterBytes = 10_000;
        using var cancellation = new CancellationTokenSource();

        var running = updater.UpdateAsync(cancellation.Token);
        await this.scenario.Handler.HoldReached.WaitAsync(Timeout);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Timeout));
        Assert.Equal(Paused, updater.Current.State);

        this.scenario.Handler.Release();
        Assert.Equal(UpToDate, (await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout)).State);
        this.AssertGameMatches(v2);
    }

    [Fact]
    public async Task GameRunningFailsRetryablyAndLeavesFilesAlone()
    {
        var (v1, v2) = this.InstallV1AndPublishV2();
        var probe = new StubProbe(running: true);
        var updater = this.scenario.CreateUpdater(probe);
        await updater.CheckAsync(CancellationToken.None);
        var before = this.scenario.GameSnapshot();

        var failed = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(Failed, failed.State);
        Assert.Equal(ApplyErrors.GameRunning, failed.ErrorCode);
        Assert.Equal(ApplyErrors.GameRunningMessage, failed.Message);
        Assert.True(failed.CanRetry);
        Assert.Equal(before, this.scenario.GameSnapshot());
        Assert.Equal(v1.Json, this.scenario.InstalledJson());

        // 关掉游戏后直接重试：staging 中的成品全部复用，不再请求 CDN。
        probe.Running = false;
        this.scenario.ClearRequests();
        var final = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        Assert.Empty(this.scenario.Requests);
        this.AssertGameMatches(v2);
    }

    [Fact]
    public async Task InterruptedApplyIsCompletedByCheckAndUpdateWithoutCdnRequests()
    {
        var (v1, v2) = this.InstallV1AndPublishV2();
        var updater = this.scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        // b.NPK 被独占：a.NPK 已移动到位后应用中断。
        ContentUpdaterSnapshot failed;
        using (new FileStream(this.scenario.GamePath("ImagePacks2/b.NPK"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            failed = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);
        }

        Assert.Equal(Failed, failed.State);
        Assert.Equal(ApplyErrors.ApplyFailed, failed.ErrorCode);
        Assert.Equal(v1.Json, this.scenario.InstalledJson());
        Assert.Equal(v2.Files["ImagePacks2/a.NPK"], this.scenario.ReadGameFile("ImagePacks2/a.NPK"));
        Assert.False(updater.CanStartGame);

        // 模拟重启：新的编排器重新检查，再更新。
        this.scenario.ClearRequests();
        var restarted = this.scenario.CreateUpdater();
        var check = await restarted.CheckAsync(CancellationToken.None).WaitAsync(Timeout);
        Assert.Equal(UpdateAvailable, check.State);
        Assert.Contains(check.Plan!.Downloads, download => download.File.Path == "ImagePacks2/a.NPK");

        var final = await restarted.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        Assert.Empty(this.scenario.Requests);
        this.AssertGameMatches(v2);
    }

    /// <summary>检查得到计划、下载完，然后应用到第 <paramref name="stopAfter"/> 个文件时中断（0 表示改动第一个文件前）。</summary>
    private async Task ApplyInterruptedAsync(int stopAfter)
    {
        var check = await this.scenario.CreateUpdater().CheckAsync(CancellationToken.None).WaitAsync(Timeout);
        Assert.Equal(UpdateAvailable, check.State);
        var plan = check.Plan!;
        var download = await this.scenario.CreateDownloader()
            .RunAsync(this.scenario.GameDirectory, plan.Downloads, null, CancellationToken.None).WaitAsync(Timeout);
        Assert.Equal(DownloadOutcome.Completed, download.Outcome);
        using var cancellation = new CancellationTokenSource();
        if (stopAfter == 0)
        {
            cancellation.Cancel();
        }

        var progress = new RecordingProgress<ApplyProgress>(report =>
        {
            if (report.AppliedFiles == stopAfter)
            {
                cancellation.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new ContentApplier(new StubProbe()).ApplyAsync(this.scenario.GameDirectory, plan, progress, cancellation.Token));
    }

    /// <summary>游戏目录（不含 <c>.dnfupdate</c>）与某个版本加上额外文件完全一致。</summary>
    private void AssertExactly(PublishedVersion version, params string[] extra)
    {
        var expected = version.Files.Keys.Concat(extra).Order(StringComparer.Ordinal).ToList();
        var actual = Directory.EnumerateFiles(this.scenario.GameDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(this.scenario.GameDirectory, path).Replace('\\', '/'))
            .Where(path => !path.StartsWith(".dnfupdate/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expected, actual);
        this.AssertGameMatches(version);
        Assert.Equal(PendingApply.None, InstallState.ReadPending(this.scenario.GameDirectory));
    }

    [Fact]
    public async Task TargetChangingAfterInterruptedApplyStillEndsExactlyOnNewTarget()
    {
        var shared = ReleaseWorkspace.Random(8 * 1024);
        var a1 = ReleaseWorkspace.Random(8 * 1024);
        var b1 = ReleaseWorkspace.Random(8 * 1024);
        var v1 = this.scenario.Publish("1.0", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = ReleaseWorkspace.Random(4096),
            ["a.dat"] = a1,
            ["b.dat"] = b1,
            ["same.dat"] = shared,
        });
        this.scenario.Install(v1);
        this.scenario.WriteGameFile("unmanaged.txt", [1]);

        // v2：a 变更、b 删除、新增 c。应用完全部移动与删除后、提交前中断。
        this.scenario.Publish("1.1", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = ReleaseWorkspace.Random(4096),
            ["a.dat"] = ReleaseWorkspace.Random(8 * 1024),
            ["c.dat"] = ReleaseWorkspace.Random(8 * 1024),
            ["same.dat"] = shared,
        });
        await this.ApplyInterruptedAsync(stopAfter: 4);
        Assert.Equal(v1.Json, this.scenario.InstalledJson());
        Assert.False(File.Exists(this.scenario.GamePath("b.dat")));
        Assert.True(File.Exists(this.scenario.GamePath("c.dat")));

        // 恢复前有效版本变成 v3：a、b 回到 v1 的内容，c 不存在。只比 installed（v1）会漏掉这三处。
        var v3 = this.scenario.Publish("1.2", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = ReleaseWorkspace.Random(4096),
            ["a.dat"] = a1,
            ["b.dat"] = b1,
            ["same.dat"] = shared,
        });
        var updater = this.scenario.CreateUpdater();
        Assert.Equal(UpdateAvailable, (await updater.CheckAsync(CancellationToken.None).WaitAsync(Timeout)).State);

        var final = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        this.AssertExactly(v3, "unmanaged.txt");
    }

    [Fact]
    public async Task TwoInterruptedAppliesAreBothRemembered()
    {
        var a1 = ReleaseWorkspace.Random(8 * 1024);
        var v1 = this.scenario.Publish("1.0", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = ReleaseWorkspace.Random(4096),
            ["z/a.dat"] = a1,
        });
        this.scenario.Install(v1);

        // v2 改了 a：应用完后、提交前中断，a 已是 v2 的内容。
        this.scenario.Publish("1.1", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = ReleaseWorkspace.Random(4096),
            ["z/a.dat"] = ReleaseWorkspace.Random(8 * 1024),
        });
        await this.ApplyInterruptedAsync(stopAfter: 2);

        // v3 的 a 回到 v1：应用只移动了第一个文件（PVF）就中断，a 仍是 v2 的内容。
        this.scenario.Publish("1.2", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = ReleaseWorkspace.Random(4096),
            ["z/a.dat"] = a1,
        });
        await this.ApplyInterruptedAsync(stopAfter: 1);
        Assert.NotEqual(a1, this.scenario.ReadGameFile("z/a.dat"));

        // v4 与 v3 内容相同：只靠 installed（v1）与最新的 applying（v3）都看不出 a 需要恢复，必须记得 v2。
        var v4 = this.scenario.Publish("1.3", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = ReleaseWorkspace.Random(4096),
            ["z/a.dat"] = a1,
        });
        var updater = this.scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None).WaitAsync(Timeout);
        var final = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        this.AssertExactly(v4);
    }

    [Fact]
    public async Task RepairClearsPendingRecords()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        this.scenario.Install(v1);
        this.scenario.Publish("1.1", V2Files(v1.Files));
        await this.ApplyInterruptedAsync(stopAfter: 1);
        Assert.NotEqual(PendingApply.None, InstallState.ReadPending(this.scenario.GameDirectory));
        var v3 = this.scenario.Publish("1.2", V1Files());

        var final = await this.scenario.CreateUpdater().RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        this.AssertExactly(v3);
    }

    [Fact]
    public async Task MissingObjectFailsUntilRecheckedAfterRestore()
    {
        var (v1, v2) = this.InstallV1AndPublishV2();
        var objectPath = this.scenario.ObjectPath(v2.File("ImagePacks2/c.NPK"));
        var saved = File.ReadAllBytes(objectPath);
        File.Delete(objectPath);
        var updater = this.scenario.CreateUpdater();
        await updater.CheckAsync(CancellationToken.None);

        var failed = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(Failed, failed.State);
        Assert.Equal(DownloadErrors.ObjectMissing, failed.ErrorCode);
        Assert.Equal("更新文件已变化，请重新检查更新", failed.Message);
        Assert.False(failed.CanRetry);
        Assert.Null(failed.Plan);
        Assert.Equal(v1.Json, this.scenario.InstalledJson());
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.UpdateAsync(CancellationToken.None));

        File.WriteAllBytes(objectPath, saved);
        Assert.Equal(UpdateAvailable, (await updater.CheckAsync(CancellationToken.None).WaitAsync(Timeout)).State);
        var final = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        this.AssertGameMatches(v2);
    }

    [Fact]
    public async Task DownloadFailureIsRetryable()
    {
        var (_, v2) = this.InstallV1AndPublishV2();
        var updater = this.scenario.CreateUpdater(options: ContentScenario.FastOptions with { MaxConcurrency = 1 });
        await updater.CheckAsync(CancellationToken.None);
        this.scenario.Handler.FailNext(4);

        var failed = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(Failed, failed.State);
        Assert.Equal(DownloadErrors.DownloadFailed, failed.ErrorCode);
        Assert.True(failed.CanRetry);

        Assert.Equal(UpToDate, (await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout)).State);
        this.AssertGameMatches(v2);
    }

    [Fact]
    public async Task ModifiedPvfBlocksGameUntilUpdated()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        this.scenario.Install(v1);
        var updater = this.scenario.CreateUpdater();
        Assert.Equal(UpToDate, (await updater.CheckAsync(CancellationToken.None)).State);
        Assert.True(updater.CanStartGame);

        this.scenario.WriteGameFile("Script.pvf", ReleaseWorkspace.Random(1000));
        var check = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateAvailable, check.State);
        Assert.True(check.Plan!.PvfMismatch);
        Assert.Equal(["Script.pvf"], check.Plan.Downloads.Select(d => d.File.Path));
        Assert.False(updater.CanStartGame);

        Assert.Equal(UpToDate, (await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout)).State);
        Assert.True(updater.CanStartGame);
        Assert.Equal(v1.Files["Script.pvf"], this.scenario.ReadGameFile("Script.pvf"));
    }

    [Fact]
    public async Task RepairRestoresManagedFilesAndRewritesInstallState()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        this.scenario.Install(v1);
        File.Delete(this.scenario.GamePath("ImagePacks2/a.NPK"));
        this.scenario.WriteGameFile("ImagePacks2/b.NPK", ReleaseWorkspace.Random(48 * 1024));
        this.scenario.WriteGameFile("Script.pvf", ReleaseWorkspace.Random(2000));
        this.scenario.WriteGameFile("ImagePacks2/mod.NPK", [7, 7, 7]);

        // 同一版本、格式不同的 installed.json：修复后应被重写为网关原文。
        File.WriteAllText(InstallState.GetPath(this.scenario.GameDirectory), "\n" + v1.Json + "\n");
        var updater = this.scenario.CreateUpdater();
        var recorder = new StateRecorder(updater);

        var final = await updater.RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        Assert.True(updater.CanStartGame);
        Assert.Equal([Checking, Scanning, Downloading, Applying, Checking, UpToDate], recorder.States());
        var scans = recorder.Snapshots.Where(snapshot => snapshot.Scan is not null).Select(snapshot => snapshot.Scan!).ToList();
        Assert.Equal(v1.Manifest.Files.Count, scans[^1].ScannedFiles);
        var plan = recorder.Snapshots.First(snapshot => snapshot.State == Downloading).Plan!;
        Assert.True(plan.IsRepair);
        Assert.Equal(["ImagePacks2/a.NPK", "ImagePacks2/b.NPK", "Script.pvf"], plan.Downloads.Select(d => d.File.Path).Order(StringComparer.Ordinal));
        this.AssertGameMatches(v1);
        Assert.Equal([7, 7, 7], this.scenario.ReadGameFile("ImagePacks2/mod.NPK"));
    }

    [Fact]
    public async Task RepairWithoutInstallStateWritesIt()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        foreach (var (path, content) in v1.Files.Where(pair => pair.Key != "ImagePacks2/b.NPK"))
        {
            this.scenario.WriteGameFile(path, content);
        }

        var updater = this.scenario.CreateUpdater();
        var check = await updater.CheckAsync(CancellationToken.None);
        Assert.Equal(NeedsRepair, check.State);
        Assert.False(updater.CanStartGame);
        this.scenario.ClearRequests();

        var final = await updater.RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        this.AssertGameMatches(v1);
        Assert.Single(this.scenario.Requests);
    }

    [Fact]
    public async Task RepairWithNothingToFixStillRewritesInstallState()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        foreach (var (path, content) in v1.Files)
        {
            this.scenario.WriteGameFile(path, content);
        }

        var updater = this.scenario.CreateUpdater();
        var recorder = new StateRecorder(updater);

        var final = await updater.RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        Assert.Equal([Checking, Scanning, Applying, Checking, UpToDate], recorder.States());
        Assert.Equal(v1.Json, this.scenario.InstalledJson());
        Assert.DoesNotContain(this.scenario.Requests, request => request.Path.StartsWith("/objects/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CheckFailuresMapToStates()
    {
        var notConfigured = new ContentUpdater(
            this.scenario.GameDirectory,
            new ContentUpdateChecker(this.scenario.Gateway.CreateClient(), UpdateTrust.NotConfigured),
            this.scenario.CreateDownloader(),
            new ContentApplier(new StubProbe()));
        Assert.Equal(TrustNotConfigured, (await notConfigured.CheckAsync(CancellationToken.None)).State);
        Assert.Equal(TrustNotConfigured, (await notConfigured.RepairAsync(CancellationToken.None)).State);

        var updater = this.scenario.CreateUpdater();
        this.scenario.Serve(null);
        var noVersion = await updater.CheckAsync(CancellationToken.None);
        Assert.Equal(NoRemoteVersion, noVersion.State);
        Assert.Equal("no_version", noVersion.ErrorCode);

        var other = Ed25519KeyPair.Generate();
        var v1 = this.scenario.Publish("1.0", V1Files());
        var forged = new Ed25519Signer(other.PrivateKey).Sign(v1.Json);
        this.scenario.Serve(forged);
        var invalid = await updater.CheckAsync(CancellationToken.None);
        Assert.Equal(InvalidManifest, invalid.State);
        Assert.Equal("invalid_signature", invalid.ErrorCode);
        Assert.Equal(ContentCheckResult.InvalidSignatureMessage, invalid.Message);
        Assert.False(updater.CanStartGame);

        var unreachable = new ContentUpdater(
            this.scenario.GameDirectory,
            new ContentUpdateChecker(new StubGatewayHandler(_ => throw new HttpRequestException("down")).CreateClient(), this.scenario.Trust),
            this.scenario.CreateDownloader(),
            new ContentApplier(new StubProbe()));
        var gatewayError = await unreachable.CheckAsync(CancellationToken.None);
        Assert.Equal(GatewayError, gatewayError.State);
        Assert.Equal(GatewayClientErrors.NetworkError, gatewayError.ErrorCode);
    }

    [Fact]
    public void RateLimitIsForwardedToDownloader()
    {
        var updater = this.scenario.CreateUpdater();

        updater.SetRateLimit(512 * 1024);

        Assert.Equal(512 * 1024, updater.RateLimit);
    }

    [Fact]
    public async Task DirectoryWithoutGameFilesIsNotGameDirectoryAndRepairDoesNotScan()
    {
        this.scenario.Publish("1.0", V1Files());
        var updater = this.scenario.CreateUpdater();
        var recorder = new StateRecorder(updater);

        Assert.Equal(NotGameDirectory, (await updater.CheckAsync(CancellationToken.None)).State);
        var final = await updater.RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(NotGameDirectory, final.State);
        Assert.DoesNotContain(Scanning, recorder.States());
        Assert.False(updater.CanStartGame);
        Assert.DoesNotContain(this.scenario.Requests, request => request.Path.StartsWith("/objects/", StringComparison.Ordinal));
        Assert.Null(this.scenario.InstalledJson());
    }

    [Fact]
    public async Task RebuildOverTheLimitRefusesToDownload()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        this.scenario.WriteGameFile("DNF.exe", v1.Files["DNF.exe"]);
        var updater = this.scenario.CreateUpdater(downloadLimitBytes: 10_000);
        this.scenario.ClearRequests();

        var scanned = await updater.RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(ContentUpdaterState.DownloadTooLarge, scanned.State);
        Assert.Equal(ContentUpdater.DownloadTooLargeMessage(10_000), scanned.Message);
        Assert.True(scanned.Plan!.IsRepair);
        Assert.True(scanned.Plan.TotalDownloadBytes > 10_000);
        Assert.DoesNotContain(scanned.Plan.Downloads, download => download.File.Path == "DNF.exe");
        Assert.False(updater.CanStartGame);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.UpdateAsync(CancellationToken.None));
        Assert.Equal(ContentUpdaterState.DownloadTooLarge, updater.Current.State);
        Assert.Null(this.scenario.InstalledJson());
        Assert.DoesNotContain(this.scenario.Requests, request => request.Path.StartsWith("/objects/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VersionUpdateOverTheLimitRefusesToDownload()
    {
        var (v1, _) = this.InstallV1AndPublishV2();
        var updater = this.scenario.CreateUpdater(downloadLimitBytes: 10_000);

        var checkedState = await updater.CheckAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(ContentUpdaterState.DownloadTooLarge, checkedState.State);
        Assert.Equal(ContentUpdater.DownloadTooLargeMessage(10_000), checkedState.Message);
        Assert.False(checkedState.Plan!.IsRepair);
        Assert.True(checkedState.Plan.TotalDownloadBytes > 10_000);
        Assert.Equal("1.0", checkedState.InstalledVersion);
        Assert.Equal("1.1", checkedState.TargetVersion);
        Assert.False(updater.CanStartGame);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.UpdateAsync(CancellationToken.None));
        Assert.Equal(ContentUpdaterState.DownloadTooLarge, updater.Current.State);
        Assert.Equal(v1.Json, this.scenario.InstalledJson());
        Assert.DoesNotContain(this.scenario.Requests, request => request.Path.StartsWith("/objects/", StringComparison.Ordinal));
        Assert.Empty(this.scenario.StagingFiles());
    }

    [Fact]
    public async Task VersionUpdateExactlyAtTheLimitIsAllowed()
    {
        var (_, v2) = this.InstallV1AndPublishV2();
        var probe = await this.scenario.CreateUpdater().CheckAsync(CancellationToken.None).WaitAsync(Timeout);
        var updater = this.scenario.CreateUpdater(downloadLimitBytes: probe.Plan!.TotalDownloadBytes);

        Assert.Equal(UpdateAvailable, (await updater.CheckAsync(CancellationToken.None).WaitAsync(Timeout)).State);
        Assert.Equal(UpToDate, (await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout)).State);
        this.AssertGameMatches(v2);
    }

    [Fact]
    public void DefaultDownloadLimitIs500MiB()
    {
        Assert.Equal(500L * 1024 * 1024, ContentUpdater.DefaultDownloadLimitBytes);
        Assert.Equal("超过 500 MB，启动器不提供下载，请从网盘下载完整客户端。", ContentUpdater.DownloadTooLargeMessage(ContentUpdater.DefaultDownloadLimitBytes));
    }

    [Fact]
    public async Task CancelledRebuildKeepsHashCacheAndFinishedRebuildDeletesIt()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        foreach (var (path, content) in v1.Files)
        {
            this.scenario.WriteGameFile(path, content);
        }

        // 直接驱动扫描：第一个文件算完就取消（编排器的扫描进度有节流，小文件来不及取消）。
        var check = await new ContentUpdateChecker(this.scenario.Gateway.CreateClient(), this.scenario.Trust)
            .CheckAsync(this.scenario.GameDirectory, CancellationToken.None);
        using (var cancel = new CancellationTokenSource())
        {
            var progress = new CancelAfterFirstFile(cancel);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ContentRepairPlanner().PlanAsync(
                this.scenario.GameDirectory,
                check.Target!,
                installed: null,
                pending: [],
                RepairHashCache.Load(this.scenario.GameDirectory),
                progress,
                cancel.Token));
        }

        var cache = RepairHashCache.Load(this.scenario.GameDirectory);
        Assert.InRange(cache.Count, 1, v1.Files.Count - 1);

        var final = await this.scenario.CreateUpdater().RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        Assert.Equal(v1.Json, this.scenario.InstalledJson());
        Assert.False(File.Exists(RepairHashCache.GetPath(this.scenario.GameDirectory)));
    }

    [Fact]
    public async Task RebuildTrustsCacheForUnchangedSizeAndWriteTime()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        foreach (var (path, content) in v1.Files)
        {
            this.scenario.WriteGameFile(path, content);
        }

        this.CacheThenTamper(v1, "ImagePacks2/a.NPK");
        this.scenario.ClearRequests();

        var final = await this.scenario.CreateUpdater().RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        // 大小与写入时间都没变，重建按缓存认为它一致，不下载（缓存的约定：只用来续算被打断的重建）。
        Assert.Equal(UpToDate, final.State);
        Assert.DoesNotContain(this.scenario.Requests, request => request.Path.StartsWith("/objects/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepairWithInstallStateIgnoresCache()
    {
        var v1 = this.scenario.Publish("1.0", V1Files());
        this.scenario.Install(v1);
        this.CacheThenTamper(v1, "ImagePacks2/a.NPK");

        var final = await this.scenario.CreateUpdater().RepairAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(UpToDate, final.State);
        this.AssertGameMatches(v1);
    }

    private sealed class CancelAfterFirstFile(CancellationTokenSource cancel) : IProgress<RepairScanProgress>
    {
        public void Report(RepairScanProgress value)
        {
            if (value.ScannedFiles > 0)
            {
                cancel.Cancel();
            }
        }
    }

    /// <summary>把文件的正确 sha256 写进哈希缓存，再换成同样大小的其他内容并恢复写入时间。</summary>
    private void CacheThenTamper(PublishedVersion version, string path)
    {
        var fullPath = this.scenario.GamePath(path);
        var info = new FileInfo(fullPath);
        var lastWrite = info.LastWriteTimeUtc;
        var cache = RepairHashCache.Load(this.scenario.GameDirectory);
        cache.Set(path, info.Length, lastWrite, version.File(path).Sha256);
        cache.Save();

        File.WriteAllBytes(fullPath, ReleaseWorkspace.Random((int)info.Length));
        File.SetLastWriteTimeUtc(fullPath, lastWrite);
    }

    [Fact]
    public async Task QuotaExceededFailsWithoutOfferingARetry()
    {
        var (_, _) = this.InstallV1AndPublishV2();
        var updater = new ContentUpdater(
            this.scenario.GameDirectory,
            new ContentUpdateChecker(this.scenario.Gateway.CreateClient(), this.scenario.Trust),
            this.scenario.CreateDownloader(),
            new ContentApplier(new StubProbe()),
            links: _ => new QuotaLinks());
        Assert.Equal(UpdateAvailable, (await updater.CheckAsync(CancellationToken.None)).State);

        var final = await updater.UpdateAsync(CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(Failed, final.State);
        Assert.Equal(DownloadErrors.QuotaExceeded, final.ErrorCode);
        Assert.Equal("本月的更新流量已用完", final.Message);
        Assert.False(final.CanRetry);
    }

    private sealed class QuotaLinks : IObjectLinkSource
    {
        public Task<Uri> GetAsync(PlannedDownload download, CancellationToken cancellationToken) =>
            throw new DownloadLinkException(DownloadErrors.QuotaExceeded, "本月的更新流量已用完");

        public void Invalidate(PlannedDownload download)
        {
        }
    }
}
