using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Content;

/// <summary>
/// "检查并修复"的规划部分（RQ-037，设计稿第 6.7 节）：逐个计算目标版本列表中文件的本地 sha256，
/// 缺失或不一致的进入下载集合；有 <c>installed.json</c> 时按旧列表删除新列表中已不存在、且不命中新 <c>protect</c> 的文件。
/// 不在任何列表中的文件一律不碰。只读文件，不写任何文件。
/// </summary>
public sealed class ContentRepairPlanner
{
    /// <summary>扫描大文件时每读这么多字节汇报一次进度。</summary>
    private const long ProgressInterval = 8L << 20;

    /// <param name="target">目标版本文件；只能来自 <see cref="ContentManifestVerifier"/>，所以信任根必然已配置。</param>
    /// <param name="installed">本地 <c>installed.json</c> 的版本文件；缺失时为 null，此时不删除任何文件。</param>
    /// <exception cref="OperationCanceledException">取消时在当前读块结束后抛出。</exception>
    public Task<ContentUpdatePlan> PlanAsync(
        string gameDirectory,
        VerifiedContentManifest target,
        ContentManifest? installed,
        IProgress<RepairScanProgress>? progress,
        CancellationToken cancellationToken) =>
        this.PlanAsync(gameDirectory, target, installed, [], progress, cancellationToken);

    /// <param name="pending">
    /// 未提交的应用记录（<see cref="InstallState.ReadPending"/>）：与 <paramref name="installed"/> 一样当作旧列表，
    /// 其中有、目标版本没有的文件也进入删除集合；只来自记录的路径记入 <see cref="ContentUpdatePlan.RecordOnlyDeletes"/>，
    /// 应用时哈希相符才删除。
    /// </param>
    public async Task<ContentUpdatePlan> PlanAsync(
        string gameDirectory,
        VerifiedContentManifest target,
        ContentManifest? installed,
        IReadOnlyList<ContentManifest> pending,
        IProgress<RepairScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        ArgumentNullException.ThrowIfNull(target);
        var errors = ManifestValidator.Validate(target.Manifest, gameDirectory);
        if (errors.Count > 0)
        {
            throw new ArgumentException("目标版本文件没有通过校验：" + errors[0], nameof(target));
        }

        var files = target.Manifest.Files;
        var totalBytes = files.Sum(file => file.Size);
        var scannedFiles = 0;
        var scannedBytes = 0L;
        var downloads = new List<PlannedDownload>();
        var pvfMismatch = false;
        progress?.Report(new RepairScanProgress(0, files.Count, 0, totalBytes, null));
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = ManifestValidator.ResolvePath(gameDirectory, file.Path);
            var fileStart = scannedBytes;
            var readInFile = 0L;
            var lastReported = 0L;
            void OnRead(int read)
            {
                readInFile += read;
                if (readInFile - lastReported >= ProgressInterval)
                {
                    lastReported = readInFile;
                    progress?.Report(new RepairScanProgress(
                        scannedFiles, files.Count, fileStart + Math.Min(readInFile, file.Size), totalBytes, file.Path));
                }
            }

            if (!await ContentDiff.IsCurrentAsync(path, file, OnRead, cancellationToken).ConfigureAwait(false))
            {
                downloads.Add(ContentDiff.ToDownload(target.Manifest, file));
                pvfMismatch |= string.Equals(file.Path, ContentManifest.PvfPath, StringComparison.OrdinalIgnoreCase);
            }

            scannedFiles++;
            scannedBytes = fileStart + file.Size;
            progress?.Report(new RepairScanProgress(scannedFiles, files.Count, scannedBytes, totalBytes, file.Path));
        }

        progress?.Report(new RepairScanProgress(scannedFiles, files.Count, scannedBytes, totalBytes, null));
        var (deletes, recordOnlyDeletes) = ContentDiff.PlanDeletes(installed, pending, target.Manifest, gameDirectory);
        return new ContentUpdatePlan
        {
            InstalledVersion = installed?.Version,
            TargetVersion = target.Version,
            Target = target,
            Downloads = downloads,
            Deletes = deletes,
            RecordOnlyDeletes = recordOnlyDeletes,
            PvfMismatch = pvfMismatch,
            IsRepair = true,
        };
    }
}
