namespace Dfo.Launcher.Contracts.Manifests;

/// <summary>游戏内容版本文件（设计稿第 6.3 节），由发布工具生成并签名。</summary>
public sealed record ContentManifest
{
    public const int CurrentSchema = 1;

    /// <summary>每次启动都要校验的 PVF 在版本文件中的路径。</summary>
    public const string PvfPath = "Script.pvf";

    public required int Schema { get; init; }

    public required string Version { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>对象下载地址前缀，绝对 URL，以 <c>/</c> 结尾。</summary>
    public required string ObjectBase { get; init; }

    /// <summary>该版本受管文件的完整列表。</summary>
    public required IReadOnlyList<ManifestFile> Files { get; init; }

    /// <summary>永不被内容更新覆盖或删除的路径模式。</summary>
    public IReadOnlyList<string> Protect { get; init; } = [];

    /// <summary>Ed25519 签名（base64），覆盖除自身外的全部内容。</summary>
    public string? Signature { get; init; }

    /// <summary>按相对路径查找文件，忽略大小写；反斜杠视同 <c>/</c>。</summary>
    public ManifestFile? FindFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var normalized = path.Replace('\\', '/');
        foreach (var file in this.Files)
        {
            if (string.Equals(file.Path, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary><c>Script.pvf</c> 的条目；版本文件不含它时为 null。</summary>
    public ManifestFile? FindPvf() => this.FindFile(PvfPath);

    /// <summary>
    /// 对象相对 <see cref="ObjectBase"/> 的键：<c>&lt;sha256 前两位&gt;/&lt;sha256&gt;</c>，一律小写（BD-003）。
    /// 发布工具写对象、启动器下载对象都用这一条规则。
    /// </summary>
    public static string GetObjectKey(string sha256)
    {
        ArgumentException.ThrowIfNullOrEmpty(sha256);
        if (sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException($"sha256 不是 64 位十六进制：{sha256}", nameof(sha256));
        }

        var lower = sha256.ToLowerInvariant();
        return lower[..2] + "/" + lower;
    }

    /// <summary>
    /// 文件对象的下载地址：<see cref="ObjectBase"/> + <see cref="GetObjectKey"/>。
    /// <see cref="ObjectBase"/> 缺少末尾 <c>/</c> 时按有 <c>/</c> 处理。
    /// </summary>
    public Uri GetObjectUri(ManifestFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var objectBase = this.ObjectBase.EndsWith('/') ? this.ObjectBase : this.ObjectBase + "/";
        return new Uri(new Uri(objectBase, UriKind.Absolute), GetObjectKey(file.Sha256));
    }
}

/// <summary>版本文件中的一个受管文件。</summary>
public sealed record ManifestFile
{
    /// <summary>以 <c>/</c> 分隔的相对路径。</summary>
    public required string Path { get; init; }

    public required long Size { get; init; }

    /// <summary>64 位小写十六进制。</summary>
    public required string Sha256 { get; init; }

    /// <summary>对象以 zstd 压缩存放时的压缩后大小；原样存放时为 null。</summary>
    public long? Zsize { get; init; }
}
