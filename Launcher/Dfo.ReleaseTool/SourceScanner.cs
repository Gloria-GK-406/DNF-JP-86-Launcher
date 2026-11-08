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
    public static IReadOnlyList<SourceFile> Scan(string root, ProtectMatcher? protect = null)
    {
        var rootInfo = new DirectoryInfo(root);
        if (!rootInfo.Exists)
        {
            throw new ReleaseToolException($"源目录不存在：{root}");
        }

        var files = new List<SourceFile>();
        Walk(rootInfo, string.Empty, protect, files);
        files.Sort((left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
        return files;
    }

    private static void Walk(DirectoryInfo directory, string prefix, ProtectMatcher? protect, List<SourceFile> files)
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
                if (protect is not null && protect.IsProtectedDirectory(relativePath))
                {
                    continue;
                }

                RejectReparsePoint(entry);
                Walk(child, relativePath + "/", protect, files);
            }
            else
            {
                if (protect is not null && protect.IsProtected(relativePath))
                {
                    continue;
                }

                RejectReparsePoint(entry);
                files.Add(new SourceFile(relativePath, entry.FullName));
            }
        }
    }

    private static void RejectReparsePoint(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new ReleaseToolException($"源目录中有符号链接或联接点，拒绝发布：{entry.FullName}");
        }
    }
}
