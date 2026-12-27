using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Dfo.Launcher.Contracts.Manifests;
using ZstdSharp;

namespace Dfo.Launcher.Updates.Content;

/// <summary><see cref="ObjectDownloader"/> 的配置。</summary>
public sealed record ObjectDownloaderOptions
{
    /// <summary>并发上限（RQ-034）。</summary>
    public const int MaxAllowedConcurrency = 4;

    /// <summary>同时下载的文件数，1 到 <see cref="MaxAllowedConcurrency"/>。</summary>
    public int MaxConcurrency { get; init; } = MaxAllowedConcurrency;

    /// <summary>每次重试前的等待；元素个数就是重试次数。默认重试 3 次，退避 1s、2s、4s。</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

    /// <summary>有进展的断线（<c>.part</c> 比以前更长）不计失败，续传前固定等待这么久。</summary>
    public TimeSpan ResumeDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>同一文件在一次会话中累计有进展的断线超过这个次数后，之后的断线按失败计（计入 <see cref="RetryDelays"/>）。</summary>
    public int MaxResumesPerFile { get; init; } = 50;

    /// <summary>初始限速，字节/秒，0 表示不限；运行中用 <see cref="ObjectDownloader.SetRateLimit"/> 修改。</summary>
    public long RateLimitBytesPerSecond { get; init; }

    /// <summary>进度最多多久汇报一次。</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>速度按这段时间内的滑动平均计算。</summary>
    public TimeSpan SpeedWindow { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>响应体连续这么久读不到数据就算一次网络错误（HttpClient 的 Timeout 只管到响应头）。</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>下载进度。字节数按要下载的对象字节计（有 <c>zsize</c> 时为压缩后大小），同一个 sha256 只计一次。</summary>
/// <param name="TotalBytes">全部对象的字节数。</param>
/// <param name="DownloadedBytes">已下载的字节数，含续传前已在磁盘上的部分与可复用的成品。</param>
/// <param name="BytesPerSecond">最近一段时间（默认 3 秒）的平均速度，只计本次从网络收到的字节。</param>
/// <param name="Remaining">按当前速度估算的剩余时间；速度为 0 时为空。</param>
/// <param name="CurrentPath">最近开始处理的文件（相对路径）。</param>
/// <param name="CompletedFiles">已就绪的对象数。</param>
/// <param name="TotalFiles">对象数（同一个 sha256 只算一个）。</param>
public sealed record DownloadProgress(
    long TotalBytes,
    long DownloadedBytes,
    double BytesPerSecond,
    TimeSpan? Remaining,
    string? CurrentPath,
    int CompletedFiles,
    int TotalFiles);

public enum DownloadOutcome
{
    /// <summary>全部对象都已在 staging 中校验就绪（或目标位置已经是该内容）。</summary>
    Completed,

    /// <summary>被 <see cref="ObjectDownloader.Pause"/> 停下；<c>.part</c> 保留，再次运行时续传。</summary>
    Paused,

    /// <summary>见 <see cref="DownloadResult.ErrorCode"/>。</summary>
    Failed,
}

/// <summary>一次下载会话的结果。</summary>
public sealed record DownloadResult(DownloadOutcome Outcome, DownloadProgress Progress)
{
    /// <summary><see cref="DownloadErrors"/> 中的错误码；只在 <see cref="DownloadOutcome.Failed"/> 时有值。</summary>
    public string? ErrorCode { get; init; }

    public string? Message { get; init; }

    /// <summary>出错的文件（相对路径）。</summary>
    public string? FailedPath { get; init; }
}

public static class DownloadErrors
{
    /// <summary>网络错误或哈希不符，重试后仍失败。</summary>
    public const string DownloadFailed = "download_failed";

    /// <summary>对象返回 404：CDN 上的文件已变化（运营删除了旧对象、版本已更新），需要重新检查更新。</summary>
    public const string ObjectMissing = "object_missing";

    public const string ObjectMissingMessage = "更新文件已变化，请重新检查更新";

    /// <summary>网关拒绝签发下载链接：额度已用完。消息来自网关，说明是当天还是当月。</summary>
    public const string QuotaExceeded = "download_quota_exceeded";

    public const string QuotaExceededMessage = "下载额度已用完，请稍后再试或从网盘下载完整客户端";
}

/// <summary>
/// 下载器（RQ-034，设计稿第 6.5、6.6 节）：把 <see cref="ContentUpdatePlan.Downloads"/> 下载到
/// <see cref="ContentStaging"/>，每个文件下完立即解压、校验 sha256，校验通过才成为成品。
/// <list type="bullet">
/// <item>成品已存在且哈希相符就复用；目标位置已经是该内容（上次应用中断前已移动到位）也不再下载；</item>
/// <item><c>.part</c> 已存在时带 <c>Range</c> 续传：206 追加，200 从头写，416 视为已下完；</item>
/// <item>网络错误、哈希不符按 <see cref="ObjectDownloaderOptions.RetryDelays"/> 重试，仍失败报 <see cref="DownloadErrors.DownloadFailed"/>；
/// 有进展的断线不计失败，等 <see cref="ObjectDownloaderOptions.ResumeDelay"/> 后续传，每个文件最多
/// <see cref="ObjectDownloaderOptions.MaxResumesPerFile"/> 次；</item>
/// <item>404 立即停止整个会话，报 <see cref="DownloadErrors.ObjectMissing"/>，不重试；</item>
/// <item>每次请求前向 <see cref="IObjectLinkSource"/> 要地址（私有存储桶时是网关签发的链接）；403 时丢掉这个链接、按普通失败重试，
/// 下次重新申请；申请被拒（额度用完、版本已变）立即停止整个会话；</item>
/// <item>暂停只取消正在进行的读写，<c>.part</c> 保留；全部状态都在磁盘上，换一个实例（进程重启）同样能续传。</item>
/// </list>
/// 只写 staging 目录，不碰游戏文件。传入的 <see cref="HttpClient"/> 不要开启自动解压（对象按原始字节校验与续传）。
/// </summary>
public sealed class ObjectDownloader
{
    private const int BufferSize = 64 * 1024;

    private readonly HttpClient http;
    private readonly ObjectDownloaderOptions options;
    private readonly DownloadRateLimiter limiter;
    private readonly object gate = new();
    private CancellationTokenSource? pause;

    public ObjectDownloader(HttpClient http, ObjectDownloaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        options ??= new ObjectDownloaderOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxConcurrency, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxConcurrency, ObjectDownloaderOptions.MaxAllowedConcurrency, nameof(options));
        ArgumentNullException.ThrowIfNull(options.RetryDelays);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ResumeDelay, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxResumesPerFile, nameof(options));
        this.http = http;
        this.options = options;
        this.limiter = new DownloadRateLimiter(options.RateLimitBytesPerSecond, options.TimeProvider);
    }

    /// <summary>当前限速，字节/秒，0 表示不限。</summary>
    public long RateLimit => this.limiter.BytesPerSecond;

    /// <summary>修改限速，运行中即时生效。</summary>
    public void SetRateLimit(long bytesPerSecond) => this.limiter.SetRate(bytesPerSecond);

    /// <summary>暂停正在进行的会话，<see cref="RunAsync"/> 以 <see cref="DownloadOutcome.Paused"/> 返回。没有会话时什么也不做。</summary>
    public void Pause()
    {
        CancellationTokenSource? running;
        lock (this.gate)
        {
            running = this.pause;
        }

        try
        {
            running?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 会话恰好结束。
        }
    }

    /// <summary>
    /// 下载 <paramref name="downloads"/> 到 staging。同一时间只能有一个会话。
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消（与暂停不同，向上抛出）。</exception>
    public async Task<DownloadResult> RunAsync(
        string gameDirectory,
        IReadOnlyList<PlannedDownload> downloads,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken) =>
        await this.RunAsync(gameDirectory, downloads, links: null, progress, cancellationToken).ConfigureAwait(false);

    /// <param name="links">下载地址的来源；为 null 时用版本文件里的直链。</param>
    public async Task<DownloadResult> RunAsync(
        string gameDirectory,
        IReadOnlyList<PlannedDownload> downloads,
        IObjectLinkSource? links,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        ArgumentNullException.ThrowIfNull(downloads);
        var items = Group(gameDirectory, downloads);
        using var pauseSource = new CancellationTokenSource();
        lock (this.gate)
        {
            if (this.pause is not null)
            {
                throw new InvalidOperationException("下载器已有会话在运行。");
            }

            this.pause = pauseSource;
        }

        try
        {
            Directory.CreateDirectory(ContentStaging.GetDirectory(gameDirectory));
            var tracker = new ProgressTracker(items, progress, this.options);
            foreach (var item in items)
            {
                tracker.SetCounted(item, InitialBytes(gameDirectory, item));
            }

            tracker.Report(force: true);
            using var abort = new CancellationTokenSource();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, pauseSource.Token, abort.Token);
            var session = new Session(gameDirectory, tracker, abort, links ?? DirectObjectLinks.Instance);
            using (var slots = new SemaphoreSlim(this.options.MaxConcurrency))
            {
                await Task.WhenAll(items.Select(item => this.RunItemAsync(session, item, slots, stop.Token))).ConfigureAwait(false);
            }

            var final = tracker.ReportFinal();
            if (session.Failure is { } failure)
            {
                return new DownloadResult(DownloadOutcome.Failed, final)
                {
                    ErrorCode = failure.Code,
                    Message = failure.Message,
                    FailedPath = failure.Path,
                };
            }

            cancellationToken.ThrowIfCancellationRequested();
            return final.CompletedFiles == items.Count
                ? new DownloadResult(DownloadOutcome.Completed, final)
                : new DownloadResult(DownloadOutcome.Paused, final);
        }
        finally
        {
            lock (this.gate)
            {
                this.pause = null;
            }
        }
    }

    private static List<WorkItem> Group(string gameDirectory, IReadOnlyList<PlannedDownload> downloads)
    {
        var items = new List<WorkItem>();
        var bySha = new Dictionary<string, WorkItem>(StringComparer.Ordinal);
        foreach (var download in downloads)
        {
            ArgumentNullException.ThrowIfNull(download);
            var sha = ContentStaging.Normalize(download.File.Sha256);
            var target = ManifestValidator.ResolvePath(gameDirectory, download.File.Path);
            if (bySha.TryGetValue(sha, out var existing))
            {
                existing.Targets.Add(target);
                continue;
            }

            var item = new WorkItem(sha, download, [target]);
            bySha.Add(sha, item);
            items.Add(item);
        }

        return items;
    }

    /// <summary>开始前已在磁盘上的字节：成品按全部计（校验不符时再扣回），<c>.part</c> 按长度计。</summary>
    private static long InitialBytes(string gameDirectory, WorkItem item)
    {
        if (File.Exists(ContentStaging.GetFinishedPath(gameDirectory, item.Sha256)))
        {
            return item.ObjectBytes;
        }

        return Math.Min(FileLength(ContentStaging.GetPartPath(gameDirectory, item.Sha256)), item.ObjectBytes);
    }

    private async Task RunItemAsync(Session session, WorkItem item, SemaphoreSlim slots, CancellationToken token)
    {
        try
        {
            await slots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // 会话停止（如另一个文件 404）与释放名额几乎同时发生时，排队的等待者可能先拿到名额、后才看到取消：不再开始。
                token.ThrowIfCancellationRequested();
                await this.ProcessAsync(session, item, token).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // 暂停、调用者取消或其他文件失败：由 RunAsync 统一判定结果。取消读写时套接字可能抛 IOException，一并按取消处理。
        }
        catch
        {
            session.Abort();
            throw;
        }
    }

    private async Task ProcessAsync(Session session, WorkItem item, CancellationToken token)
    {
        session.Tracker.Started(item);
        if (await IsFinishedAsync(session, item, token).ConfigureAwait(false)
            || await AreTargetsInPlaceAsync(item, token).ConfigureAwait(false))
        {
            session.Tracker.Complete(item);
            return;
        }

        var part = ContentStaging.GetPartPath(session.GameDirectory, item.Sha256);
        item.BestPartLength = FileLength(part);
        var failures = 0;
        while (true)
        {
            try
            {
                await this.DownloadOnceAsync(session, item, token).ConfigureAwait(false);
                session.Tracker.Complete(item);
                return;
            }
            catch (ObjectMissingException)
            {
                session.Fail(DownloadErrors.ObjectMissing, DownloadErrors.ObjectMissingMessage, item.Path);
                return;
            }
            catch (DownloadLinkException rejected)
            {
                session.Fail(rejected.Code, rejected.Message, item.Path);
                return;
            }
            catch (Exception exception) when (IsRetriable(exception, token))
            {
                // 传输中断但 .part 比以前任何时候都长：有进展，不计失败，等一小段时间后续传。
                // 只看"超过历史最长"，服务器每次从头给几字节就断（例如不支持 Range）时不会无限重试；
                // 每次只多给一点就断的服务器，由"有进展的断线"次数上限兜住，超过后按失败计。
                var length = FileLength(part);
                if (exception is not CorruptObjectException && length > item.BestPartLength)
                {
                    item.BestPartLength = length;
                    if (++item.Resumes <= this.options.MaxResumesPerFile)
                    {
                        if (this.options.ResumeDelay > TimeSpan.Zero)
                        {
                            await Task.Delay(this.options.ResumeDelay, this.options.TimeProvider, token).ConfigureAwait(false);
                        }

                        continue;
                    }
                }

                if (failures >= this.options.RetryDelays.Count)
                {
                    session.Fail(DownloadErrors.DownloadFailed, $"下载失败：{item.Path}", item.Path);
                    return;
                }

                var delay = this.options.RetryDelays[failures++];
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, this.options.TimeProvider, token).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>可重试的错误；会话已在停止（暂停、取消、其他文件失败）时一律不重试，交给上层按取消处理。</summary>
    private static bool IsRetriable(Exception exception, CancellationToken token) =>
        !token.IsCancellationRequested
        && exception is HttpRequestException or IOException or UnauthorizedAccessException or TimeoutException
            or DownloadAttemptException or CorruptObjectException or ZstdException or InvalidDataException or OperationCanceledException;

    /// <summary>staging 中已有成品且哈希相符（复用）；不符或读不了就删掉。</summary>
    private static async Task<bool> IsFinishedAsync(Session session, WorkItem item, CancellationToken token)
    {
        var finished = ContentStaging.GetFinishedPath(session.GameDirectory, item.Sha256);
        if (!File.Exists(finished))
        {
            return false;
        }

        try
        {
            var hash = await ContentDiff.HashFileAsync(finished, onRead: null, token).ConfigureAwait(false);
            if (ContentDiff.HashEquals(hash, item.Sha256))
            {
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 按不可用处理。
        }

        DeleteQuietly(finished);
        session.Tracker.SetCounted(item, Math.Min(FileLength(ContentStaging.GetPartPath(session.GameDirectory, item.Sha256)), item.ObjectBytes));
        return false;
    }

    /// <summary>
    /// 每个目标位置都已经是该内容（大小相同才计算哈希）。上次应用在移动了部分文件后中断时，
    /// 已移动到位的文件由此跳过，不再请求 CDN。读不了按不是处理。
    /// </summary>
    private static async Task<bool> AreTargetsInPlaceAsync(WorkItem item, CancellationToken token)
    {
        foreach (var target in item.Targets)
        {
            if (!await ContentDiff.IsCurrentAsync(target, item.Download.File, onRead: null, token).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    private async Task DownloadOnceAsync(Session session, WorkItem item, CancellationToken token)
    {
        var part = ContentStaging.GetPartPath(session.GameDirectory, item.Sha256);
        var expected = item.ObjectBytes;
        var existing = FileLength(part);
        if (existing > expected)
        {
            File.Delete(part);
            existing = 0;
        }

        session.Tracker.SetCounted(item, existing);
        var uri = await session.Links.GetAsync(item.Download, token).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (existing > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existing, null);
        }

        using var response = await this.http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case HttpStatusCode.NotFound:
                throw new ObjectMissingException();
            case HttpStatusCode.Forbidden:
                // 签名链接过期或被拒：丢掉它，按普通失败重试时会重新申请。
                session.Links.Invalidate(item.Download);
                throw new DownloadAttemptException("HTTP 403");
            case HttpStatusCode.RequestedRangeNotSatisfiable when existing > 0:
                if (existing != expected)
                {
                    Restart(session, item, part);
                    throw new CorruptObjectException("续传位置超出对象大小。");
                }

                break;
            case HttpStatusCode.PartialContent when existing > 0:
                if (response.Content.Headers.ContentRange?.From != existing)
                {
                    Restart(session, item, part);
                    throw new CorruptObjectException("续传响应的起点不符。");
                }

                await this.ReceiveAsync(session, item, response, part, append: true, existing, token).ConfigureAwait(false);
                break;
            case HttpStatusCode.OK:
                session.Tracker.SetCounted(item, 0);
                await this.ReceiveAsync(session, item, response, part, append: false, 0, token).ConfigureAwait(false);
                break;
            default:
                throw new DownloadAttemptException($"HTTP {(int)response.StatusCode}");
        }

        if (FileLength(part) < expected)
        {
            // 连接提前结束：保留 .part，下次尝试从断点续传。
            throw new DownloadAttemptException("下载不完整。");
        }

        await VerifyAsync(session, item, part, token).ConfigureAwait(false);
    }

    private static void Restart(Session session, WorkItem item, string part)
    {
        DeleteQuietly(part);
        session.Tracker.SetCounted(item, 0);
    }

    private async Task ReceiveAsync(
        Session session,
        WorkItem item,
        HttpResponseMessage response,
        string part,
        bool append,
        long start,
        CancellationToken token)
    {
        var expected = item.ObjectBytes;
        var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            var file = new FileStream(
                part,
                new FileStreamOptions
                {
                    Mode = append ? FileMode.Append : FileMode.Create,
                    Access = FileAccess.Write,
                    Share = FileShare.Read,
                    Options = FileOptions.Asynchronous,
                    BufferSize = 0,
                });
            await using (file.ConfigureAwait(false))
            {
                var buffer = new byte[BufferSize];
                var written = start;
                while (true)
                {
                    // 超时只计读取本身：限速等待不算。每次读取单独计时，超时后的 CTS 不会被复用。
                    int read;
                    using (var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        readTimeout.CancelAfter(this.options.ReadTimeout);
                        try
                        {
                            read = await body.ReadAsync(buffer, readTimeout.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            throw new TimeoutException("读取对象超时。");
                        }
                    }

                    if (read == 0)
                    {
                        file.Flush(flushToDisk: true);
                        return;
                    }

                    if (written + read > expected)
                    {
                        // 对象比版本文件说的大：丢弃，下次从头下载。
                        file.SetLength(0);
                        session.Tracker.SetCounted(item, 0);
                        throw new CorruptObjectException("对象大小与版本文件不符。");
                    }

                    await this.limiter.WaitAsync(read, token).ConfigureAwait(false);

                    // 写入不响应暂停：.part 始终是对象的前缀，长度就是续传起点。
                    await file.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None).ConfigureAwait(false);
                    written += read;
                    session.Tracker.Transferred(item, read);
                }
            }
        }
    }

    /// <summary>
    /// 校验 <c>.part</c>：有 <c>zsize</c> 时解压到 <c>.tmp</c> 并计算解压后的 sha256，否则直接计算。
    /// 相符就改名为成品；不符就删掉 <c>.part</c> 与 <c>.tmp</c>，计一次失败。
    /// </summary>
    private static async Task VerifyAsync(Session session, WorkItem item, string part, CancellationToken token)
    {
        var file = item.Download.File;
        var finished = ContentStaging.GetFinishedPath(session.GameDirectory, item.Sha256);
        if (file.Zsize is null)
        {
            var hash = await ContentDiff.HashFileAsync(part, onRead: null, token).ConfigureAwait(false);
            if (!ContentDiff.HashEquals(hash, file.Sha256))
            {
                Discard(session, item, part, temp: null);
                throw new CorruptObjectException("sha256 不符。");
            }

            FlushToDisk(part);
            File.Move(part, finished, overwrite: true);
            return;
        }

        var temp = ContentStaging.GetTempPath(session.GameDirectory, item.Sha256);
        bool valid;
        try
        {
            valid = await DecompressAsync(part, temp, file, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ZstdException or InvalidDataException)
        {
            valid = false;
        }

        if (!valid)
        {
            Discard(session, item, part, temp);
            throw new CorruptObjectException("解压后 sha256 不符。");
        }

        File.Move(temp, finished, overwrite: true);
        DeleteQuietly(part);
    }

    private static void Discard(Session session, WorkItem item, string part, string? temp)
    {
        DeleteQuietly(part);
        if (temp is not null)
        {
            DeleteQuietly(temp);
        }

        session.Tracker.SetCounted(item, 0);
    }

    /// <summary>解压并边写边算哈希；解压结果超过 <c>size</c> 立即判为不符（防解压炸弹）。</summary>
    private static async Task<bool> DecompressAsync(
        string part,
        string temp,
        ManifestFile file,
        CancellationToken token)
    {
        var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous);
        await using (input.ConfigureAwait(false))
        {
            var decompressor = new DecompressionStream(input);
            await using (decompressor.ConfigureAwait(false))
            {
                var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous);
                await using (output.ConfigureAwait(false))
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[BufferSize];
                    var total = 0L;
                    int read;
                    while ((read = await decompressor.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > file.Size)
                        {
                            return false;
                        }

                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    }

                    if (total != file.Size
                        || !ContentDiff.HashEquals(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), file.Sha256))
                    {
                        return false;
                    }

                    // 改名为成品之前落盘，断电后不会留下内容不全的"成品"。
                    output.Flush(flushToDisk: true);
                    return true;
                }
            }
        }
    }

    private static void FlushToDisk(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        stream.Flush(flushToDisk: true);
    }

    private static long FileLength(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length : 0;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 留下的文件下次会被覆盖或校验掉。
        }
    }

    /// <summary>同一个 sha256 的对象：只下载一次，<see cref="Targets"/> 是它在游戏目录中的全部位置。</summary>
    private sealed class WorkItem(string sha256, PlannedDownload download, List<string> targets)
    {
        public string Sha256 { get; } = sha256;

        public PlannedDownload Download { get; } = download;

        public List<string> Targets { get; } = targets;

        public string Path => this.Download.File.Path;

        /// <summary>对象的字节数：有 <c>zsize</c> 时为压缩后大小，否则为原文件大小。按版本文件计算，不依赖计划里的 <see cref="PlannedDownload.DownloadBytes"/>。</summary>
        public long ObjectBytes => this.Download.File.Zsize ?? this.Download.File.Size;

        /// <summary>计入 <see cref="DownloadProgress.DownloadedBytes"/> 的字节数，由 <see cref="ProgressTracker"/> 在锁内维护。</summary>
        public long Counted { get; set; }

        public bool Done { get; set; }

        /// <summary>本次会话中 <c>.part</c> 达到过的最大长度，用来判断一次失败的尝试是否有进展。</summary>
        public long BestPartLength { get; set; }

        /// <summary>本次会话中有进展的断线次数。</summary>
        public int Resumes { get; set; }
    }

    private sealed record Failure(string Code, string Message, string Path);

    private sealed class Session(string gameDirectory, ProgressTracker tracker, CancellationTokenSource abort, IObjectLinkSource links)
    {
        public IObjectLinkSource Links { get; } = links;

        private readonly object gate = new();
        private Failure? failure;

        public string GameDirectory { get; } = gameDirectory;

        public ProgressTracker Tracker { get; } = tracker;

        public Failure? Failure
        {
            get
            {
                lock (this.gate)
                {
                    return this.failure;
                }
            }
        }

        /// <summary>记下第一个失败并停止整个会话。</summary>
        public void Fail(string code, string message, string path)
        {
            lock (this.gate)
            {
                this.failure ??= new Failure(code, message, path);
            }

            this.Abort();
        }

        public void Abort()
        {
            try
            {
                abort.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 会话已结束。
            }
        }
    }

    /// <summary>进度统计与节流汇报；所有修改都在锁内，汇报也在锁内发出，保证顺序。</summary>
    private sealed class ProgressTracker
    {
        private readonly object gate = new();
        private readonly IProgress<DownloadProgress>? progress;
        private readonly TimeProvider time;
        private readonly TimeSpan interval;
        private readonly TimeSpan window;
        private readonly List<(long Timestamp, long Bytes)> samples = [];
        private readonly long totalBytes;
        private readonly int totalFiles;
        private long downloaded;
        private long transferred;
        private int completed;
        private string? current;
        private long? lastReport;

        public ProgressTracker(IReadOnlyList<WorkItem> items, IProgress<DownloadProgress>? progress, ObjectDownloaderOptions options)
        {
            this.progress = progress;
            this.time = options.TimeProvider;
            this.interval = options.ProgressInterval;
            this.window = options.SpeedWindow;
            this.totalBytes = items.Sum(item => item.ObjectBytes);
            this.totalFiles = items.Count;
            this.samples.Add((this.time.GetTimestamp(), 0));
        }

        public void SetCounted(WorkItem item, long value)
        {
            lock (this.gate)
            {
                this.downloaded += value - item.Counted;
                item.Counted = value;
            }
        }

        public void Started(WorkItem item)
        {
            lock (this.gate)
            {
                this.current = item.Path;
                this.MaybeReport(force: false);
            }
        }

        public void Transferred(WorkItem item, int bytes)
        {
            lock (this.gate)
            {
                item.Counted += bytes;
                this.downloaded += bytes;
                this.transferred += bytes;
                this.MaybeReport(force: false);
            }
        }

        public void Complete(WorkItem item)
        {
            lock (this.gate)
            {
                if (item.Done)
                {
                    return;
                }

                item.Done = true;
                this.completed++;
                this.downloaded += item.ObjectBytes - item.Counted;
                item.Counted = item.ObjectBytes;
                this.MaybeReport(force: false);
            }
        }

        public void Report(bool force)
        {
            lock (this.gate)
            {
                this.MaybeReport(force);
            }
        }

        /// <summary>
        /// 会话结束时强制汇报一次，并返回这次汇报的快照作为结果的进度：
        /// 结果与最后一次汇报是同一时刻的同一份数据，速度等随时间变化的字段不会两边不一致。
        /// </summary>
        public DownloadProgress ReportFinal()
        {
            lock (this.gate)
            {
                return this.ReportNow(this.time.GetTimestamp());
            }
        }

        private void MaybeReport(bool force)
        {
            var now = this.time.GetTimestamp();
            if (!force && this.lastReport is { } last && this.time.GetElapsedTime(last, now) < this.interval)
            {
                return;
            }

            this.ReportNow(now);
        }

        private DownloadProgress ReportNow(long now)
        {
            this.lastReport = now;
            this.samples.Add((now, this.transferred));
            var snapshot = this.Build(now);
            this.progress?.Report(snapshot);
            return snapshot;
        }

        private DownloadProgress Build(long now)
        {
            // 保留窗口起点之前的最后一个样本作为基准，速度覆盖约一个窗口。
            while (this.samples.Count > 1 && this.time.GetElapsedTime(this.samples[1].Timestamp, now) >= this.window)
            {
                this.samples.RemoveAt(0);
            }

            var (oldestTimestamp, oldestBytes) = this.samples[0];
            var seconds = this.time.GetElapsedTime(oldestTimestamp, now).TotalSeconds;
            var speed = seconds > 0.05 ? (this.transferred - oldestBytes) / seconds : 0;
            var left = Math.Max(0, this.totalBytes - this.downloaded);
            TimeSpan? remaining = left == 0 ? TimeSpan.Zero : speed > 0 ? TimeSpan.FromSeconds(left / speed) : null;
            return new DownloadProgress(this.totalBytes, this.downloaded, speed, remaining, this.current, this.completed, this.totalFiles);
        }
    }

    /// <summary>传输层的失败（HTTP 状态不对、连接提前结束）：这次尝试有进展时不计入失败次数。</summary>
    private sealed class DownloadAttemptException(string message) : Exception(message);

    /// <summary>内容不对（哈希不符、大小不符、续传位置不符）：.part 已丢弃，总是计入失败次数。</summary>
    private sealed class CorruptObjectException(string message) : Exception(message);

    private sealed class ObjectMissingException() : Exception(DownloadErrors.ObjectMissingMessage);
}
