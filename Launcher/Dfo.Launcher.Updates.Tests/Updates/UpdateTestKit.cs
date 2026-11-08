using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.Tests.Mocks;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>网关 stub 收到的一次请求。</summary>
internal sealed record StubRequest(HttpMethod Method, string PathAndQuery, string? Body);

/// <summary>进程内假网关：按请求返回预设响应，记录收到的请求。</summary>
internal sealed class StubGatewayHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public const string BaseUrl = "https://gateway.example/root/";

    private readonly List<StubRequest> requests = [];

    public IReadOnlyList<StubRequest> Requests
    {
        get
        {
            lock (this.requests)
            {
                return [.. this.requests];
            }
        }
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string body, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    public static HttpResponseMessage NoVersion() =>
        Json(HttpStatusCode.NotFound, """{"code":"no_version","message":"还没有有效的游戏版本。"}""");

    /// <summary><c>content</c> 返回给定原文，其他路径 404。</summary>
    public static StubGatewayHandler ServingContent(string manifestJson) =>
        new(request => request.RequestUri!.AbsolutePath.EndsWith("/" + GatewayRoutes.Content, StringComparison.Ordinal)
            ? Json(HttpStatusCode.OK, manifestJson)
            : Json(HttpStatusCode.NotFound, """{"code":"not_found","message":"x"}"""));

    public GatewayClient CreateClient(TimeSpan? timeout = null) =>
        new(new HttpClient(this) { BaseAddress = new Uri(BaseUrl), Timeout = timeout ?? TimeSpan.FromSeconds(5) });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (this.requests)
        {
            this.requests.Add(new StubRequest(request.Method, request.RequestUri!.PathAndQuery, body));
        }

        return respond(request);
    }
}

/// <summary>
/// 一个测试用游戏目录加一把签名密钥：按"路径 → 内容"生成版本文件并签名、写游戏文件、写 <c>installed.json</c>。
/// </summary>
internal sealed class GameFixture : IDisposable
{
    public const string ObjectBase = "https://cdn.example.com/objects/";

    private readonly TempDirectory directory = new("dfo-updates-tests");

    public Ed25519KeyPair Keys { get; } = Ed25519KeyPair.Generate();

    public UpdateTrust Trust => UpdateTrust.FromPublicKey(this.Keys.PublicKey);

    public string GameDirectory => this.directory.Path;

    public static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    public string PathOf(string relative) => this.directory.PathOf(relative);

    public string WriteFile(string relative, byte[] content) => this.directory.WriteFile(relative, content);

    public void WriteFiles(IReadOnlyDictionary<string, byte[]> files)
    {
        foreach (var (path, content) in files)
        {
            this.WriteFile(path, content);
        }
    }

    /// <summary>未签名的版本文件节点；<paramref name="zsizes"/> 给出部分文件的 <c>zsize</c>。</summary>
    public static JsonObject ManifestNode(
        string version,
        IReadOnlyDictionary<string, byte[]> files,
        IReadOnlyList<string>? protect = null,
        IReadOnlyDictionary<string, long>? zsizes = null)
    {
        var array = new JsonArray();
        foreach (var (path, content) in files)
        {
            var entry = new JsonObject
            {
                ["path"] = path,
                ["size"] = content.LongLength,
                ["sha256"] = Sha256(content),
            };
            if (zsizes is not null && zsizes.TryGetValue(path, out var zsize))
            {
                entry["zsize"] = zsize;
            }

            array.Add(entry);
        }

        var protectArray = new JsonArray();
        foreach (var pattern in protect ?? ProtectMatcher.DefaultPatterns)
        {
            protectArray.Add(pattern);
        }

        return new JsonObject
        {
            ["schema"] = 1,
            ["version"] = version,
            ["createdAt"] = "2026-11-09T00:00:00Z",
            ["objectBase"] = ObjectBase,
            ["files"] = array,
            ["protect"] = protectArray,
        };
    }

    public string Sign(JsonObject node) => new Ed25519Signer(this.Keys.PrivateKey).Sign(node.ToJsonString());

    public string Manifest(
        string version,
        IReadOnlyDictionary<string, byte[]> files,
        IReadOnlyList<string>? protect = null,
        IReadOnlyDictionary<string, long>? zsizes = null) =>
        this.Sign(ManifestNode(version, files, protect, zsizes));

    public void WriteInstalled(string manifestJson) => InstallState.Write(this.GameDirectory, manifestJson);

    public VerifiedContentManifest Verify(string manifestJson)
    {
        var verification = ContentManifestVerifier.Verify(manifestJson, this.Trust, this.GameDirectory);
        Assert.True(verification.Succeeded, string.Join("；", verification.Errors));
        return verification.Manifest!;
    }

    /// <summary>游戏目录下全部目录与文件（相对路径 → 内容的 sha256，目录记为 <c>&lt;dir&gt;</c>）。</summary>
    public SortedDictionary<string, string> Snapshot()
    {
        var snapshot = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(this.GameDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(this.GameDirectory, entry).Replace('\\', '/');
            snapshot[relative] = Directory.Exists(entry) ? "<dir>" : Sha256(File.ReadAllBytes(entry));
        }

        return snapshot;
    }

    public void Dispose() => this.directory.Dispose();
}

/// <summary>同步记录进度，并可在回调里执行动作（如取消）。</summary>
internal sealed class RecordingProgress<T>(Action<T>? onReport = null) : IProgress<T>
{
    private readonly List<T> reports = [];

    public IReadOnlyList<T> Reports => this.reports;

    public void Report(T value)
    {
        this.reports.Add(value);
        onReport?.Invoke(value);
    }
}
