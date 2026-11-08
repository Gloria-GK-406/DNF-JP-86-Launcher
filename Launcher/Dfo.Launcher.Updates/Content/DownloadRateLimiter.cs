namespace Dfo.Launcher.Updates.Content;

/// <summary>
/// 所有下载 worker 共享的限速器，单位字节/秒，0 表示不限。按"虚拟时钟"记账：每取走 n 字节，可用时间点后移 n/速率 秒；
/// 时间点落后于当前时刻时最多积攒 <see cref="Burst"/> 的额度，所以开头不会先放一大段不限速的数据。
/// 先等到额度不为负再记账（先读后付），整体吞吐不超过设定值。
/// <see cref="SetRate"/> 立即生效：正在等待的 worker 被唤醒，按新速率重新计算。
/// </summary>
internal sealed class DownloadRateLimiter
{
    /// <summary>空闲后最多积攒的额度（按时间计）。</summary>
    private static readonly TimeSpan Burst = TimeSpan.FromMilliseconds(100);

    private readonly TimeProvider timeProvider;
    private readonly object gate = new();
    private long bytesPerSecond;

    /// <summary>下一字节可用的时间点（<see cref="TimeProvider.GetTimestamp"/> 换算成秒）。</summary>
    private double nextFree;
    private CancellationTokenSource changed = new();

    public DownloadRateLimiter(long bytesPerSecond, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytesPerSecond);
        this.timeProvider = timeProvider;
        this.bytesPerSecond = bytesPerSecond;
        this.nextFree = this.Now();
    }

    public long BytesPerSecond
    {
        get
        {
            lock (this.gate)
            {
                return this.bytesPerSecond;
            }
        }
    }

    public void SetRate(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        CancellationTokenSource previous;
        lock (this.gate)
        {
            this.bytesPerSecond = value;
            this.nextFree = this.Now();
            previous = this.changed;
            this.changed = new CancellationTokenSource();
        }

        // 不 Dispose：等待者可能刚拿到它的 Token 还没来得及注册；没有计时器，交给 GC 即可。
        previous.Cancel();
    }

    /// <summary>为刚读到的 <paramref name="bytes"/> 字节付账，必要时等待。</summary>
    public async ValueTask WaitAsync(int bytes, CancellationToken cancellationToken)
    {
        while (true)
        {
            TimeSpan wait;
            CancellationToken changedToken;
            lock (this.gate)
            {
                if (this.bytesPerSecond <= 0)
                {
                    return;
                }

                var now = this.Now();
                var earliest = now - Burst.TotalSeconds;
                if (this.nextFree < earliest)
                {
                    this.nextFree = earliest;
                }

                if (this.nextFree <= now)
                {
                    this.nextFree += (double)bytes / this.bytesPerSecond;
                    return;
                }

                wait = TimeSpan.FromSeconds(this.nextFree - now);
                changedToken = this.changed.Token;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, changedToken);
            try
            {
                await Task.Delay(wait, this.timeProvider, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 速率被修改：按新速率重新计算。
            }
        }
    }

    private double Now() => this.timeProvider.GetTimestamp() / (double)this.timeProvider.TimestampFrequency;
}
