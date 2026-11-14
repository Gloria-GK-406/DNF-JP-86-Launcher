using System.Net;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Mocks;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Tests.Mocks;
using Dfo.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>发布工具生成的一个版本：签名原文与解析后的版本文件。</summary>
internal sealed record PublishedVersion(string Json, ContentManifest Manifest, IReadOnlyDictionary<string, byte[]> Files)
{
    public string Version => this.Manifest.Version;

    public ManifestFile File(string path) => this.Manifest.FindFile(path) ?? throw new KeyNotFoundException(path);

    /// <summary>全部文件的下载计划（与 <see cref="ContentRepairPlanner"/> 在空目录上的结果一致）。</summary>
    public IReadOnlyList<PlannedDownload> AllDownloads() =>
        [.. this.Manifest.Files.Select(file => new PlannedDownload(file, this.Manifest.GetObjectUri(file), file.Zsize ?? file.Size))];
}

/// <summary>
/// 下载与应用的端到端测试场景：真实发布工具生成对象与签名版本文件，<see cref="MockCdn"/> 提供下载，
/// 假网关返回"当前有效版本"，游戏目录是临时目录。CDN 请求经过 <see cref="CdnHandler"/>，可计并发、注入失败与卡住响应体。
/// </summary>
internal sealed class ContentScenario : IAsyncDisposable
{
    /// <summary>测试里的重试与续传都不等待。</summary>
    public static readonly ObjectDownloaderOptions FastOptions = new()
    {
        RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
        ResumeDelay = TimeSpan.Zero,
    };

    private readonly TempDirectory root = new("dfo-update-flow-tests");
    private string? currentManifest;
    private MockCdn cdn = null!;

    private ContentScenario()
    {
        Directory.CreateDirectory(this.CdnRoot);
        Directory.CreateDirectory(this.GameDirectory);
        this.Keys = KeyGenerator.Generate(this.root.PathOf("keys"));
        this.Handler = new CdnHandler();
        this.Http = new HttpClient(this.Handler) { Timeout = TimeSpan.FromSeconds(30) };
        this.Gateway = new StubGatewayHandler(this.RespondGateway);
    }

    public KeyGenerationResult Keys { get; }

    public UpdateTrust Trust => UpdateTrust.FromPublicKey(this.Keys.PublicKey);

    public string CdnRoot => this.root.PathOf("cdn");

    public string GameDirectory => this.root.PathOf("game");

    public string StagingDirectory => ContentStaging.GetDirectory(this.GameDirectory);

    public MockCdn Cdn => this.cdn;

    public CdnHandler Handler { get; }

    public HttpClient Http { get; }

    public StubGatewayHandler Gateway { get; }

    public static async Task<ContentScenario> StartAsync()
    {
        var scenario = new ContentScenario();
        scenario.cdn = await MockCdn.StartAsync(scenario.CdnRoot);
        return scenario;
    }

    /// <summary>用发布工具发布一个版本，并让假网关把它作为有效版本返回。</summary>
    public PublishedVersion Publish(string version, IReadOnlyDictionary<string, byte[]> files)
    {
        var source = this.root.PathOf("source-" + version);
        foreach (var (path, content) in files)
        {
            this.root.WriteFile("source-" + version + "/" + path, content);
        }

        var result = new ContentPublisher().Publish(new ContentPublishOptions(
            source,
            version,
            this.Keys.PrivateKeyPath,
            this.CdnRoot,
            new Uri(this.cdn.BaseUri, "objects/").ToString()));
        var json = File.ReadAllText(result.ManifestPath);
        this.Serve(json);
        return new PublishedVersion(json, result.Manifest, files);
    }

    public void Serve(string? manifestJson) => this.currentManifest = manifestJson;

    /// <summary>把某个版本的文件放进游戏目录，并写 <c>installed.json</c>。</summary>
    public void Install(PublishedVersion version)
    {
        foreach (var (path, content) in version.Files)
        {
            this.WriteGameFile(path, content);
        }

        InstallState.Write(this.GameDirectory, version.Json);
    }

    public string GamePath(string relative) =>
        Path.Combine(this.GameDirectory, relative.Replace('/', Path.DirectorySeparatorChar));

    public void WriteGameFile(string relative, byte[] content)
    {
        var path = this.GamePath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    public byte[] ReadGameFile(string relative) => File.ReadAllBytes(this.GamePath(relative));

    public string ObjectPath(ManifestFile file) =>
        Path.Combine(this.CdnRoot, "objects", file.Sha256[..2], file.Sha256);

    public string StagedPath(ManifestFile file) => ContentStaging.GetFinishedPath(this.GameDirectory, file.Sha256);

    public string PartPath(ManifestFile file) => ContentStaging.GetPartPath(this.GameDirectory, file.Sha256);

    /// <summary>
    /// 发往 CDN 的请求，按发出顺序（客户端侧记录，见 <see cref="CdnHandler.Sent"/>）。
    /// 不用 <see cref="MockCdn.Requests"/>：那是服务端在响应结束后记的，顺序是完成顺序，被放弃的响应还可能晚于下载器返回才记上。
    /// </summary>
    public IReadOnlyList<CdnRequest> Requests => this.Handler.Sent;

    /// <summary>清空两边的请求记录。</summary>
    public void ClearRequests()
    {
        this.Handler.ClearSent();
        this.cdn.ClearRequests();
    }

    /// <summary>发往 CDN 的对某个对象的请求，按发出顺序。</summary>
    public IReadOnlyList<CdnRequest> RequestsFor(ManifestFile file) =>
        [.. this.Requests.Where(request => request.Path.EndsWith("/" + file.Sha256, StringComparison.Ordinal))];

    public string? InstalledJson()
    {
        var path = InstallState.GetPath(this.GameDirectory);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public ObjectDownloader CreateDownloader(ObjectDownloaderOptions? options = null) =>
        new(this.Http, options ?? FastOptions);

    public ContentUpdater CreateUpdater(
        IGameProcessProbe? probe = null,
        ObjectDownloaderOptions? options = null,
        long downloadLimitBytes = ContentUpdater.DefaultDownloadLimitBytes) =>
        new(
            this.GameDirectory,
            new ContentUpdateChecker(this.Gateway.CreateClient(), this.Trust),
            this.CreateDownloader(options),
            new ContentApplier(probe ?? new StubProbe()),
            downloadLimitBytes: downloadLimitBytes);

    /// <summary>游戏目录快照，不含 staging（下载只写 staging）。</summary>
    public SortedDictionary<string, string> GameSnapshot()
    {
        var snapshot = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(this.GameDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(this.GameDirectory, entry).Replace('\\', '/');
            if (relative.StartsWith(".dnfupdate/staging", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            snapshot[relative] = Directory.Exists(entry) ? "<dir>" : GameFixture.Sha256(File.ReadAllBytes(entry));
        }

        return snapshot;
    }

    public IReadOnlyList<string> StagingFiles() =>
        Directory.Exists(this.StagingDirectory)
            ? [.. Directory.EnumerateFiles(this.StagingDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal)!]
            : [];

    public async ValueTask DisposeAsync()
    {
        this.Http.Dispose();
        await this.cdn.DisposeAsync();
        this.root.Dispose();
    }

    private HttpResponseMessage RespondGateway(HttpRequestMessage request)
    {
        if (!request.RequestUri!.AbsolutePath.EndsWith("/" + GatewayRoutes.Content, StringComparison.Ordinal))
        {
            return StubGatewayHandler.Json(HttpStatusCode.NotFound, """{"code":"not_found","message":"x"}""");
        }

        return this.currentManifest is { } json
            ? StubGatewayHandler.Json(HttpStatusCode.OK, json)
            : StubGatewayHandler.NoVersion();
    }
}

/// <summary>可切换的游戏进程探测。</summary>
internal sealed class StubProbe(bool running = false) : IGameProcessProbe
{
    public bool Running { get; set; } = running;

    public bool IsRunning(string gameDirectory) => this.Running;
}

/// <summary>
/// 经 <see cref="CdnHandler"/> 实际发给服务器的一个请求（注入的失败不算）。
/// <see cref="StatusCode"/> 在收到响应头时填上，下载器拿到响应之前就已确定；没收到响应时为 0。
/// </summary>
internal sealed class CdnRequest(string path, string? range, string query = "")
{
    private int statusCode;

    public string Path { get; } = path;

    /// <summary>请求地址的查询串（含开头的 <c>?</c>），没有时为空串；签名链接的签名在这里。</summary>
    public string Query { get; } = query;

    /// <summary>实际发出的 <c>Range</c> 头（<see cref="CdnHandler.StripRange"/> 之后），没有时为 null。</summary>
    public string? Range { get; } = range;

    public int StatusCode
    {
        get => Volatile.Read(ref this.statusCode);
        set => Volatile.Write(ref this.statusCode, value);
    }
}

/// <summary>
/// 包在真实 <see cref="SocketsHttpHandler"/> 外的 CDN 客户端处理器：
/// 统计同时在途的请求数（从发出到响应体被释放），按需注入失败、去掉 Range 头、放慢或卡住响应体，
/// 并按发出顺序记录发给服务器的请求（<see cref="Sent"/>）。
/// </summary>
internal sealed class CdnHandler : DelegatingHandler
{
    private readonly object gate = new();
    private readonly List<CdnRequest> sent = [];
    private int inFlight;
    private int failuresLeft;
    private int forbiddenLeft;
    private int breaksLeft;
    private long breakAfterBytes;
    private TaskCompletionSource holdReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CdnHandler()
        : base(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None })
    {
    }

    public int MaxInFlight { get; private set; }

    /// <summary>
    /// 发给服务器的请求，按发出顺序。服务端的 <see cref="MockCdn.Requests"/> 在响应结束后才记录：被放弃的响应体
    /// （断线、暂停）由 <see cref="SocketsHttpHandler"/> 在后台排空或断开，服务端何时结束与客户端无关，
    /// 所以那份记录的顺序与条数在下载器返回时都不确定；这份记录在请求发出时同步写入，没有这个问题。
    /// </summary>
    public IReadOnlyList<CdnRequest> Sent
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.sent];
            }
        }
    }

    /// <summary>每次读响应体前等待的时间。</summary>
    public TimeSpan ReadDelay { get; set; }

    /// <summary>每次读响应体最多给出的字节数。</summary>
    public int MaxChunk { get; set; } = 16 * 1024;

    /// <summary>非空时：每个响应体给出这么多字节后卡住，直到 <see cref="Release"/> 或读取被取消。</summary>
    public long? HoldAfterBytes { get; set; }

    /// <summary>为 true 时去掉请求的 Range 头（模拟不支持续传的服务器返回 200）。</summary>
    public bool StripRange { get; set; }

    /// <summary>为 true 时不带查询串的请求直接回 403（模拟私有存储桶：只有签名链接能下载），不发给服务器。</summary>
    public bool RequireQuery { get; set; }

    /// <summary>有响应体卡在 <see cref="HoldAfterBytes"/> 时完成。</summary>
    public Task HoldReached
    {
        get
        {
            lock (this.gate)
            {
                return this.holdReached.Task;
            }
        }
    }

    public void ClearSent()
    {
        lock (this.gate)
        {
            this.sent.Clear();
        }
    }

    /// <summary>接下来的 <paramref name="count"/> 个请求直接回 403（模拟签名链接过期或被拒），不发给服务器。</summary>
    public void ForbidNext(int count) => Interlocked.Exchange(ref this.forbiddenLeft, count);

    /// <summary>接下来的 <paramref name="count"/> 个请求直接抛 <see cref="HttpRequestException"/>。</summary>
    public void FailNext(int count) => Interlocked.Exchange(ref this.failuresLeft, count);

    /// <summary>接下来的 <paramref name="count"/> 个响应体各给出 <paramref name="afterBytes"/> 字节后抛 <see cref="IOException"/>（模拟断线）。</summary>
    public void BreakNextBodies(int count, long afterBytes)
    {
        Interlocked.Exchange(ref this.breakAfterBytes, afterBytes);
        Interlocked.Exchange(ref this.breaksLeft, count);
    }

    /// <summary>放开卡住的响应体，并清除 <see cref="HoldAfterBytes"/>。</summary>
    public void Release()
    {
        lock (this.gate)
        {
            this.HoldAfterBytes = null;
            this.release.TrySetResult();
            this.release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            this.holdReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (this.gate)
        {
            this.inFlight++;
            this.MaxInFlight = Math.Max(this.MaxInFlight, this.inFlight);
        }

        try
        {
            if (Interlocked.Decrement(ref this.failuresLeft) >= 0)
            {
                throw new HttpRequestException("注入的网络错误");
            }

            if (Interlocked.Decrement(ref this.forbiddenLeft) >= 0)
            {
                this.Done();
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new ByteArrayContent([]) };
            }

            if (this.StripRange)
            {
                request.Headers.Range = null;
            }

            // 已取消的请求不会发出（SocketsHttpHandler 一开始就检查），不记录。
            cancellationToken.ThrowIfCancellationRequested();
            var record = new CdnRequest(request.RequestUri!.AbsolutePath, request.Headers.Range?.ToString(), request.RequestUri.Query);
            if (this.RequireQuery && record.Query.Length == 0)
            {
                lock (this.gate)
                {
                    this.sent.Add(record);
                }

                record.StatusCode = (int)HttpStatusCode.Forbidden;
                this.Done();
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new ByteArrayContent([]) };
            }

            lock (this.gate)
            {
                this.sent.Add(record);
            }

            var response = await base.SendAsync(request, cancellationToken);
            record.StatusCode = (int)response.StatusCode;
            var original = response.Content;
            var body = await original.ReadAsStreamAsync(cancellationToken);
            long? breakAfter = Interlocked.Decrement(ref this.breaksLeft) >= 0 ? Interlocked.Read(ref this.breakAfterBytes) : null;
            var wrapped = new StreamContent(new ControlledStream(this, body, breakAfter));
            foreach (var header in original.Headers)
            {
                wrapped.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            response.Content = wrapped;
            return response;
        }
        catch
        {
            this.Done();
            throw;
        }
    }

    private void Done()
    {
        lock (this.gate)
        {
            this.inFlight--;
        }
    }

    private sealed class ControlledStream(CdnHandler owner, Stream inner, long? breakAfter) : Stream
    {
        private long delivered;
        private int disposed;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            this.ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var limit = Math.Min(buffer.Length, owner.MaxChunk);
            Task? hold = null;
            lock (owner.gate)
            {
                if (owner.HoldAfterBytes is { } holdAfter)
                {
                    if (this.delivered >= holdAfter)
                    {
                        owner.holdReached.TrySetResult();
                        hold = owner.release.Task;
                    }
                    else
                    {
                        limit = (int)Math.Min(limit, holdAfter - this.delivered);
                    }
                }
            }

            if (hold is not null)
            {
                await hold.WaitAsync(cancellationToken);
            }

            if (breakAfter is { } limitBeforeBreak)
            {
                if (this.delivered >= limitBeforeBreak)
                {
                    throw new IOException("注入的断线");
                }

                limit = (int)Math.Min(limit, limitBeforeBreak - this.delivered);
            }

            if (owner.ReadDelay > TimeSpan.Zero)
            {
                await Task.Delay(owner.ReadDelay, cancellationToken);
            }

            var read = await inner.ReadAsync(buffer[..limit], cancellationToken);
            this.delivered += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref this.disposed, 1) == 0)
            {
                inner.Dispose();
                owner.Done();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>线程安全地记录 <see cref="ContentUpdater.Changed"/>。</summary>
internal sealed class StateRecorder
{
    private readonly List<ContentUpdaterSnapshot> snapshots = [];

    public StateRecorder(ContentUpdater updater)
    {
        updater.Changed += (_, snapshot) =>
        {
            lock (this.snapshots)
            {
                this.snapshots.Add(snapshot);
            }
        };
    }

    public IReadOnlyList<ContentUpdaterSnapshot> Snapshots
    {
        get
        {
            lock (this.snapshots)
            {
                return [.. this.snapshots];
            }
        }
    }

    /// <summary>状态序列，连续相同的状态（进度更新）合并为一个。</summary>
    public IReadOnlyList<ContentUpdaterState> States()
    {
        var states = new List<ContentUpdaterState>();
        foreach (var snapshot in this.Snapshots)
        {
            if (states.Count == 0 || states[^1] != snapshot.State)
            {
                states.Add(snapshot.State);
            }
        }

        return states;
    }

    public void Clear()
    {
        lock (this.snapshots)
        {
            this.snapshots.Clear();
        }
    }
}
