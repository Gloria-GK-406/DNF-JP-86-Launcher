using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.ReleaseTool;

/// <summary>源目录中的一个文件。</summary>
/// <param name="RelativePath">以 <c>/</c> 分隔的相对路径。</param>
/// <param name="FullPath">本地完整路径。</param>
public sealed record SourceFile(string RelativePath, string FullPath);

/// <summary>
/// 递归列出源目录下的文件：相对路径用 <c>/</c> 分隔并按序数排序；
/// 遇到符号链接、目录联接等 reparse point，或出现 <c>.</c>、<c>..</c> 路径段时报错，不跟随。
/// </summary>
public static class SourceScanner
{
    /// <param name="root">源目录。</param>
    /// <param name="protect">命中的文件不列出，命中的整个目录（以 <c>/**</c> 结尾的模式）不遍历。</param>
    /// <param name="skipLauncherReserved">
    /// 为 true 时，<see cref="ContentManifestRules.IsLauncherReserved"/> 命中的路径（<c>.dnfupdate/</c>、<c>launcher/</c>、
    /// 根目录的 <c>DfoLauncher.exe</c> 与 <c>Launcher.*</c> 本地文件）与 protect 一样跳过；目录整体不遍历。
    /// 发布游戏内容时用；打包启动器目录时不用。
    /// </param>
    public static IReadOnlyList<SourceFile> Scan(string root, ProtectMatcher? protect = null, bool skipLauncherReserved = false)
    {
        var rootInfo = new DirectoryInfo(root);
        if (!rootInfo.Exists)
        {
            throw new ReleaseToolException($"源目录不存在：{root}");
        }

        var files = new List<SourceFile>();
        Walk(rootInfo, string.Empty, new ScanFilter(protect, skipLauncherReserved), files);
        files.Sort((left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
        return files;
    }

    private static void Walk(DirectoryInfo directory, string prefix, ScanFilter filter, List<SourceFile> files)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry.Name is "." or ".." || entry.Name.Contains('/', StringComparison.Ordinal))
            {
                throw new ReleaseToolException($"源目录中有非法路径：{entry.FullName}");
            }

            var relativePath = prefix + entry.Name;
            if (entry is DirectoryInfo child)
            {
                if (filter.SkipsDirectory(relativePath))
                {
                    continue;
                }

                RejectReparsePoint(entry);
                Walk(child, relativePath + "/", filter, files);
            }
            else
            {
                if (filter.SkipsFile(relativePath))
                {
                    continue;
                }

                RejectReparsePoint(entry);
                files.Add(new SourceFile(relativePath, entry.FullName));
            }
        }
    }

    private sealed record ScanFilter(ProtectMatcher? Protect, bool SkipLauncherReserved)
    {
        // 保留区的两个目录只在根下：IsLauncherReserved 看的是路径的第一段，目录路径本身就是那一段。
        public bool SkipsDirectory(string relativePath) =>
            (this.Protect is not null && this.Protect.IsProtectedDirectory(relativePath))
            || (this.SkipLauncherReserved && ContentManifestRules.IsLauncherReserved(relativePath));

        public bool SkipsFile(string relativePath) =>
            (this.Protect is not null && this.Protect.IsProtected(relativePath))
            || (this.SkipLauncherReserved && ContentManifestRules.IsLauncherReserved(relativePath));
    }

    private static void RejectReparsePoint(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new ReleaseToolException($"源目录中有符号链接或联接点，拒绝发布：{entry.FullName}");
        }
    }
}
