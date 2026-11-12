using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Mocks;
using Dfo.Launcher.Updates.SelfUpdate;
using Dfo.Launcher.Updates.Tests.Mocks;
using Dfo.Launcher.Updates.Tests.Updates;
using Dfo.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.SelfUpdate;

/// <summary>
/// 自更新测试场景：真实发布工具（<c>launcher</c> 命令）生成安装包与签名的启动器配置，<see cref="MockCdn"/> 提供下载，
/// 假网关返回"当前有效的启动器配置"。游戏目录按 BD-007 布局，正在运行的是 <see cref="RunningVersion"/>。
/// </summary>
internal sealed class SelfUpdateScenario : IAsyncDisposable
{
    public const string RunningVersion = "1.0.0";

    /// <summary>测试里的重试不等待。</summary>
    public static readonly IReadOnlyList<TimeSpan> NoDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];

    private readonly TempDirectory root = new("dfo-selfupdate-tests");
    private readonly List<ProcessStartInfo> started = [];
    private readonly List<LauncherDownloadRequest> linkRequests = [];
    private string? launcherManifest;
    private MockCdn cdn = null!;

    private SelfUpdateScenario()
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

    public string LauncherDirectory => LauncherLayout.GetLauncherDirectory(this.GameDirectory);

    public string StagingDirectory => LauncherLayout.GetStagingDirectory(this.GameDirectory);

    public string PointerPath => LauncherLayout.GetCurrentPath(this.GameDirectory);

    public string BootstrapperPath => LauncherLayout.GetBootstrapperPath(this.GameDirectory);

    public MockCdn Cdn => this.cdn;

    public CdnHandler Handler { get; }

    public HttpClient Http { get; }

    public StubGatewayHandler Gateway { get; }

    public IReadOnlyList<ProcessStartInfo> Started
    {
        get
        {
            lock (this.started)
            {
                return [.. this.started];
            }
        }
    }

    /// <summary>启动场景并装好正在运行的版本：<c>app-1.0.0</c>、已确认的 <c>current.json</c>、游戏目录中的引导器。</summary>
    public static async Task<SelfUpdateScenario> StartAsync()
    {
        var scenario = new SelfUpdateScenario();
        scenario.cdn = await MockCdn.StartAsync(scenario.CdnRoot);
        scenario.InstallVersion(RunningVersion, Bytes("bootstrapper 1"));
        scenario.WriteFile(LauncherLayout.BootstrapperExeName, Bytes("bootstrapper 1"));
        CurrentPointer.Write(scenario.PointerPath, new CurrentPointer(RunningVersion, null, true, 0));
        return scenario;
    }

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>不可压缩、按种子确定的内容：让安装包足够大，续传与断线测试有字节可切。</summary>
    public static byte[] Noise(int size, string seed)
    {
        var bytes = new byte[size];
        new Random(StringComparer.Ordinal.GetHashCode(seed) & 0x7fffffff).NextBytes(bytes);
        return bytes;
    }

    /// <summary>一个启动器版本的发布目录内容；<paramref name="bootstrapper"/> 为 null 时不带引导器。</summary>
    public static Dictionary<string, byte[]> LauncherFiles(string version, string? bootstrapper = "bootstrapper 1") =>
        bootstrapper is null
            ? new()
            {
                [LauncherLayout.LauncherExeName] = Bytes("launcher exe " + version),
                ["Dfo.Launcher.dll"] = Noise(64 * 1024, version),
                ["wwwroot/css/app.css"] = Bytes("body{} /* " + version + " */"),
            }
            : new()
            {
                [LauncherLayout.LauncherExeName] = Bytes("launcher exe " + version),
                ["Dfo.Launcher.dll"] = Noise(64 * 1024, version),
                ["wwwroot/css/app.css"] = Bytes("body{} /* " + version + " */"),
                [LauncherLayout.BootstrapperExeName] = Bytes(bootstrapper),
            };

    public string AppDirectory(string version) => LauncherLayout.GetAppDirectory(this.GameDirectory, version);

    public string PathOf(string relative) =>
        Path.Combine(this.GameDirectory, relative.Replace('/', Path.DirectorySeparatorChar));

    public string WriteFile(string relative, byte[] content)
    {
        var path = this.PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>在 <c>launcher/app-&lt;版本&gt;/</c> 放一个可启动的版本（带 <c>Dfo.Launcher.exe</c>）。</summary>
    public void InstallVersion(string version, byte[]? bootstrapper = null)
    {
        this.WriteFile($"launcher/app-{version}/{LauncherLayout.LauncherExeName}", Bytes("launcher exe " + version));
        if (bootstrapper is not null)
        {
            this.WriteFile($"launcher/app-{version}/{LauncherLayout.BootstrapperExeName}", bootstrapper);
        }
    }

    /// <summary>用发布工具发布一个启动器版本，并让假网关把它作为有效版本返回。</summary>
    public LauncherPublishResult Publish(string version, IReadOnlyDictionary<string, byte[]>? files = null)
    {
        var source = this.root.PathOf("source-" + version);
        foreach (var (path, content) in files ?? LauncherFiles(version))
        {
            this.root.WriteFile("source-" + version + "/" + path, content);
        }

        return this.PublishSource(source, version);
    }

    /// <summary>把现成的 zip 交给发布工具（用于构造越界条目等坏安装包）。</summary>
    public LauncherPublishResult PublishZip(string version, Action<System.IO.Compression.ZipArchive> build)
    {
        var zipPath = this.root.PathOf($"zips/{version}.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            build(archive);
        }

        return this.PublishSource(zipPath, version);
    }

    /// <summary>用场景的密钥签一份启动器配置（用于构造大小、sha 不符等情况）。</summary>
    public string Sign(LauncherManifest manifest) =>
        new Ed25519Signer(File.ReadAllText(this.Keys.PrivateKeyPath).Trim())
            .Sign(JsonSerializer.Serialize(manifest with { Signature = null }, ContractJson.Options));

    public void Serve(string? manifestJson) => this.launcherManifest = manifestJson;

    /// <summary>
    /// 非空时网关实现安装包签发接口（<see cref="GatewayRoutes.LauncherDownload"/>）：参数是请求体与当前启动器配置，返回响应。
    /// 为空时这个接口回 404 <c>not_found</c>，与没有这个接口的旧网关相同。
    /// </summary>
    public Func<LauncherDownloadRequest, LauncherManifest?, HttpResponseMessage>? LauncherLinks { get; set; }

    /// <summary>网关收到的安装包签发请求，按收到的顺序。</summary>
    public IReadOnlyList<LauncherDownloadRequest> LinkRequests
    {
        get
        {
            lock (this.linkRequests)
            {
                return [.. this.linkRequests];
            }
        }
    }

    /// <summary>
    /// 让网关为当前启动器配置签发链接：配置里的地址加 <c>?sign=&lt;序号&gt;</c>，有效期 <paramref name="lifetime"/>（默认 10 分钟）。
    /// </summary>
    public void SignLinks(TimeSpan? lifetime = null)
    {
        var issued = 0;
        this.LauncherLinks = (request, manifest) =>
        {
            var url = manifest!.Url + "?sign=" + Interlocked.Increment(ref issued).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var body = new LauncherDownloadResponse(manifest.Version, url, DateTimeOffset.UtcNow + (lifetime ?? TimeSpan.FromMinutes(10)));
            return StubGatewayHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(body, ContractJson.Options));
        };
    }

    public LauncherSelfUpdater CreateUpdater(
        string? appDirectory = null,
        UpdateTrust? trust = null,
        HttpClient? http = null,
        bool disabled = false) =>
        new(
            this.Gateway.CreateClient(),
            trust ?? this.Trust,
            this.GameDirectory,
            http ?? this.Http,
            new LauncherSelfUpdaterOptions
            {
                AppDirectory = appDirectory ?? this.AppDirectory(RunningVersion),
                RetryDelays = NoDelays,
                ProgressInterval = TimeSpan.Zero,
                ProcessStarter = info =>
                {
                    lock (this.started)
                    {
                        this.started.Add(info);
                    }

                    return true;
                },
                Disabled = disabled,
            });

    public CurrentPointer? Pointer() => CurrentPointer.Read(this.PointerPath).Pointer;

    public byte[] PointerBytes() => File.ReadAllBytes(this.PointerPath);

    /// <summary><c>launcher/</c> 下的目录名（排序）。</summary>
    public IReadOnlyList<string> LauncherDirectories() =>
        [.. Directory.EnumerateDirectories(this.LauncherDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    public IReadOnlyList<string> StagingFiles() =>
        Directory.Exists(this.StagingDirectory)
            ? [.. Directory.EnumerateFiles(this.StagingDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal)!]
            : [];

    /// <summary>目录下全部文件（相对路径 → 内容）。</summary>
    public static SortedDictionary<string, string> Files(string directory)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            files[Path.GetRelativePath(directory, file).Replace('\\', '/')] = GameFixture.Sha256(File.ReadAllBytes(file));
        }

        return files;
    }

    public static SortedDictionary<string, string> Expected(IReadOnlyDictionary<string, byte[]> files) =>
        new(files.ToDictionary(pair => pair.Key, pair => GameFixture.Sha256(pair.Value)), StringComparer.Ordinal);

    /// <summary>发往 CDN 的对启动器安装包的请求，按发出顺序（客户端侧记录，见 <see cref="CdnHandler.Sent"/>）。</summary>
    public IReadOnlyList<CdnRequest> PackageRequests() =>
        [.. this.Handler.Sent.Where(request => request.Path.StartsWith("/launcher/", StringComparison.Ordinal))];

    public async ValueTask DisposeAsync()
    {
        this.Http.Dispose();
        await this.cdn.DisposeAsync();
        this.root.Dispose();
    }

    private LauncherPublishResult PublishSource(string source, string version)
    {
        var result = LauncherPublisher.Publish(new LauncherPublishOptions(
            source,
            version,
            this.Keys.PrivateKeyPath,
            this.CdnRoot,
            this.cdn.BaseUri.ToString()));
        this.Serve(File.ReadAllText(result.ManifestPath));
        return result;
    }

    private HttpResponseMessage RespondGateway(HttpRequestMessage request)
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("/" + GatewayRoutes.LauncherDownload, StringComparison.Ordinal)
            && this.LauncherLinks is { } links)
        {
            var body = JsonSerializer.Deserialize<LauncherDownloadRequest>(
                request.Content!.ReadAsStringAsync().GetAwaiter().GetResult(),
                ContractJson.Options)!;
            lock (this.linkRequests)
            {
                this.linkRequests.Add(body);
            }

            var manifest = this.launcherManifest is { } current
                ? JsonSerializer.Deserialize<LauncherManifest>(current, ContractJson.Options)
                : null;
            return links(body, manifest);
        }

        if (!request.RequestUri!.AbsolutePath.EndsWith("/" + GatewayRoutes.Launcher, StringComparison.Ordinal))
        {
            return StubGatewayHandler.Json(HttpStatusCode.NotFound, """{"code":"not_found","message":"x"}""");
        }

        return this.launcherManifest is { } json
            ? StubGatewayHandler.Json(HttpStatusCode.OK, json)
            : StubGatewayHandler.Json(HttpStatusCode.NotFound, """{"code":"no_version","message":"还没有有效的启动器版本。"}""");
    }
}
