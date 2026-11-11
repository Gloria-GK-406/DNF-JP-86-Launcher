using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Mocks;
using Dfo.ReleaseTool;

namespace Dfo.Launcher.Gateway.Tests.Infrastructure;

/// <summary>
/// 版本测试的发布环境：临时目录里的签名密钥、客户端源目录与 CDN 根目录，
/// 用发布工具（TASK-02）的核心类生成真实的对象、版本文件与安装包，由 mock CDN（TASK-03）提供下载。
/// </summary>
internal sealed class ReleaseWorkspace : IAsyncDisposable
{
    private readonly string root;
    private int sourceCounter;

    private ReleaseWorkspace(string root, Ed25519KeyPair keys, MockCdn cdn)
    {
        this.root = root;
        this.Keys = keys;
        this.Cdn = cdn;
        this.KeyPath = Path.Combine(root, "keys", "signing.key");
        Directory.CreateDirectory(Path.GetDirectoryName(this.KeyPath)!);
        File.WriteAllText(this.KeyPath, keys.PrivateKey + "\n");
    }

    public Ed25519KeyPair Keys { get; }

    public string PublicKey => this.Keys.PublicKey;

    public string KeyPath { get; }

    public MockCdn Cdn { get; }

    /// <summary>CDN 根目录（发布工具的输出目录）。</summary>
    public string CdnRoot => this.Cdn.Root;

    public string ObjectBase => new Uri(this.Cdn.BaseUri, "objects/").AbsoluteUri;

    public static async Task<ReleaseWorkspace> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "dfo-gateway-release-tests", Guid.NewGuid().ToString("N"));
        var cdnRoot = Path.Combine(root, "cdn");
        Directory.CreateDirectory(cdnRoot);
        var cdn = await MockCdn.StartAsync(cdnRoot);
        return new ReleaseWorkspace(root, Ed25519KeyPair.Generate(), cdn);
    }

    /// <summary>
    /// 用 <see cref="ContentPublisher"/> 发布一个游戏版本：写对象、生成并签名版本文件。
    /// <paramref name="basePath"/> 为上一版版本文件时，发布工具同时算出差异（用来与网关的差异摘要对照）。
    /// </summary>
    public ContentPublishResult PublishContent(string version, IReadOnlyDictionary<string, byte[]> files, string? basePath = null)
    {
        var source = this.WriteSource(files);
        return new ContentPublisher().Publish(new ContentPublishOptions(
            source,
            version,
            this.KeyPath,
            this.CdnRoot,
            this.ObjectBase,
            basePath));
    }

    /// <summary>用 <see cref="LauncherPublisher"/> 打包并签名一个启动器版本，安装包放在 CDN 的 <c>launcher/</c> 下。</summary>
    public LauncherPublishResult PublishLauncher(string version, IReadOnlyDictionary<string, byte[]> files) =>
        LauncherPublisher.Publish(new LauncherPublishOptions(
            this.WriteSource(files),
            version,
            this.KeyPath,
            this.CdnRoot,
            this.Cdn.BaseUri.AbsoluteUri));

    /// <summary>用本工作区的私钥签名任意 JSON。</summary>
    public string Sign(string json) => new Ed25519Signer(this.Keys.PrivateKey).Sign(json);

    /// <summary>CDN 上某个对象的本地文件。</summary>
    public string ObjectPath(string sha256) => new ObjectStore(this.CdnRoot).GetObjectPath(sha256);

    public async ValueTask DisposeAsync()
    {
        await this.Cdn.DisposeAsync();
        for (var attempt = 0; attempt < 10 && Directory.Exists(this.root); attempt++)
        {
            try
            {
                Directory.Delete(this.root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }

    private string WriteSource(IReadOnlyDictionary<string, byte[]> files)
    {
        var source = Path.Combine(this.root, "sources", (++this.sourceCounter).ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine(source, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }

        return source;
    }
}
