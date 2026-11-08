using System.Text;
using System.Text.RegularExpressions;

namespace Dfo.Launcher.Contracts.Manifests;

/// <summary>
/// <c>protect</c> 路径模式的匹配，对以 <c>/</c> 分隔的相对路径做忽略大小写的匹配：
/// <list type="bullet">
/// <item><c>**</c> 匹配任意字符（含 <c>/</c>），<c>**/</c> 匹配零或多级目录；</item>
/// <item><c>*</c> 匹配不含 <c>/</c> 的任意字符，<c>?</c> 匹配一个非 <c>/</c> 字符；</item>
/// <item>含 <c>/</c> 的模式从根开始匹配整条路径；不含 <c>/</c> 的模式匹配任意层级的文件名
/// （所以 <c>*.ini.user</c> 也排除子目录里的同类文件）。</item>
/// </list>
/// 不含 <c>/</c> 的模式按任意层级匹配是有意取宽：发布侧排除得多，启动器侧按同一份 protect
/// 校验版本文件时就不会因为匹配更宽而拒绝整份版本文件。
/// 发布工具、网关与启动器共用这一份实现；模式非法时构造函数抛 <see cref="ArgumentException"/>。
/// </summary>
public sealed class ProtectMatcher
{
    /// <summary>设计稿第 6.3 节示例中的默认 protect。</summary>
    public static readonly IReadOnlyList<string> DefaultPatterns =
        ["Launcher.ini", "launcher/**", ".dnfupdate/**", "screenshot/**", "*.ini.user"];

    private readonly Regex[] fileRegexes;
    private readonly Regex[] directoryRegexes;

    public ProtectMatcher(IReadOnlyList<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        var files = new List<Regex>();
        var directories = new List<Regex>();
        foreach (var pattern in patterns)
        {
            Validate(pattern);
            var anchored = pattern.Contains('/', StringComparison.Ordinal);
            files.Add(ToRegex(pattern, anchored));
            if (pattern.EndsWith("/**", StringComparison.Ordinal))
            {
                directories.Add(ToRegex(pattern[..^3], anchored));
            }
        }

        this.Patterns = patterns;
        this.fileRegexes = [.. files];
        this.directoryRegexes = [.. directories];
    }

    public IReadOnlyList<string> Patterns { get; }

    /// <summary>文件是否受保护。</summary>
    public bool IsProtected(string relativePath) =>
        this.fileRegexes.Any(regex => regex.IsMatch(relativePath));

    /// <summary>目录下的所有内容是否都受保护（由 <c>xxx/**</c> 形式的模式判定），受保护的目录整体跳过。</summary>
    public bool IsProtectedDirectory(string relativePath) =>
        this.directoryRegexes.Any(regex => regex.IsMatch(relativePath));

    private static void Validate(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)
            || pattern.Contains('\\', StringComparison.Ordinal)
            || pattern.StartsWith('/')
            || pattern.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw new ArgumentException(
                $"protect 模式“{pattern}”非法：必须是以 / 分隔的相对路径，不能含 \\、空段、. 或 ..。");
        }
    }

    private static Regex ToRegex(string pattern, bool anchored)
    {
        var builder = new StringBuilder();
        builder.Append(anchored ? "^" : "^(?:.*/)?");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                i++;
                if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                {
                    i++;
                    builder.Append("(?:.*/)?");
                }
                else
                {
                    builder.Append(".*");
                }
            }
            else if (c == '*')
            {
                builder.Append("[^/]*");
            }
            else if (c == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(c.ToString()));
            }
        }

        builder.Append('$');
        return new Regex(
            builder.ToString(),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }
}
