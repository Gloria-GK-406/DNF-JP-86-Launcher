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
/// <item>根下没有 <see cref="LauncherLayout.LauncherExeName"/> 时拒绝。</item>
/// </list>
/// 任一条不满足就整体失败（<see cref="InvalidPackageException"/>），不写任何文件。每个文件写完都刷到磁盘，
/// 保证目录改名、指针切换之后断电，新版本的文件也是完整的。
/// </summary>
internal static class LauncherPackageExtractor
{
    public static async Task ExtractAsync(string zipPath, string targetDirectory, CancellationToken cancellationToken)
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
            var entries = Plan(archive, targetDirectory);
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
                            await source.CopyToAsync(output, 81920, cancellationToken).ConfigureAwait(false);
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

    private static List<(ZipArchiveEntry Entry, string FullPath, bool IsDirectory)> Plan(ZipArchive archive, string targetDirectory)
    {
        var full = Path.GetFullPath(targetDirectory);
        var root = Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
        var exePath = root + LauncherLayout.LauncherExeName;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(ZipArchiveEntry, string, bool)>();
        var hasExe = false;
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

            if (!isDirectory)
            {
                if (!seen.Add(trimmed))
                {
                    throw new InvalidPackageException($"安装包条目重复：{name}");
                }

                hasExe |= string.Equals(trimmed, exePath, StringComparison.OrdinalIgnoreCase);
            }

            entries.Add((entry, trimmed, isDirectory));
        }

        if (!hasExe)
        {
            throw new InvalidPackageException($"安装包根目录下没有 {LauncherLayout.LauncherExeName}。");
        }

        return entries;
    }
}
