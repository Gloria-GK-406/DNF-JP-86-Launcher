using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Content;

/// <summary><see cref="ContentUpdateChecker.CheckAsync"/> 的结果状态。</summary>
public enum ContentCheckStatus
{
    /// <summary>构建没有配置信任根：没有访问网络，也没有读写任何文件。</summary>
    TrustNotConfigured,

    /// <summary>网关调用失败（见 <see cref="ContentCheckResult.ErrorCode"/>）。</summary>
    GatewayError,

    /// <summary>网关还没有有效游戏版本（<c>no_version</c>）。是否允许开始游戏由界面层决定。</summary>
    NoRemoteVersion,

    /// <summary>版本文件签名无效或校验失败（见 <see cref="ContentCheckResult.Errors"/>）；整份拒绝，不写任何文件。</summary>
    InvalidManifest,

    /// <summary>没有可用的版本信息，需要重建（全量校验后下载差异，见 <see cref="ContentCheckResult.RepairReason"/>）。</summary>
    NeedsRepair,

    /// <summary>
    /// 没有 <c>installed.json</c>，目录里也没有 <c>DNF.exe</c> 与 <c>Script.pvf</c>：不像游戏客户端。
    /// 不提供重建，免得往一个空目录里下载整个客户端；没有目标版本文件。
    /// </summary>
    NotGameDirectory,

    UpToDate,

    /// <summary>有需要下载或删除的文件，见 <see cref="ContentCheckResult.Plan"/>。</summary>
    UpdateAvailable,
}

/// <summary>需要重建版本信息的原因。</summary>
public enum RepairReason
{
    /// <summary>没有 <c>installed.json</c>：网盘下载或手工拷贝的客户端。</summary>
    MissingInstalled,

    /// <summary><c>installed.json</c> 存在但解析不出版本文件。</summary>
    CorruptInstalled,

    /// <summary>上次更新没有完成，应用记录（<c>applying.json</c>）损坏。</summary>
    CorruptPending,
}

/// <summary>检查更新的结果。</summary>
public sealed record ContentCheckResult
{
    /// <summary><see cref="ContentCheckResult.ErrorCode"/>：签名无效。</summary>
    public const string InvalidSignatureCode = "invalid_signature";

    /// <summary><see cref="ContentCheckResult.ErrorCode"/>：签名有效但内容不合规则。</summary>
    public const string InvalidManifestCode = "invalid_manifest";

    /// <summary><see cref="InvalidSignatureCode"/> 时给界面的消息。</summary>
    public const string InvalidSignatureMessage = "更新文件的签名无效。";

    /// <summary><see cref="InvalidManifestCode"/> 时给界面的消息；具体原因见 <see cref="Errors"/>。</summary>
    public const string InvalidManifestMessage = "更新文件无效。";

    public required ContentCheckStatus Status { get; init; }

    /// <summary><see cref="ContentCheckStatus.GatewayError"/>、<see cref="ContentCheckStatus.InvalidManifest"/> 时的错误码。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>给界面的简短中文消息。<see cref="ContentCheckStatus.InvalidManifest"/> 时不含具体原因。</summary>
    public string? Message { get; init; }

    /// <summary><see cref="ContentCheckStatus.InvalidManifest"/> 时的具体原因（含规则说明），只供日志与排查，不显示给玩家。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>目标版本文件：<see cref="ContentCheckStatus.NeedsRepair"/>、<see cref="ContentCheckStatus.UpToDate"/>、
    /// <see cref="ContentCheckStatus.UpdateAvailable"/> 时非空，供"检查并修复"直接使用。</summary>
    public VerifiedContentManifest? Target { get; init; }

    /// <summary>本地已安装版本；<see cref="ContentCheckStatus.NeedsRepair"/> 时为空。</summary>
    public InstalledContent? Installed { get; init; }

    /// <summary><see cref="ContentCheckStatus.UpdateAvailable"/> 时的更新计划。</summary>
    public ContentUpdatePlan? Plan { get; init; }

    /// <summary><see cref="ContentCheckStatus.NeedsRepair"/> 时的原因。</summary>
    public RepairReason? RepairReason { get; init; }

    /// <summary>未提交的应用记录（<see cref="InstallState.ReadPending"/>）；"检查并修复"按它们补充删除集合。</summary>
    public IReadOnlyList<InstalledContent> Pending { get; init; } = [];

    /// <summary>只有 <see cref="ContentCheckStatus.UpToDate"/> 时才能开始游戏。</summary>
    public bool AllowsGameStart => this.Status == ContentCheckStatus.UpToDate;
}

/// <summary>要下载的一个文件。</summary>
/// <param name="File">版本文件中的条目（目标路径与解压后的 sha256、大小）。</param>
/// <param name="ObjectUri">对象下载地址（<see cref="ContentManifest.GetObjectUri"/>）。</param>
/// <param name="DownloadBytes">要下载的字节数：有 <c>zsize</c> 时为 <c>zsize</c>，否则为 <c>size</c>。</param>
public sealed record PlannedDownload(ManifestFile File, Uri ObjectUri, long DownloadBytes);

/// <summary>更新或修复的计划，由下载与应用（TASK-08）执行。</summary>
public sealed record ContentUpdatePlan
{
    /// <summary>已安装版本；修复且没有 <c>installed.json</c> 时为空。</summary>
    public string? InstalledVersion { get; init; }

    public required string TargetVersion { get; init; }

    /// <summary>目标版本文件（已验签、已校验）与原文；应用完成后把原文写入 <c>installed.json</c>。</summary>
    public required VerifiedContentManifest Target { get; init; }

    public required IReadOnlyList<PlannedDownload> Downloads { get; init; }

    /// <summary>要删除的文件的相对路径（以 <c>/</c> 分隔），已排除命中新 <c>protect</c> 与不合法的路径。</summary>
    public required IReadOnlyList<string> Deletes { get; init; }

    /// <summary>
    /// <see cref="Deletes"/> 中只来自未提交应用记录的路径（不在 <c>installed.json</c> 相对目标的删除集合里）→
    /// 这些记录里同一路径的 sha256。应用时本地文件的 sha256 等于其中之一才删除，否则视为用户自己的文件保留。
    /// 不在此表中的删除路径照常删除。键忽略大小写。
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> RecordOnlyDeletes { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    public long TotalDownloadBytes => this.Downloads.Sum(download => download.DownloadBytes);

    /// <summary>本地 <c>Script.pvf</c> 与目标版本不一致（或缺失），更新完成前不能开始游戏。</summary>
    public bool PvfMismatch { get; init; }

    /// <summary>由"检查并修复"（全量哈希）生成。</summary>
    public bool IsRepair { get; init; }

    public bool IsEmpty => this.Downloads.Count == 0 && this.Deletes.Count == 0;
}

/// <summary>修复扫描进度。</summary>
/// <param name="ScannedFiles">已比对完的文件数。</param>
/// <param name="TotalFiles">版本文件中的文件数。</param>
/// <param name="ScannedBytes">已扫描的字节数（按版本文件中的 <c>size</c> 计；正在扫描的文件按已读字节计）。</param>
/// <param name="TotalBytes">版本文件中全部文件的 <c>size</c> 之和。</param>
/// <param name="CurrentPath">正在扫描的文件；扫描结束时为空。</param>
public sealed record RepairScanProgress(int ScannedFiles, int TotalFiles, long ScannedBytes, long TotalBytes, string? CurrentPath);
