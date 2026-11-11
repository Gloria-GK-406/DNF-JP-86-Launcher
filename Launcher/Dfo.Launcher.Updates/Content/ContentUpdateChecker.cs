using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Updates.Content;

/// <summary>
/// 检查更新（RQ-032、RQ-033，设计稿第 6.5 节）。默认信任本地文件：只比较网关有效版本与 <c>installed.json</c> 的版本号，
/// 唯一例外是 <c>Script.pvf</c>，每次检查都计算它的 sha256。除此之外不读取任何游戏文件。
/// </summary>
public sealed class ContentUpdateChecker(IGatewayClient gateway, UpdateTrust trust)
{
    /// <summary>
    /// 步骤：
    /// <list type="number">
    /// <item>信任根未配置 → <see cref="ContentCheckStatus.TrustNotConfigured"/>，不访问网络、不读写文件；</item>
    /// <item>从网关取版本文件原文：<c>no_version</c> → <see cref="ContentCheckStatus.NoRemoteVersion"/>，其他失败 → <see cref="ContentCheckStatus.GatewayError"/>；</item>
    /// <item>验签并按 <see cref="ManifestValidator"/> 校验，失败 → <see cref="ContentCheckStatus.InvalidManifest"/>；</item>
    /// <item>读 <c>installed.json</c>，缺失或损坏 → <see cref="ContentCheckStatus.NeedsRepair"/>（附目标版本文件与原因）；
    /// 未提交的应用记录（<c>applying.json</c>）损坏同样 → <see cref="ContentCheckStatus.NeedsRepair"/>。
    /// 缺失、没有应用记录、目录里也没有 <c>DNF.exe</c> 与 <c>Script.pvf</c> 时 → <see cref="ContentCheckStatus.NotGameDirectory"/>。
    /// 版本号不大于 <c>installed.json</c> 的记录是提交后清除失败的残留，忽略并顺带再删一次；</item>
    /// <item>版本号不同时按新旧列表求下载集合与删除集合。有版本与目标不同的应用记录时（应用中断后有效版本又变了），
    /// 把每份记录也当作一份旧列表，两个集合都取并集：中断前可能已写入记录版本的内容，只比 <c>installed.json</c> 会漏掉。
    /// 只来自记录的删除路径记入 <see cref="ContentUpdatePlan.RecordOnlyDeletes"/>，应用时哈希相符才删；</item>
    /// <item>目标含 <c>Script.pvf</c> 时（版本号相同也做）计算本地 sha256，不一致、缺失或读不了时加入下载集合并标记 <see cref="ContentUpdatePlan.PvfMismatch"/>；</item>
    /// <item>两个集合都为空 → <see cref="ContentCheckStatus.UpToDate"/>，否则 <see cref="ContentCheckStatus.UpdateAvailable"/>。</item>
    /// </list>
    /// </summary>
    public async Task<ContentCheckResult> CheckAsync(string gameDirectory, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        if (!trust.IsConfigured)
        {
            return new ContentCheckResult { Status = ContentCheckStatus.TrustNotConfigured, Message = "没有配置签名信任根，不能更新。" };
        }

        var remote = await gateway.GetContentManifestJsonAsync(cancellationToken).ConfigureAwait(false);
        if (!remote.Succeeded)
        {
            return new ContentCheckResult
            {
                Status = remote.ErrorCode == ApiErrorCodes.NoVersion
                    ? ContentCheckStatus.NoRemoteVersion
                    : ContentCheckStatus.GatewayError,
                ErrorCode = remote.ErrorCode,
                Message = remote.Message,
            };
        }

        var verification = ContentManifestVerifier.Verify(remote.Value, trust, gameDirectory);
        if (!verification.Succeeded)
        {
            // 界面只显示一句短话；逐条原因（含规则说明）只放在 Errors 里，不给玩家看。
            var invalidSignature = verification.Status == ManifestVerificationStatus.InvalidSignature;
            return new ContentCheckResult
            {
                Status = ContentCheckStatus.InvalidManifest,
                ErrorCode = invalidSignature ? ContentCheckResult.InvalidSignatureCode : ContentCheckResult.InvalidManifestCode,
                Message = invalidSignature ? ContentCheckResult.InvalidSignatureMessage : ContentCheckResult.InvalidManifestMessage,
                Errors = verification.Errors,
            };
        }

        var target = verification.Manifest!;
        var targetVersion = ReleaseVersion.Parse(target.Version);
        var installed = InstallState.Read(gameDirectory);
        var pending = InstallState.ReadPending(gameDirectory, installed?.Version);
        if (installed is null || pending.Corrupt)
        {
            var reason = installed is not null
                ? RepairReason.CorruptPending
                : File.Exists(InstallState.GetPath(gameDirectory)) ? RepairReason.CorruptInstalled : RepairReason.MissingInstalled;
            if (reason == RepairReason.MissingInstalled && pending.Manifests.Count == 0 && !LooksLikeGameDirectory(gameDirectory))
            {
                return new ContentCheckResult { Status = ContentCheckStatus.NotGameDirectory, Message = NotGameDirectoryMessage };
            }

            return new ContentCheckResult
            {
                Status = ContentCheckStatus.NeedsRepair,
                RepairReason = reason,
                Message = RepairMessage(reason),
                Target = target,
                Pending = pending.Manifests,
            };
        }

        var downloads = new List<ManifestFile>();
        var deletes = new List<string>();
        var recordOnlyDeletes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var interrupted = pending.Manifests
            .Where(record => ReleaseVersion.Parse(record.Version) != targetVersion)
            .Select(record => record.Manifest)
            .ToList();
        if (ReleaseVersion.Parse(installed.Version) != targetVersion || interrupted.Count > 0)
        {
            ContentManifest[] sources = [installed.Manifest, .. interrupted];
            var changed = new HashSet<string>(
                sources.SelectMany(source => ContentDiff.ChangedFiles(source, target.Manifest)).Select(file => file.Path),
                StringComparer.OrdinalIgnoreCase);
            downloads.AddRange(target.Manifest.Files.Where(file => changed.Contains(file.Path)));
            (deletes, recordOnlyDeletes) = ContentDiff.PlanDeletes(installed.Manifest, interrupted, target.Manifest, gameDirectory);
        }

        var pvfMismatch = false;
        if (target.Manifest.FindPvf() is { } pvf
            && !await IsLocalFileCurrentAsync(gameDirectory, pvf, cancellationToken).ConfigureAwait(false))
        {
            pvfMismatch = true;
            if (!downloads.Any(file => string.Equals(file.Path, pvf.Path, StringComparison.OrdinalIgnoreCase)))
            {
                downloads.Add(pvf);
            }
        }

        if (downloads.Count == 0 && deletes.Count == 0)
        {
            return new ContentCheckResult { Status = ContentCheckStatus.UpToDate, Target = target, Installed = installed, Pending = pending.Manifests };
        }

        return new ContentCheckResult
        {
            Status = ContentCheckStatus.UpdateAvailable,
            Target = target,
            Installed = installed,
            Pending = pending.Manifests,
            Plan = new ContentUpdatePlan
            {
                InstalledVersion = installed.Version,
                TargetVersion = target.Version,
                Target = target,
                Downloads = [.. downloads.Select(file => ContentDiff.ToDownload(target.Manifest, file))],
                Deletes = deletes,
                RecordOnlyDeletes = recordOnlyDeletes,
                PvfMismatch = pvfMismatch,
            },
        };
    }

    public const string NotGameDirectoryMessage = "当前目录不是游戏客户端";

    /// <summary>界面上的简短说明，对应 <see cref="ContentCheckResult.RepairReason"/>。</summary>
    public static string RepairMessage(RepairReason reason) => reason switch
    {
        RepairReason.MissingInstalled => "没有找到版本信息",
        RepairReason.CorruptInstalled => "版本信息已损坏",
        _ => "上次更新没有完成",
    };

    /// <summary>
    /// 没有版本信息时判断目录是不是游戏客户端：有 <c>DNF.exe</c> 或 <c>Script.pvf</c> 之一即可。
    /// 只看这两个文件，不依赖版本文件内容。
    /// </summary>
    public static bool LooksLikeGameDirectory(string gameDirectory) =>
        File.Exists(Path.Combine(gameDirectory, "DNF.exe")) || File.Exists(Path.Combine(gameDirectory, ContentManifest.PvfPath));

    /// <summary>本地文件与条目的 sha256 一致。文件缺失、被独占或无权读取都算不一致：宁可多下载一次，也不放行。</summary>
    private static async Task<bool> IsLocalFileCurrentAsync(string gameDirectory, ManifestFile file, CancellationToken cancellationToken)
    {
        var path = ManifestValidator.ResolvePath(gameDirectory, file.Path);
        try
        {
            var local = await ContentDiff.HashFileAsync(path, onRead: null, cancellationToken).ConfigureAwait(false);
            return ContentDiff.HashEquals(local, file.Sha256);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
