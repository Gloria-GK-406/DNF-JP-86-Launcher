using System.Net;
using System.Net.Http.Headers;
using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Updates.SelfUpdate;

internal enum PackageDownloadOutcome
{
    Completed,

    /// <summary>网络错误（含 HTTP 状态不对），重试后仍失败。</summary>
    DownloadFailed,

    /// <summary>内容不对（大小或 sha256 不符），重试后仍失败；<c>.part</c> 已删除。</summary>
    PackageInvalid,
}

/// <summary>
/// 启动器安装包下载（RQ-038）：做法与内容更新的 <see cref="ObjectDownloader"/> 一致，只是单个文件、目标在 <c>launcher/staging/</c>。
/// <list type="bullet">
/// <item>成品已存在且大小、sha256 相符就复用，不符就删掉；</item>
/// <item>每次请求前向 <see cref="ILauncherPackageLinks"/> 要地址（私有存储桶时是网关签发的链接）；403 时丢掉这个链接、按普通失败重试，
/// 下次重新申请；申请被拒（额度用完、版本已变）时 <see cref="DownloadLinkException"/> 原样抛出，<c>.part</c> 保留；</item>
/// <item><c>.part</c> 已存在时带 <c>Range</c> 续传：206（起点相符）追加，200 从头写，416 且长度等于安装包大小时直接校验；</item>
/// <item>传输中断但 <c>.part</c> 比以前任何时候都长时算有进展，不计失败、立即续传；其余网络错误与内容不符按退避重试；</item>
/// <item>下完后校验大小与 sha256，相符才把 <c>.part</c> 刷盘后改名为成品，不符就删掉；</item>
/// <item>重试用尽时，期间出现过内容不符就报 <see cref="PackageDownloadOutcome.PackageInvalid"/>（并删掉 <c>.part</c>），否则报
/// <see cref="PackageDownloadOutcome.DownloadFailed"/>（保留 <c>.part</c>，下次续传）。</item>
/// </list>
/// 只有调用者取消时抛 <see cref="OperationCanceledException"/>，<c>.part</c> 保留。
/// </summary>
internal sealed class LauncherPackageDownloader(
    HttpClient http,
    IReadOnlyList<TimeSpan> retryDelays,
    TimeSpan readTimeout,
    TimeSpan progressInterval,
    TimeProvider time)
{
    private const int BufferSize = 64 * 1024;
    private const string PartExtension = ".part";

    public async Task<PackageDownloadOutcome> DownloadAsync(
        ILauncherPackageLinks links,
        long size,
        string sha256,
        string finishedPath,
        IProgress<LauncherDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(finishedPath)!);
        var reporter = new Reporter(size, progress, progressInterval, time);
        if (await IsValidAsync(finishedPath, size, sha256, cancellationToken).ConfigureAwait(false))
        {
            reporter.Set(size, force: true);
            return PackageDownloadOutcome.Completed;
        }

        DeleteQuietly(finishedPath);
        var part = finishedPath + PartExtension;
        var best = FileLength(part);
        var failures = 0;
        var corrupt = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Exception failure;
            try
            {
                await this.DownloadOnceAsync(links, size, part, reporter, cancellationToken).ConfigureAwait(false);
                if (await IsValidAsync(part, size, sha256, cancellationToken).ConfigureAwait(false))
                {
                    FlushToDisk(part);
                    File.Move(part, finishedPath, overwrite: true);
                    reporter.Set(size, force: true);
                    return PackageDownloadOutcome.Completed;
                }

                DeleteQuietly(part);
                reporter.Set(0, force: true);
                failure = new CorruptPackageException();
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsRetriable(exception))
            {
                failure = exception;
            }

            corrupt |= failure is CorruptPackageException;
            var length = FileLength(part);
            if (failure is not CorruptPackageException && length > best)
            {
                // 有进展：不计失败，立即续传。只看"超过历史最长"，服务器每次从头给几字节就断时不会无限重试。
                best = length;
                continue;
            }

            if (failures >= retryDelays.Count)
            {
                // 期间出现过内容不符（大小或 sha256）就按安装包不合法报，并删掉 .part：
                // 例如配置里的大小比实际大时，最后一次失败表现为"下载不完整"，但根因是内容不符。
                if (corrupt)
                {
                    DeleteQuietly(part);
                    return PackageDownloadOutcome.PackageInvalid;
                }

                return PackageDownloadOutcome.DownloadFailed;
            }

            var delay = retryDelays[failures++];
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsRetriable(Exception exception) =>
        exception is HttpRequestException or IOException or UnauthorizedAccessException or TimeoutException
            or OperationCanceledException or CorruptPackageException or DownloadAttemptException;

    private async Task DownloadOnceAsync(ILauncherPackageLinks links, long size, string part, Reporter reporter, CancellationToken cancellationToken)
    {
        var existing = FileLength(part);
        if (existing > size)
        {
            File.Delete(part);
            existing = 0;
        }

        reporter.Set(existing, force: false);
        var url = await links.GetAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existing, null);
        }

        using var response = await http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case HttpStatusCode.Forbidden:
                // 签名链接过期或被拒：丢掉它，按普通失败重试时会重新申请。
                links.Invalidate();
                throw new DownloadAttemptException("HTTP 403");
            case HttpStatusCode.RequestedRangeNotSatisfiable when existing > 0:
                if (existing != size)
                {
                    DeleteQuietly(part);
                    reporter.Set(0, force: false);
                    throw new CorruptPackageException();
                }

                return;
            case HttpStatusCode.PartialContent when existing > 0:
                if (response.Content.Headers.ContentRange?.From != existing)
                {
                    DeleteQuietly(part);
                    reporter.Set(0, force: false);
                    throw new CorruptPackageException();
                }

                await this.ReceiveAsync(response, part, size, append: true, existing, reporter, cancellationToken).ConfigureAwait(false);
                break;
            case HttpStatusCode.OK:
                reporter.Set(0, force: false);
                await this.ReceiveAsync(response, part, size, append: false, 0, reporter, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new DownloadAttemptException($"HTTP {(int)response.StatusCode}");
        }

        if (FileLength(part) < size)
        {
            // 连接提前结束：保留 .part，下次从断点续传。
            throw new DownloadAttemptException("下载不完整。");
        }
    }

    private async Task ReceiveAsync(
        HttpResponseMessage response,
        string part,
        long size,
        bool append,
        long start,
        Reporter reporter,
        CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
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
                    int read;
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        timeout.CancelAfter(readTimeout);
                        try
                        {
                            read = await body.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException("读取安装包超时。");
                        }
                    }

                    if (read == 0)
                    {
                        file.Flush(flushToDisk: true);
                        return;
                    }

                    if (written + read > size)
                    {
                        // 比启动器配置说的大：丢弃，下次从头下载。
                        file.SetLength(0);
                        reporter.Set(0, force: false);
                        throw new CorruptPackageException();
                    }

                    // 写入不响应取消：.part 始终是安装包的前缀，长度就是续传起点。
                    await file.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None).ConfigureAwait(false);
                    written += read;
                    reporter.Set(written, force: false);
                }
            }
        }
    }

    /// <summary>文件存在、大小与 sha256 都相符。读不了按不符处理。</summary>
    private static async Task<bool> IsValidAsync(string path, long size, string sha256, CancellationToken cancellationToken)
    {
        if (FileLength(path) != size)
        {
            return false;
        }

        try
        {
            var hash = await ContentDiff.HashFileAsync(path, onRead: null, cancellationToken).ConfigureAwait(false);
            return ContentDiff.HashEquals(hash, sha256);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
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

    internal static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 留下的文件下次会被校验掉或覆盖。
        }
    }

    /// <summary>节流汇报进度。</summary>
    private sealed class Reporter(long total, IProgress<LauncherDownloadProgress>? progress, TimeSpan interval, TimeProvider time)
    {
        private long? last;

        public void Set(long downloaded, bool force)
        {
            if (progress is null)
            {
                return;
            }

            var now = time.GetTimestamp();
            if (!force && this.last is { } previous && time.GetElapsedTime(previous, now) < interval)
            {
                return;
            }

            this.last = now;
            progress.Report(new LauncherDownloadProgress(total, Math.Clamp(downloaded, 0, total)));
        }
    }

    private sealed class DownloadAttemptException(string message) : Exception(message);

    private sealed class CorruptPackageException() : Exception("安装包大小或 sha256 不符。");
}
