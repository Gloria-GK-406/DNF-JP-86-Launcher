namespace Dfo.Launcher.Contracts.Manifests;

/// <summary>启动器配置文件（设计稿第 5.2 节），由发布工具生成并签名。</summary>
public sealed record LauncherManifest
{
    public required string Version { get; init; }

    /// <summary>安装包 zip 的绝对 URL。</summary>
    public required string Url { get; init; }

    /// <summary>安装包的 sha256，64 位小写十六进制。</summary>
    public required string Sha256 { get; init; }

    public required long Size { get; init; }

    public string? Signature { get; init; }
}
