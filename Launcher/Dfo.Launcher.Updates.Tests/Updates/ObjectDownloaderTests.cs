using System.Diagnostics;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Tests.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>AC-034：并发、断点续传、暂停与继续、限速、重试、校验与解压。对象由发布工具生成，经 MockCdn 下载。</summary>
public sealed class ObjectDownloaderTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private ContentScenario scenario = null!;

    public async Task InitializeAsync() => this.scenario = await ContentScenario.StartAsync();

    public async Task DisposeAsync() => await this.scenario.DisposeAsync();

    private async Task<DownloadResult> RunAsync(ObjectDownloader downloader, IReadOnlyList<PlannedDownload> downloads, IProgress<DownloadProgress>? progress = null) =>
        await downloader.RunAsync(this.scenario.GameDirectory, downloads, progress, CancellationToken.None).WaitAsync(Timeout);

    [Fact]
    public void DefaultOptionsMatchTheSpec()
    {
        var options = new ObjectDownloaderOptions();

        Assert.Equal(4, options.MaxConcurrency);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], options.RetryDelays);
        Assert.Equal(0, options.RateLimitBytesPerSecond);
        Assert.Equal(TimeSpan.FromMilliseconds(250), options.ProgressInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(500), options.ResumeDelay);
        Assert.Equal(50, options.MaxResumesPerFile);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ObjectDownloader(this.scenario.Http, options with { MaxConcurrency = 5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ObjectDownloader(this.scenario.Http, options with { MaxConcurrency = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ObjectDownloader(this.scenario.Http, options with { ResumeDelay = TimeSpan.FromMilliseconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ObjectDownloader(this.scenario.Http, options with { MaxResumesPerFile = -1 }));
    }

    [Fact]
    public async Task DownloadsVerifiesAndStagesEveryObjectOnce()
    {
        var shared = ReleaseWorkspace.Random(4096);
        var compressible = ReleaseWorkspace.Compressible(200 * 1024, "z");
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]>
        {
            ["Script.pvf"] = compressible,
            ["DNF.exe"] = ReleaseWorkspace.Random(64 * 1024),
            ["a/same.dat"] = shared,
            ["b/same.dat"] = shared,
            ["empty.dat"] = [],
        });
        Assert.NotNull(version.File("Script.pvf").Zsize);
        var progress = new RecordingProgress<DownloadProgress>();

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads(), progress);

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Null(result.ErrorCode);
        foreach (var file in version.Manifest.Files)
        {
            Assert.Equal(version.Files[file.Path], File.ReadAllBytes(this.scenario.StagedPath(file)));
        }

        // 同一个 sha256 只下载一次；下载器不碰游戏文件。
        Assert.Single(this.scenario.RequestsFor(version.File("a/same.dat")));
        Assert.Equal(4, this.scenario.StagingFiles().Count);
        Assert.Equal([".dnfupdate"], this.scenario.GameSnapshot().Keys);
        var last = progress.Reports[^1];
        Assert.Equal(result.Progress, last);
        Assert.Equal(4, last.TotalFiles);
        Assert.Equal(4, last.CompletedFiles);
        Assert.Equal(last.TotalBytes, last.DownloadedBytes);
        Assert.Equal(
            version.Manifest.Files.DistinctBy(file => file.Sha256).Sum(file => file.Zsize ?? file.Size),
            last.TotalBytes);
        Assert.Equal(TimeSpan.Zero, last.Remaining);
    }

    [Fact]
    public async Task CompressedObjectIsDecompressedBeforeHashing()
    {
        var content = ReleaseWorkspace.Compressible(512 * 1024, "pvf");
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["Script.pvf"] = content });
        var file = version.File("Script.pvf");
        Assert.True(file.Zsize < file.Size);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(file)));
        Assert.Equal(file.Zsize, result.Progress.TotalBytes);
        Assert.Equal([file.Sha256], this.scenario.StagingFiles());
    }

    [Fact]
    public async Task ConcurrentRequestsNeverExceedFour()
    {
        var files = Enumerable.Range(0, 12).ToDictionary(i => $"ImagePacks2/{i:D2}.NPK", _ => ReleaseWorkspace.Random(48 * 1024));
        var version = this.scenario.Publish("1.0", files);
        this.scenario.Handler.ReadDelay = TimeSpan.FromMilliseconds(20);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.InRange(this.scenario.Handler.MaxInFlight, 2, 4);
        Assert.Equal(12, this.scenario.Requests.Count);
    }

    [Fact]
    public async Task ConcurrencyCanBeConfiguredLower()
    {
        var files = Enumerable.Range(0, 6).ToDictionary(i => $"f{i}.dat", _ => ReleaseWorkspace.Random(32 * 1024));
        var version = this.scenario.Publish("1.0", files);
        this.scenario.Handler.ReadDelay = TimeSpan.FromMilliseconds(10);

        var result = await this.RunAsync(
            this.scenario.CreateDownloader(ContentScenario.FastOptions with { MaxConcurrency = 1 }),
            version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(1, this.scenario.Handler.MaxInFlight);
    }

    [Fact]
    public async Task PauseKeepsPartAndResumeUsesRangeFromItsLength()
    {
        var content = ReleaseWorkspace.Random(256 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        var file = version.File("DNF.exe");
        this.scenario.Handler.HoldAfterBytes = 100_000;
        var downloader = this.scenario.CreateDownloader();

        var running = downloader.RunAsync(this.scenario.GameDirectory, version.AllDownloads(), null, CancellationToken.None);
        await this.scenario.Handler.HoldReached.WaitAsync(Timeout);
        downloader.Pause();
        var paused = await running.WaitAsync(Timeout);

        Assert.Equal(DownloadOutcome.Paused, paused.Outcome);
        Assert.Equal(100_000, new FileInfo(this.scenario.PartPath(file)).Length);
        Assert.Equal(100_000, paused.Progress.DownloadedBytes);
        Assert.DoesNotContain(file.Sha256, this.scenario.StagingFiles());

        this.scenario.Handler.Release();
        var progress = new RecordingProgress<DownloadProgress>();
        var resumed = await this.RunAsync(downloader, version.AllDownloads(), progress);

        Assert.Equal(DownloadOutcome.Completed, resumed.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(file)));
        Assert.False(File.Exists(this.scenario.PartPath(file)));
        var requests = this.scenario.RequestsFor(file);
        Assert.Equal(2, requests.Count);
        Assert.Null(requests[0].Range);
        Assert.Equal("bytes=100000-", requests[1].Range);
        Assert.Equal(206, requests[1].StatusCode);

        // 续传前已有的部分计入已下载字节。
        Assert.Equal(100_000, progress.Reports[0].DownloadedBytes);
    }

    [Fact]
    public async Task NewDownloaderInstanceResumesFromPartOnDisk()
    {
        var content = ReleaseWorkspace.Random(200 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        var file = version.File("DNF.exe");
        this.scenario.Handler.HoldAfterBytes = 65_536;
        var first = this.scenario.CreateDownloader();
        var running = first.RunAsync(this.scenario.GameDirectory, version.AllDownloads(), null, CancellationToken.None);
        await this.scenario.Handler.HoldReached.WaitAsync(Timeout);
        first.Pause();
        Assert.Equal(DownloadOutcome.Paused, (await running.WaitAsync(Timeout)).Outcome);
        this.scenario.Handler.Release();

        // 模拟进程重启：新的 HttpClient（新的连接池）与下载器，只有磁盘上的 .part。
        using var handler = new CdnHandler();
        using var http = new HttpClient(handler);
        var restarted = new ObjectDownloader(http, ContentScenario.FastOptions);
        var result = await this.RunAsync(restarted, version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(file)));
        var request = Assert.Single(handler.Sent);
        Assert.Equal("bytes=65536-", request.Range);
        Assert.Equal(206, request.StatusCode);
    }

    [Fact]
    public async Task CompletePartGets416AndIsVerifiedWithoutDownloadingAgain()
    {
        var content = ReleaseWorkspace.Random(40 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        var file = version.File("DNF.exe");
        Directory.CreateDirectory(this.scenario.StagingDirectory);
        File.WriteAllBytes(this.scenario.PartPath(file), content);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(file)));
        var request = Assert.Single(this.scenario.RequestsFor(file));
        Assert.Equal($"bytes={content.Length}-", request.Range);
        Assert.Equal(416, request.StatusCode);
    }

    [Fact]
    public async Task ServerIgnoringRangeRestartsFromScratch()
    {
        var content = ReleaseWorkspace.Random(40 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        var file = version.File("DNF.exe");
        Directory.CreateDirectory(this.scenario.StagingDirectory);
        File.WriteAllBytes(this.scenario.PartPath(file), ReleaseWorkspace.Random(1000)); // 不是对象前缀的垃圾
        this.scenario.Handler.StripRange = true;

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(file)));
        Assert.Equal(200, Assert.Single(this.scenario.RequestsFor(file)).StatusCode);
    }

    [Fact]
    public async Task RateLimitBoundsThroughput()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(768 * 1024) });
        var downloader = this.scenario.CreateDownloader(ContentScenario.FastOptions with { RateLimitBytesPerSecond = 256 * 1024 });

        var stopwatch = Stopwatch.StartNew();
        var result = await this.RunAsync(downloader, version.AllDownloads());
        stopwatch.Stop();

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(256 * 1024, downloader.RateLimit);

        // 理论约 3 秒，阈值放宽到 2.5 秒避免不稳定。
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(2.5), $"耗时 {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task RateLimitChangeTakesEffectWhileRunning()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(1024 * 1024) });
        var downloader = this.scenario.CreateDownloader(ContentScenario.FastOptions with { RateLimitBytesPerSecond = 32 * 1024 });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new RecordingProgress<DownloadProgress>(report =>
        {
            if (report.DownloadedBytes > 0)
            {
                started.TrySetResult();
            }
        });

        var stopwatch = Stopwatch.StartNew();
        var running = downloader.RunAsync(this.scenario.GameDirectory, version.AllDownloads(), progress, CancellationToken.None);
        await started.Task.WaitAsync(Timeout);
        downloader.SetRateLimit(0);
        var result = await running.WaitAsync(Timeout);
        stopwatch.Stop();

        // 按 32 KB/s 需要 30 秒以上；取消限速后应很快完成。
        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"耗时 {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task TwoInjectedFailuresAreRetriedToSuccess()
    {
        var content = ReleaseWorkspace.Random(16 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        this.scenario.Handler.FailNext(2);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(version.File("DNF.exe"))));
    }

    [Fact]
    public async Task ThreeInjectedFailuresAreRetriedToSuccess()
    {
        var content = ReleaseWorkspace.Random(16 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        this.scenario.Handler.FailNext(3);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(version.File("DNF.exe"))));
    }

    [Fact]
    public async Task InterruptionsWithProgressDoNotCountAsFailures()
    {
        // 6 次断线都已收到新数据：每次都续传，不计失败；按 3 次重试的上限本会报错。
        var content = ReleaseWorkspace.Random(160 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        var file = version.File("DNF.exe");
        this.scenario.Handler.BreakNextBodies(6, 16 * 1024);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(file)));

        // 按发出顺序：第一次不带 Range，之后每次从上次断开处续传。
        Assert.Equal(
            [null, .. Enumerable.Range(1, 6).Select(i => $"bytes={i * 16 * 1024}-")],
            this.scenario.RequestsFor(file).Select(request => request.Range));
    }

    [Fact]
    public async Task ResumeWaitsForConfiguredDelay()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(64 * 1024) });
        this.scenario.Handler.BreakNextBodies(2, 16 * 1024);
        var downloader = this.scenario.CreateDownloader(ContentScenario.FastOptions with { ResumeDelay = TimeSpan.FromMilliseconds(300) });

        var stopwatch = Stopwatch.StartNew();
        var result = await this.RunAsync(downloader, version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(3, this.scenario.Requests.Count);
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(500), $"耗时 {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task InterruptionsWithProgressBeyondTheLimitCountAsFailures()
    {
        // 上限设为 2：前 2 次有进展的断线续传，之后每次断线都计失败；3 次重试用尽后报错。
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(256 * 1024) });
        var file = version.File("DNF.exe");
        this.scenario.Handler.BreakNextBodies(100, 16 * 1024);
        var downloader = this.scenario.CreateDownloader(ContentScenario.FastOptions with { MaxResumesPerFile = 2 });

        var result = await this.RunAsync(downloader, version.AllDownloads());

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(DownloadErrors.DownloadFailed, result.ErrorCode);
        Assert.Equal("DNF.exe", result.FailedPath);

        // 2 次续传 + 第 3 次起计失败（3 次重试，共 4 次失败）：6 次请求，每次都有进展、都从断开处续传。
        Assert.Equal(
            [null, .. Enumerable.Range(1, 5).Select(i => $"bytes={i * 16 * 1024}-")],
            this.scenario.RequestsFor(file).Select(request => request.Range));
        Assert.Equal(6 * 16 * 1024, new FileInfo(this.scenario.PartPath(file)).Length);
    }

    [Fact]
    public async Task InterruptionsWithoutProgressCountAsFailures()
    {
        // 服务器忽略 Range、每次从头给 16 KB 就断：.part 不再变长，按失败计，重试用尽后报错。
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(64 * 1024) });
        this.scenario.Handler.StripRange = true;
        this.scenario.Handler.BreakNextBodies(100, 16 * 1024);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(DownloadErrors.DownloadFailed, result.ErrorCode);
        Assert.Equal(5, this.scenario.Requests.Count); // 第一次有进展，之后 4 次都没有
    }

    [Fact]
    public async Task RateLimitWaitDoesNotCountTowardsReadTimeout()
    {
        // 每块 16 KB、限速 16 KB/s：每块要等约 1 秒，远超 200ms 的读取超时；超时只应计读取本身。
        var content = ReleaseWorkspace.Random(48 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        var file = version.File("DNF.exe");
        var downloader = this.scenario.CreateDownloader(ContentScenario.FastOptions with
        {
            ReadTimeout = TimeSpan.FromMilliseconds(200),
            RateLimitBytesPerSecond = 16 * 1024,
        });

        var result = await this.RunAsync(downloader, version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(content, File.ReadAllBytes(this.scenario.StagedPath(file)));
        Assert.Single(this.scenario.RequestsFor(file));
    }

    [Fact]
    public async Task FourInjectedFailuresReportDownloadFailedWithPath()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["ImagePacks2/a.NPK"] = ReleaseWorkspace.Random(16 * 1024) });
        this.scenario.Handler.FailNext(4);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(DownloadErrors.DownloadFailed, result.ErrorCode);
        Assert.Equal("ImagePacks2/a.NPK", result.FailedPath);
        Assert.Contains("ImagePacks2/a.NPK", result.Message, StringComparison.Ordinal);
        Assert.Empty(this.scenario.Requests);
    }

    [Fact]
    public async Task RetriesWaitForConfiguredBackoff()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(1024) });
        this.scenario.Handler.FailNext(2);
        var downloader = this.scenario.CreateDownloader(ContentScenario.FastOptions with
        {
            RetryDelays = [TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300)],
        });

        var stopwatch = Stopwatch.StartNew();
        var result = await this.RunAsync(downloader, version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(500), $"耗时 {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task TamperedObjectFailsAfterRetriesAndNeverBecomesStaged()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(16 * 1024) });
        var file = version.File("DNF.exe");
        File.WriteAllBytes(this.scenario.ObjectPath(file), ReleaseWorkspace.Random(16 * 1024)); // 长度相同、内容不同

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(DownloadErrors.DownloadFailed, result.ErrorCode);
        Assert.Equal("DNF.exe", result.FailedPath);
        Assert.Empty(this.scenario.StagingFiles());

        // 每次哈希不符都丢掉 .part 从头下载：共 4 次，都不带 Range。
        var requests = this.scenario.RequestsFor(file);
        Assert.Equal(4, requests.Count);
        Assert.All(requests, request => Assert.Null(request.Range));
    }

    [Fact]
    public async Task TamperedCompressedObjectIsRejected()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["Script.pvf"] = ReleaseWorkspace.Compressible(100 * 1024, "p") });
        var file = version.File("Script.pvf");
        var stored = File.ReadAllBytes(this.scenario.ObjectPath(file));
        stored[stored.Length / 2] ^= 0xFF;
        File.WriteAllBytes(this.scenario.ObjectPath(file), stored);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(DownloadErrors.DownloadFailed, result.ErrorCode);
        Assert.Empty(this.scenario.StagingFiles());
    }

    [Fact]
    public async Task MissingObjectStopsSessionWithoutRetry()
    {
        var files = Enumerable.Range(0, 8).ToDictionary(i => $"f{i}.dat", _ => ReleaseWorkspace.Random(32 * 1024));
        var version = this.scenario.Publish("1.0", files);
        var missing = version.File("f0.dat");
        File.Delete(this.scenario.ObjectPath(missing));

        var result = await this.RunAsync(this.scenario.CreateDownloader(ContentScenario.FastOptions with { MaxConcurrency = 1 }), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(DownloadErrors.ObjectMissing, result.ErrorCode);
        Assert.Equal(DownloadErrors.ObjectMissingMessage, result.Message);
        Assert.Equal("f0.dat", result.FailedPath);
        Assert.Single(this.scenario.RequestsFor(missing));

        // 并发为 1、f0 排在第一个：其余对象一个也没请求。
        Assert.Single(this.scenario.Requests);
    }

    [Fact]
    public async Task VerifiedStagedFileIsReusedAndCorruptOneIsReplaced()
    {
        var good = ReleaseWorkspace.Random(8 * 1024);
        var bad = ReleaseWorkspace.Random(8 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["good.dat"] = good, ["bad.dat"] = bad });
        Directory.CreateDirectory(this.scenario.StagingDirectory);
        File.WriteAllBytes(this.scenario.StagedPath(version.File("good.dat")), good);
        File.WriteAllBytes(this.scenario.StagedPath(version.File("bad.dat")), ReleaseWorkspace.Random(8 * 1024));

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Empty(this.scenario.RequestsFor(version.File("good.dat")));
        Assert.Single(this.scenario.RequestsFor(version.File("bad.dat")));
        Assert.Equal(bad, File.ReadAllBytes(this.scenario.StagedPath(version.File("bad.dat"))));
    }

    [Fact]
    public async Task TargetAlreadyInPlaceIsNotDownloaded()
    {
        var content = ReleaseWorkspace.Random(8 * 1024);
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = content });
        this.scenario.WriteGameFile("DNF.exe", content);

        var result = await this.RunAsync(this.scenario.CreateDownloader(), version.AllDownloads());

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Empty(this.scenario.Requests);
        Assert.Empty(this.scenario.StagingFiles());
    }

    [Fact]
    public async Task CallerCancellationThrowsAndKeepsPart()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(128 * 1024) });
        var file = version.File("DNF.exe");
        this.scenario.Handler.HoldAfterBytes = 50_000;
        using var cancellation = new CancellationTokenSource();

        var running = this.scenario.CreateDownloader().RunAsync(this.scenario.GameDirectory, version.AllDownloads(), null, cancellation.Token);
        await this.scenario.Handler.HoldReached.WaitAsync(Timeout);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Timeout));
        Assert.Equal(50_000, new FileInfo(this.scenario.PartPath(file)).Length);
    }

    [Fact]
    public async Task ForbiddenResponseDropsTheLinkAndRetriesWithANewOne()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(32 * 1024) });
        var links = new CountingLinks();
        this.scenario.Handler.ForbidNext(1);

        var result = await this.scenario.CreateDownloader()
            .RunAsync(this.scenario.GameDirectory, version.AllDownloads(), links, progress: null, CancellationToken.None)
            .WaitAsync(Timeout);

        Assert.Equal(DownloadOutcome.Completed, result.Outcome);
        Assert.Equal(1, links.Invalidations);
        Assert.Equal(2, links.Requests);
    }

    [Fact]
    public async Task RejectedLinkStopsTheSessionWithItsMessage()
    {
        var version = this.scenario.Publish("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = ReleaseWorkspace.Random(32 * 1024) });
        this.scenario.Handler.ClearSent();

        var result = await this.scenario.CreateDownloader()
            .RunAsync(this.scenario.GameDirectory, version.AllDownloads(), new RejectingLinks(), progress: null, CancellationToken.None)
            .WaitAsync(Timeout);

        Assert.Equal(DownloadOutcome.Failed, result.Outcome);
        Assert.Equal(DownloadErrors.QuotaExceeded, result.ErrorCode);
        Assert.Equal("今天的下载额度已用完", result.Message);
        Assert.Empty(this.scenario.Handler.Sent);
    }

    private sealed class CountingLinks : IObjectLinkSource
    {
        private int requests;
        private int invalidations;

        public int Requests => this.requests;

        public int Invalidations => this.invalidations;

        public Task<Uri> GetAsync(PlannedDownload download, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref this.requests);
            return Task.FromResult(download.ObjectUri);
        }

        public void Invalidate(PlannedDownload download) => Interlocked.Increment(ref this.invalidations);
    }

    private sealed class RejectingLinks : IObjectLinkSource
    {
        public Task<Uri> GetAsync(PlannedDownload download, CancellationToken cancellationToken) =>
            throw new DownloadLinkException(DownloadErrors.QuotaExceeded, "今天的下载额度已用完");

        public void Invalidate(PlannedDownload download)
        {
        }
    }
}
