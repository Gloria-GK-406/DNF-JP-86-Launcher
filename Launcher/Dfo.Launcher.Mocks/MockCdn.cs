using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;

namespace Dfo.Launcher.Mocks;

/// <summary>
/// CDN 收到的一次请求。<paramref name="Range"/> 为请求的 <c>Range</c> 头，没有时为 null。
/// <paramref name="StatusCode"/> 在响应开始发送时填上；为 null 表示还没有开始响应（仍在处理，或连接在响应前就断了）。
/// <paramref name="ReceivedAt"/> 是请求到达的时间。
/// </summary>
public sealed record MockCdnRequest(string Method, string Path, string? Range, int? StatusCode, DateTimeOffset ReceivedAt);

/// <summary>
/// mock CDN：把一个目录（通常是发布工具的输出目录）当静态文件托管，支持 Range；
/// 删除目录里的文件即可模拟 404（文件以允许删除的方式打开，前一个响应的句柄不会挡住删除，
/// 见 <see cref="DeletableFileProvider"/>）。记录每个请求的路径、Range 头与状态码。
/// 请求一到达就记一条（顺序即到达顺序），状态码在响应开始时补到同一条上，
/// 所以按记录断言请求顺序或条数时，不受响应体何时写完、连接何时被对方放弃的影响。
/// </summary>
public sealed class MockCdn : IAsyncDisposable
{
    public const string RequestsPath = "/mock/requests";

    private readonly object gate = new();
    private readonly List<Entry> requests = [];
    private WebApplication? app;
    private PhysicalFileProvider? fileProvider;

    private MockCdn(string root)
    {
        this.Root = root;
    }

    /// <summary>实际监听地址，形如 <c>http://127.0.0.1:54321/</c>。</summary>
    public Uri BaseUri { get; private set; } = null!;

    /// <summary>托管的目录（绝对路径）。</summary>
    public string Root { get; }

    /// <summary>请求记录（快照），不含 <c>/mock/*</c> 控制接口。</summary>
    public IReadOnlyList<MockCdnRequest> Requests
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.requests.Select(entry => entry.ToRecord())];
            }
        }
    }

    /// <param name="root">要托管的目录，必须存在。</param>
    /// <param name="port">0 表示随机端口。</param>
    /// <param name="controlEndpoints">是否暴露 <c>GET /mock/requests</c>（独立运行时开启）。</param>
    public static async Task<MockCdn> StartAsync(
        string root,
        int port = 0,
        bool controlEndpoints = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"CDN 根目录不存在：{fullRoot}");
        }

        var cdn = new MockCdn(fullRoot);

        // 不排除点开头或隐藏的文件：CDN 应原样提供发布目录里的一切。
        cdn.fileProvider = new PhysicalFileProvider(fullRoot, ExclusionFilters.None);
        var app = MockHost.CreateBuilder(port).Build();
        if (controlEndpoints)
        {
            app.MapGet(RequestsPath, context => MockGameServer.WriteMockJsonAsync(context, StatusCodes.Status200OK, cdn.Requests));
        }

        app.Use(cdn.RecordAsync);
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new DeletableFileProvider(cdn.fileProvider),
            ServeUnknownFileTypes = true,
            DefaultContentType = "application/octet-stream",
        });

        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            cdn.fileProvider.Dispose();
            throw;
        }

        cdn.app = app;
        cdn.BaseUri = MockHost.GetBaseUri(app);
        return cdn;
    }

    public void ClearRequests()
    {
        lock (this.gate)
        {
            this.requests.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (this.app is { } running)
        {
            this.app = null;
            await running.StopAsync().ConfigureAwait(false);
            await running.DisposeAsync().ConfigureAwait(false);
        }

        this.fileProvider?.Dispose();
        this.fileProvider = null;
    }

    private async Task RecordAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments("/mock", StringComparison.Ordinal))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var range = context.Request.Headers.Range.ToString();
        var entry = new Entry(
            context.Request.Method,
            context.Request.Path.Value ?? string.Empty,
            range.Length == 0 ? null : range,
            DateTimeOffset.UtcNow);
        lock (this.gate)
        {
            this.requests.Add(entry);
        }

        // 响应头发出之前补状态码：调用方收到响应头时，记录里已经有它。
        context.Response.OnStarting(() =>
        {
            this.Complete(entry, context.Response.StatusCode);
            return Task.CompletedTask;
        });

        await next(context).ConfigureAwait(false);
    }

    private void Complete(Entry entry, int statusCode)
    {
        lock (this.gate)
        {
            entry.StatusCode = statusCode;
        }
    }

    /// <summary>可变的记录项，只在 <see cref="gate"/> 内读写；对外给 <see cref="MockCdnRequest"/> 快照。</summary>
    private sealed class Entry(string method, string path, string? range, DateTimeOffset receivedAt)
    {
        public int? StatusCode { get; set; }

        public MockCdnRequest ToRecord() => new(method, path, range, this.StatusCode, receivedAt);
    }
}
