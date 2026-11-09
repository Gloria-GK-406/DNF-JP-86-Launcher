namespace Dfo.Launcher.Gateway.Releases;

/// <summary>预检中的一项错误。<see cref="Code"/> 取 <see cref="Admin.AdminErrorCodes"/> 中的版本类错误码。</summary>
public sealed record ReleaseError(string Code, string Message);

/// <summary>一次 CDN 抽查。</summary>
/// <param name="Path">版本文件中的路径。</param>
/// <param name="Url">对象地址（<see cref="Contracts.Manifests.ContentManifest.GetObjectUri"/>）。</param>
/// <param name="StatusCode">最后一个请求的 HTTP 状态码；连接失败或超时时为 null。</param>
/// <param name="Method">得出结论的请求：<c>HEAD</c>，或 HEAD 不支持时的 <c>GET</c>（<c>Range: bytes=0-0</c>）。</param>
public sealed record SpotCheck(string Path, string Sha256, string Url, bool Ok, int? StatusCode, string Method, string? Detail);

/// <summary>
/// <c>POST versions/content/preview</c> 的结果（不写库）。<see cref="Valid"/> 为 false 时
/// <see cref="Errors"/> 非空；版本文件签名有效且能解析时，其余字段才有值。
/// </summary>
public sealed record ContentPreview
{
    public required bool Valid { get; init; }

    public required IReadOnlyList<ReleaseError> Errors { get; init; }

    /// <summary>当前是否在维护中。</summary>
    public required bool Maintenance { get; init; }

    public string? Version { get; init; }

    public string? ObjectBase { get; init; }

    public int? FileCount { get; init; }

    /// <summary>全部文件的 <c>size</c> 之和。</summary>
    public long? TotalSize { get; init; }

    /// <summary><c>Script.pvf</c> 的 sha256；版本文件不含它时为 null。</summary>
    public string? PvfSha256 { get; init; }

    /// <summary>比较基准：当前有效版本号；还没有有效版本时为 null（所有文件都算新增）。</summary>
    public string? BaseVersion { get; init; }

    /// <summary>相对有效版本新增或变更的文件数。</summary>
    public int? ChangedFiles { get; init; }

    /// <summary>玩家需下载的字节数：新增与变更文件的 <c>zsize</c>，没有就取 <c>size</c>。</summary>
    public long? DownloadBytes { get; init; }

    /// <summary>有效版本有、这一版没有的文件数。</summary>
    public int? RemovedFiles { get; init; }

    /// <summary>有效版本引用、这一版不再引用的对象 sha256（小写，按序数排序）：确认新版本正常后可从 CDN 删除。</summary>
    public IReadOnlyList<string>? UnusedObjects { get; init; }

    /// <summary><see cref="UnusedObjects"/> 在 CDN 上占用的字节数（每个对象取 <c>zsize</c>，没有就取 <c>size</c>）。</summary>
    public long? UnusedBytes { get; init; }

    /// <summary>CDN 抽查结果；前面的校验失败时不抽查，为空。</summary>
    public IReadOnlyList<SpotCheck> SpotChecks { get; init; } = [];
}

/// <summary><c>POST versions/launcher/preview</c> 的结果（不写库）。</summary>
public sealed record LauncherPreview
{
    public required bool Valid { get; init; }

    public required IReadOnlyList<ReleaseError> Errors { get; init; }

    public string? Version { get; init; }

    public string? Url { get; init; }

    public long? Size { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>当前有效的启动器版本号；还没有时为 null。</summary>
    public string? BaseVersion { get; init; }

    /// <summary>是否已下载安装包并核对 sha256 与大小；前面的校验失败时为 false。</summary>
    public bool PackageVerified { get; init; }
}
