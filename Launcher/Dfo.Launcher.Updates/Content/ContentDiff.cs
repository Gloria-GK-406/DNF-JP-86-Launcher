using System.Security.Cryptography;
using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Content;

/// <summary>检查更新与修复规划共用的差异计算与本地哈希。</summary>
internal static class ContentDiff
{
    private const int BufferSize = 1 << 20;

    public static PlannedDownload ToDownload(ContentManifest target, ManifestFile file) =>
        new(file, target.GetObjectUri(file), file.Zsize ?? file.Size);

    /// <summary>新列表中路径在旧列表里不存在、或 sha256 不同的文件（路径与哈希都忽略大小写）。</summary>
    public static List<ManifestFile> ChangedFiles(ContentManifest installed, ContentManifest target)
    {
        var old = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in installed.Files)
        {
            if (file is not null && file.Path is not null)
            {
                old.TryAdd(file.Path, file.Sha256 ?? string.Empty);
            }
        }

        return [.. target.Files.Where(file =>
            !old.TryGetValue(file.Path, out var sha) || !string.Equals(sha, file.Sha256, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// 旧列表中有、新列表中没有、且不命中新 <c>protect</c> 的路径。旧列表来自本地 <c>installed.json</c>（不验签），
    /// 其中不合法或解析到游戏目录之外的路径一律不进删除集合，同一路径只出现一次。
    /// </summary>
    public static List<string> RemovedPaths(ContentManifest installed, ContentManifest target, string gameDirectory)
    {
        var current = new HashSet<string>(target.Files.Select(file => file.Path), StringComparer.OrdinalIgnoreCase);
        var protect = new ProtectMatcher(target.Protect);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deletes = new List<string>();
        foreach (var file in installed.Files)
        {
            if (file?.Path is { } path
                && !current.Contains(path)
                && ManifestValidator.TryResolvePath(gameDirectory, path, out _)
                && !protect.IsProtected(path)
                && seen.Add(path))
            {
                deletes.Add(path);
            }
        }

        return deletes;
    }

    /// <summary>
    /// 删除集合：<paramref name="installed"/> 与每份未提交记录各自相对目标的 <see cref="RemovedPaths"/> 的并集（同一路径只出现一次）。
    /// 只来自记录、不来自 <paramref name="installed"/> 的路径另记入 <c>RecordOnly</c>，附这些记录里该路径的 sha256：
    /// 中断前未必写到了这些文件，同名的也可能是用户自己的文件，应用时哈希相符才删除。
    /// </summary>
    public static (List<string> Deletes, Dictionary<string, IReadOnlyList<string>> RecordOnly) PlanDeletes(
        ContentManifest? installed,
        IEnumerable<ContentManifest> records,
        ContentManifest target,
        string gameDirectory)
    {
        var deletes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (installed is not null)
        {
            foreach (var path in RemovedPaths(installed, target, gameDirectory))
            {
                seen.Add(path);
                deletes.Add(path);
            }
        }

        var fromInstalled = new HashSet<string>(seen, StringComparer.OrdinalIgnoreCase);
        var recordOnly = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            foreach (var path in RemovedPaths(record, target, gameDirectory))
            {
                if (fromInstalled.Contains(path))
                {
                    continue;
                }

                if (seen.Add(path))
                {
                    deletes.Add(path);
                }

                if (!recordOnly.TryGetValue(path, out var hashes))
                {
                    hashes = [];
                    recordOnly.Add(path, hashes);
                }

                var sha = record.FindFile(path)?.Sha256;
                if (sha is not null && !hashes.Contains(sha, StringComparer.OrdinalIgnoreCase))
                {
                    hashes.Add(sha);
                }
            }
        }

        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, hashes) in recordOnly)
        {
            result.Add(path, hashes);
        }

        return (deletes, result);
    }

    /// <summary>
    /// 本地文件的 sha256（小写十六进制）；文件或目录不存在时为 null。允许其他进程同时读写，不锁文件。
    /// <paramref name="onRead"/> 在每读一块后收到本块字节数。
    /// </summary>
    public static async Task<string?> HashFileAsync(string path, Action<int>? onRead, CancellationToken cancellationToken)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(
                path,
                new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.ReadWrite | FileShare.Delete,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                    BufferSize = 0,
                });
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        await using (stream.ConfigureAwait(false))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                onRead?.Invoke(read);
            }

            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
    }

    /// <summary>
    /// 本地文件存在、大小与条目一致且 sha256 相符。大小不同时不读内容；文件被独占或无权读取时算不一致。
    /// </summary>
    public static async Task<bool> IsCurrentAsync(
        string path,
        ManifestFile file,
        Action<int>? onRead,
        CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != file.Size)
            {
                return false;
            }

            var local = await HashFileAsync(path, onRead, cancellationToken).ConfigureAwait(false);
            return HashEquals(local, file.Sha256);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool HashEquals(string? left, string? right) =>
        left is not null && right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
