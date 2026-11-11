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

    /// <summary>使用哈希缓存时，每校验这么多字节保存一次，崩溃时最多重算这么多。</summary>
    public const long CacheSaveInterval = 512L << 20;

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
    public Task<ContentUpdatePlan> PlanAsync(
        string gameDirectory,
        VerifiedContentManifest target,
        ContentManifest? installed,
        IReadOnlyList<ContentManifest> pending,
        IProgress<RepairScanProgress>? progress,
        CancellationToken cancellationToken) =>
        this.PlanAsync(gameDirectory, target, installed, pending, cache: null, progress, cancellationToken);

    /// <param name="cache">
    /// 重建版本信息时的哈希缓存（<see cref="RepairHashCache"/>）：大小与最后写入时间都没变的文件直接用缓存的 sha256，
    /// 新算出的写回缓存，每校验 <see cref="CacheSaveInterval"/> 字节和结束（含取消）时保存。为 null 时全部重新计算。
    /// </param>
    public async Task<ContentUpdatePlan> PlanAsync(
        string gameDirectory,
        VerifiedContentManifest target,
        ContentManifest? installed,
        IReadOnlyList<ContentManifest> pending,
        RepairHashCache? cache,
        IProgress<RepairScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            return await this.PlanCoreAsync(gameDirectory, target, installed, pending, cache, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            cache?.Save();
        }
    }

    private async Task<ContentUpdatePlan> PlanCoreAsync(
        string gameDirectory,
        VerifiedContentManifest target,
        ContentManifest? installed,
        IReadOnlyList<ContentManifest> pending,
        RepairHashCache? cache,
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
        var lastCacheSave = 0L;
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

            if (!await IsCurrentAsync(path, file, cache, OnRead, cancellationToken).ConfigureAwait(false))
            {
                downloads.Add(ContentDiff.ToDownload(target.Manifest, file));
                pvfMismatch |= string.Equals(file.Path, ContentManifest.PvfPath, StringComparison.OrdinalIgnoreCase);
            }

            scannedFiles++;
            scannedBytes = fileStart + file.Size;
            if (cache is not null && scannedBytes - lastCacheSave >= CacheSaveInterval)
            {
                lastCacheSave = scannedBytes;
                cache.Save();
            }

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

    /// <summary>
    /// 与 <see cref="ContentDiff.IsCurrentAsync"/> 相同的判定，另外查、写哈希缓存：大小不同时不读内容；
    /// 大小与写入时间都与缓存相同时用缓存的 sha256；文件被独占或无权读取时算不一致。
    /// </summary>
    private static async Task<bool> IsCurrentAsync(
        string path,
        ManifestFile file,
        RepairHashCache? cache,
        Action<int> onRead,
        CancellationToken cancellationToken)
    {
        if (cache is null)
        {
            return await ContentDiff.IsCurrentAsync(path, file, onRead, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != file.Size)
            {
                return false;
            }

            var lastWrite = info.LastWriteTimeUtc;
            if (cache.TryGet(file.Path, info.Length, lastWrite) is { } cached)
            {
                return ContentDiff.HashEquals(cached, file.Sha256);
            }

            var local = await ContentDiff.HashFileAsync(path, onRead, cancellationToken).ConfigureAwait(false);
            if (local is null)
            {
                return false;
            }

            // 读的过程中文件被改过就不缓存，下次重新算。
            info.Refresh();
            if (info.Exists && info.Length == file.Size && info.LastWriteTimeUtc == lastWrite)
            {
                cache.Set(file.Path, info.Length, lastWrite, local);
            }

            return ContentDiff.HashEquals(local, file.Sha256);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
