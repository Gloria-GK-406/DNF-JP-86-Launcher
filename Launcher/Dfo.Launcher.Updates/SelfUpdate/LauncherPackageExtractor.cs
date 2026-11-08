using System.IO.Compression;

namespace Dfo.Launcher.Updates.SelfUpdate;

/// <summary>安装包内容不合法：越界条目、重复条目、缺少启动器程序或不是合法 zip。</summary>
internal sealed class InvalidPackageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 把安装包解压到一个新目录（RQ-038）。先检查全部条目再写任何文件：
/// <list type="bullet">
/// <item>条目名含 <c>:</c>、NUL，或以 <c>/</c>、<c>\</c> 开头时拒绝；</item>
/// <item>条目与目标目录组合、<see cref="Path.GetFullPath(string)"/> 规范化后不在目标目录之下（zip-slip）时拒绝；</item>
/// <item>两个条目落到同一路径（忽略大小写）时拒绝；</item>
/// <item>同一路径既是文件又是目录（例如同时有文件 <c>a</c> 与 <c>a/b</c>，忽略大小写）时拒绝；</item>
/// <item>文件条目声明的解压后大小合计超过上限（安装包大小的 <see cref="MaxExpansionRatio"/> 倍与
/// <see cref="MaxTotalBytes"/> 中较小的那个）时拒绝（防解压炸弹）；</item>
/// <item>根下没有 <see cref="LauncherLayout.LauncherExeName"/> 时拒绝。</item>
/// </list>
/// 任一条不满足就整体失败（<see cref="InvalidPackageException"/>），不写任何文件。解压时实际写出的字节数超过条目声明的大小
/// 同样整体失败。每个文件写完都刷到磁盘，保证目录改名、指针切换之后断电，新版本的文件也是完整的。
/// </summary>
internal static class LauncherPackageExtractor
{
    /// <summary>解压后总大小最多是安装包大小的这么多倍。</summary>
    public const long MaxExpansionRatio = 20;

    /// <summary>解压后总大小的绝对上限：2 GiB。</summary>
    public const long MaxTotalBytes = 2L << 30;

    private const int BufferSize = 81920;

    /// <summary>解压后总大小上限：安装包大小的 <see cref="MaxExpansionRatio"/> 倍与 <see cref="MaxTotalBytes"/> 中较小的那个。</summary>
    public static long GetTotalLimit(long packageSize) =>
        packageSize <= 0 ? 0 : packageSize > MaxTotalBytes / MaxExpansionRatio ? MaxTotalBytes : packageSize * MaxExpansionRatio;

    /// <param name="packageSize">安装包大小（启动器配置里的 <c>size</c>，已与下载的文件核对过）。</param>
    public static async Task ExtractAsync(string zipPath, long packageSize, string targetDirectory, CancellationToken cancellationToken)
    {
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidPackageException("安装包不是合法的 zip。", exception);
        }

        using (archive)
        {
            var entries = Plan(archive, targetDirectory, GetTotalLimit(packageSize));
            Directory.CreateDirectory(targetDirectory);
            foreach (var (entry, fullPath, isDirectory) in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (isDirectory)
                {
                    Directory.CreateDirectory(fullPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                try
                {
                    var source = entry.Open();
                    await using (source.ConfigureAwait(false))
                    {
                        var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous);
                        await using (output.ConfigureAwait(false))
                        {
                            await CopyBoundedAsync(source, output, entry, cancellationToken).ConfigureAwait(false);
                            output.Flush(flushToDisk: true);
                        }
                    }
                }
                catch (InvalidDataException exception)
                {
                    // 压缩数据损坏或 CRC 不符。
                    throw new InvalidPackageException($"安装包条目损坏：{entry.FullName}", exception);
                }
            }
        }
    }

    /// <summary>写出的字节数超过条目声明的解压后大小时立即失败：声明的大小已计入总量上限，不能被实际数据绕过。</summary>
    private static async Task CopyBoundedAsync(Stream source, Stream output, ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var written = 0L;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            written += read;
            if (written > entry.Length)
            {
                throw new InvalidPackageException($"安装包条目的实际大小超过声明的大小：{entry.FullName}");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static List<(ZipArchiveEntry Entry, string FullPath, bool IsDirectory)> Plan(ZipArchive archive, string targetDirectory, long totalLimit)
    {
        var full = Path.GetFullPath(targetDirectory);
        var root = Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
        var exePath = root + LauncherLayout.LauncherExeName;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(ZipArchiveEntry, string, bool)>();
        var hasExe = false;
        var total = 0L;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (name.Length == 0
                || name.Contains(':', StringComparison.Ordinal)
                || name.Contains('\0', StringComparison.Ordinal)
                || name[0] is '/' or '\\')
            {
                throw new InvalidPackageException($"安装包条目名不合法：{name}");
            }

            var isDirectory = name[^1] is '/' or '\\';
            var candidate = Path.GetFullPath(Path.Join(root, name));
            var trimmed = Path.TrimEndingDirectorySeparator(candidate);
            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidPackageException($"安装包条目落在目标目录之外：{name}");
            }

            if (trimmed.Length < root.Length)
            {
                // 条目规范化后就是目标目录本身：目录条目（如 "./"）没有内容可写，文件条目不合法。
                if (isDirectory)
                {
                    continue;
                }

                throw new InvalidPackageException($"安装包条目不合法：{name}");
            }

            if (isDirectory)
            {
                directories.Add(trimmed);
            }
            else
            {
                if (!seen.Add(trimmed))
                {
                    throw new InvalidPackageException($"安装包条目重复：{name}");
                }

                if (entry.Length > totalLimit - total)
                {
                    throw new InvalidPackageException("安装包解压后的总大小超过上限。");
                }

                total += entry.Length;

                hasExe |= string.Equals(trimmed, exePath, StringComparison.OrdinalIgnoreCase);
            }

            // 条目所在的各级目录（不含根）：同名的文件条目与它们冲突。
            for (var parent = Path.GetDirectoryName(trimmed); parent is not null && parent.Length >= root.Length; parent = Path.GetDirectoryName(parent))
            {
                directories.Add(parent);
            }

            entries.Add((entry, trimmed, isDirectory));
        }

        if (seen.FirstOrDefault(directories.Contains) is { } conflict)
        {
            throw new InvalidPackageException($"安装包中同一路径既是文件又是目录：{Path.GetRelativePath(root, conflict)}");
        }

        if (!hasExe)
        {
            throw new InvalidPackageException($"安装包根目录下没有 {LauncherLayout.LauncherExeName}。");
        }

        return entries;
    }
}
