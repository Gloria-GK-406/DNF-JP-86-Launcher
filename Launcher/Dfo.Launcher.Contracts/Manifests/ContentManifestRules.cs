using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

namespace Dfo.Launcher.Contracts.Manifests;

/// <summary>
/// 游戏版本文件与游戏目录无关的结构规则（RQ-036）。网关添加版本时与启动器使用版本文件前都调用这一份，
/// 两边的规则因此一致：网关接受的版本，启动器不会因结构问题拒绝。
/// 与游戏目录组合后的 <c>Path.GetFullPath</c> 防护只在启动器侧做。
/// </summary>
public static class ContentManifestRules
{
    /// <summary>Windows 文件名中不允许的可见字符；控制字符另行排除。</summary>
    private static readonly char[] InvalidPathChars = ['\\', ':', '*', '?', '"', '<', '>', '|'];

    /// <summary>Windows 保留的设备名，不论有无扩展名都会被打开成设备而不是文件。</summary>
    private static readonly HashSet<string> ReservedNames = new(
        ["CON", "PRN", "AUX", "NUL",
         "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
         "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
         "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³", "CONIN$", "CONOUT$"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>游戏目录根下属于启动器的单个文件（忽略大小写）：引导器，以及启动器的本地配置、设置与偏好（可能保存了记住的密码）。</summary>
    private static readonly HashSet<string> LauncherRootFiles = new(
        ["DfoLauncher.exe", "Launcher.ini", "Launcher.settings.json", "Launcher.preferences.json"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 校验结构，返回全部不满足的规则（中文说明）；全部满足时为空列表。规则：
    /// <list type="bullet">
    /// <item><c>schema</c> 为 <see cref="ContentManifest.CurrentSchema"/>，版本号合法；</item>
    /// <item><c>objectBase</c> 合法（<see cref="IsAllowedObjectBase"/>）；</item>
    /// <item><c>protect</c> 模式合法；</item>
    /// <item><c>files</c> 非空、没有空元素；</item>
    /// <item>每个条目：路径不属于启动器区域（<see cref="IsLauncherReserved"/>）且合法（<see cref="IsSafeRelativePath"/>）、
    /// 不命中 <c>protect</c>、与前面的条目不重复（忽略大小写），
    /// sha256 为 64 位十六进制，<c>size ≥ 0</c>，<c>zsize</c> 为空或大于 0。</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<string> Validate(ContentManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var messages = new List<string>();
        if (manifest.Schema != ContentManifest.CurrentSchema)
        {
            messages.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"schema 必须为 {ContentManifest.CurrentSchema}，实际为 {manifest.Schema}。"));
        }

        if (!ReleaseVersion.TryParse(manifest.Version, out _))
        {
            messages.Add($"版本号“{manifest.Version}”不合法。");
        }

        if (!IsAllowedObjectBase(manifest.ObjectBase))
        {
            messages.Add($"objectBase“{manifest.ObjectBase}”不合法：必须是不带查询串与用户信息的 https 绝对地址，http 只允许本机地址。");
        }

        ProtectMatcher? protect = null;
        try
        {
            protect = new ProtectMatcher(manifest.Protect ?? []);
        }
        catch (ArgumentException exception)
        {
            messages.Add("protect 模式不合法：" + exception.Message);
        }

        if (manifest.Files is null || manifest.Files.Count == 0)
        {
            messages.Add("files 不能为空。");
            return messages;
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < manifest.Files.Count; i++)
        {
            var file = manifest.Files[i];
            var at = string.Create(CultureInfo.InvariantCulture, $"files[{i}]");
            if (file is null)
            {
                messages.Add($"{at} 是空元素。");
                continue;
            }

            if (file.Path is not null && IsLauncherReserved(file.Path))
            {
                messages.Add($"{at} 的路径“{file.Path}”属于启动器自己的区域（.dnfupdate/、launcher/、DfoLauncher.exe、Launcher.ini、Launcher.settings.json、Launcher.preferences.json），版本文件不能列出。");
            }
            else if (!IsSafeRelativePath(file.Path))
            {
                messages.Add($"{at} 的路径“{file.Path}”越界或不合法（必须是以 / 分隔的相对路径，不能含 \\、:、非法文件名字符、空段、. 或 ..）。");
            }
            else if (protect is not null && protect.IsProtected(file.Path))
            {
                messages.Add($"{at} 的路径“{file.Path}”命中 protect，内容更新不能覆盖它。");
            }
            else if (!paths.Add(file.Path))
            {
                messages.Add($"{at} 的路径“{file.Path}”与前面的条目重复（忽略大小写）。");
            }

            if (!IsSha256(file.Sha256))
            {
                messages.Add($"{at} 的 sha256 不是 64 位十六进制。");
            }

            if (file.Size < 0)
            {
                messages.Add($"{at} 的 size 为负数。");
            }

            if (file.Zsize is <= 0)
            {
                messages.Add($"{at} 的 zsize 必须为空或大于 0。");
            }
        }

        return messages;
    }

    /// <summary>
    /// 以 <c>/</c> 分隔、写不出游戏目录、在 Windows 上没有别名的相对路径：
    /// <list type="bullet">
    /// <item>非空，不以 <c>/</c> 开头，没有空段、<c>.</c> 段或 <c>..</c> 段；</item>
    /// <item>不含 <c>\</c>、<c>:</c>（盘符、备用数据流）、<c>* ? " &lt; &gt; |</c> 与控制字符；</item>
    /// <item>每段不以 <c>.</c> 或空格结尾（Windows 会去掉它们，<c>Launcher.ini.</c> 就成了 <c>Launcher.ini</c>）；</item>
    /// <item>每段不是保留设备名（<c>CON</c>、<c>NUL</c>、<c>COM1</c> 等，含带扩展名的形式）；</item>
    /// <item>每段不含 <c>~</c> 后接数字（8.3 短文件名形式，如 <c>LAUNCH~1.INI</c> 可能指向 <c>Launcher.ini</c>）。</item>
    /// </list>
    /// 后三条防的是绕过 <c>protect</c> 与重复检查：同一个文件换一种写法就不再命中模式。
    /// </summary>
    public static bool IsSafeRelativePath([NotNullWhen(true)] string? path)
    {
        if (string.IsNullOrEmpty(path)
            || path.IndexOfAny(InvalidPathChars) >= 0
            || path.Any(char.IsControl))
        {
            return false;
        }

        if (IsLauncherReserved(path))
        {
            return false;
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0
                || segment.EndsWith('.')
                || segment.EndsWith(' ')
                || ReservedNames.Contains(StemOf(segment))
                || HasShortNameMarker(segment))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 启动器自己的区域永远不属于游戏内容：<c>.dnfupdate/</c>、<c>launcher/</c>，以及游戏目录根下的引导器 <c>DfoLauncher.exe</c>、
    /// <c>Launcher.ini</c>、<c>Launcher.settings.json</c>、<c>Launcher.preferences.json</c>（都忽略大小写）。
    /// 版本文件不能列出它们，按旧列表删除时也不会碰到它们，不依赖签名版本文件里的 <c>protect</c>。
    /// </summary>
    public static bool IsLauncherReserved(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var first = path.Split('/')[0];
        return string.Equals(first, ".dnfupdate", StringComparison.OrdinalIgnoreCase)
            || string.Equals(first, "launcher", StringComparison.OrdinalIgnoreCase)
            || LauncherRootFiles.Contains(path);
    }

    /// <summary>64 位十六进制（大小写均可；比较时忽略大小写）。</summary>
    public static bool IsSha256([NotNullWhen(true)] string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    /// <summary>
    /// <c>objectBase</c>：绝对地址；https，或者主机是本机地址的 http（与 <c>Launcher.ini</c> 的规则一致，本地环境用）；
    /// 有主机名，不带用户信息、查询串与片段。
    /// </summary>
    public static bool IsAllowedObjectBase(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IsLoopback(uri)))
        && !string.IsNullOrEmpty(uri.Host)
        && uri.UserInfo.Length == 0
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0;

    /// <summary>
    /// 启动器配置（<see cref="LauncherManifest"/>）的安装包地址 <c>url</c>：规则与 <see cref="IsAllowedObjectBase"/> 相同。
    /// 网关添加启动器版本、发布工具的 <c>--url-base</c>、启动器自更新都调用这一份，
    /// 网关接受的启动器版本，启动器不会因地址不合规则而拒绝。
    /// </summary>
    public static bool IsAllowedPackageUrl(string? text) => IsAllowedObjectBase(text);

    /// <summary>主机是 <c>localhost</c> 或回环 IP。</summary>
    public static bool IsLoopback(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(uri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address));
    }

    private static string StemOf(string segment)
    {
        var dot = segment.IndexOf('.', StringComparison.Ordinal);
        return (dot < 0 ? segment : segment[..dot]).TrimEnd(' ');
    }

    private static bool HasShortNameMarker(string segment)
    {
        for (var i = 0; i + 1 < segment.Length; i++)
        {
            if (segment[i] == '~' && char.IsAsciiDigit(segment[i + 1]))
            {
                return true;
            }
        }

        return false;
    }
}
