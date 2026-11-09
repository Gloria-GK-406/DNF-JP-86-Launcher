// 本文件同时编译进 Dfo.Launcher.Updates 与引导器 Dfo.Launcher.Bootstrapper（NativeAOT）：
// 只能用 BCL，不能引用 Contracts，不能用反射。
namespace Dfo.Launcher.Updates.SelfUpdate;

/// <summary>
/// 游戏目录中启动器的文件布局（BD-007，设计稿第 5 节）：
/// <list type="bullet">
/// <item><c>&lt;游戏目录&gt;/DfoLauncher.exe</c>：引导器，固定入口；</item>
/// <item><c>&lt;游戏目录&gt;/launcher/app-&lt;版本&gt;/Dfo.Launcher.exe</c>：各版本的启动器；</item>
/// <item><c>&lt;游戏目录&gt;/launcher/current.json</c>：版本指针（<see cref="CurrentPointer"/>）；</item>
/// <item><c>&lt;游戏目录&gt;/launcher/staging/</c>：自更新下载暂存；</item>
/// <item><c>&lt;游戏目录&gt;/launcher/app-&lt;版本&gt;.tmp/</c>：解压中的新版本，完成后改名。</item>
/// </list>
/// 版本号一律先经 <see cref="LauncherVersion.IsValid"/> 校验再拼路径，<c>current.json</c> 里的值拼不出其他目录。
/// </summary>
public static class LauncherLayout
{
    public const string LauncherDirectoryName = "launcher";
    public const string CurrentFileName = "current.json";
    public const string StagingDirectoryName = "staging";
    public const string AppDirectoryPrefix = "app-";
    public const string TempSuffix = ".tmp";
    public const string LauncherExeName = "Dfo.Launcher.exe";
    public const string BootstrapperExeName = "DfoLauncher.exe";

    public static string GetLauncherDirectory(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        return Path.Combine(gameDirectory, LauncherDirectoryName);
    }

    public static string GetCurrentPath(string gameDirectory) =>
        Path.Combine(GetLauncherDirectory(gameDirectory), CurrentFileName);

    public static string GetStagingDirectory(string gameDirectory) =>
        Path.Combine(GetLauncherDirectory(gameDirectory), StagingDirectoryName);

    public static string GetBootstrapperPath(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        return Path.Combine(gameDirectory, BootstrapperExeName);
    }

    /// <summary><c>app-&lt;版本&gt;</c>；版本号不合法时抛 <see cref="ArgumentException"/>。</summary>
    public static string GetAppDirectoryName(string version)
    {
        if (!LauncherVersion.IsValid(version))
        {
            throw new ArgumentException($"版本号不合法：{version}", nameof(version));
        }

        return AppDirectoryPrefix + version;
    }

    public static string GetAppDirectory(string gameDirectory, string version) =>
        Path.Combine(GetLauncherDirectory(gameDirectory), GetAppDirectoryName(version));

    /// <summary>解压中的临时目录 <c>app-&lt;版本&gt;.tmp</c>。</summary>
    public static string GetAppTempDirectory(string gameDirectory, string version) =>
        GetAppDirectory(gameDirectory, version) + TempSuffix;

    public static string GetLauncherExePath(string gameDirectory, string version) =>
        Path.Combine(GetAppDirectory(gameDirectory, version), LauncherExeName);

    /// <summary>目录名是 <c>app-&lt;合法版本&gt;</c>（前缀不区分大小写）时取出版本号。<c>app-1.0.0.tmp</c> 不算。</summary>
    public static bool TryGetVersionFromAppDirectoryName(string? name, out string version)
    {
        version = string.Empty;
        if (name is null
            || name.Length <= AppDirectoryPrefix.Length
            || !name.StartsWith(AppDirectoryPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = name[AppDirectoryPrefix.Length..];
        if (!LauncherVersion.IsValid(candidate))
        {
            return false;
        }

        version = candidate;
        return true;
    }

    /// <summary>
    /// <c>launcher/</c> 下全部 <c>app-&lt;版本&gt;</c> 目录且其中有 <see cref="LauncherExeName"/> 的版本，按版本从高到低排列。
    /// 目录不存在或读不了时返回空列表。
    /// </summary>
    public static IReadOnlyList<string> GetInstalledVersions(string gameDirectory)
    {
        var launcherDirectory = GetLauncherDirectory(gameDirectory);
        var versions = new List<string>();
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(launcherDirectory))
            {
                if (TryGetVersionFromAppDirectoryName(Path.GetFileName(directory), out var version)
                    && File.Exists(Path.Combine(directory, LauncherExeName)))
                {
                    versions.Add(version);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        versions.Sort((left, right) =>
        {
            var result = LauncherVersion.Compare(right, left);
            return result != 0 ? result : string.CompareOrdinal(left, right);
        });
        return versions;
    }

    /// <summary>该版本的目录里有 <see cref="LauncherExeName"/>。版本号不合法时为 false。</summary>
    public static bool HasLauncherExe(string gameDirectory, string? version) =>
        LauncherVersion.IsValid(version) && File.Exists(GetLauncherExePath(gameDirectory, version!));
}

/// <summary>
/// 启动器版本号：点分 1–4 段非负整数，除 <c>0</c> 外不允许前导零，每段不超过 <see cref="int.MaxValue"/>。
/// 规则与 Contracts 的 <c>ReleaseVersion</c> 一致（引导器不能引用 Contracts，所以单独实现），按段比较，缺失的段视为 0。
/// </summary>
public static class LauncherVersion
{
    public const int MaxSegments = 4;

    public static bool IsValid(string? text) => TryParse(text, out _);

    /// <summary>比较两个合法版本号；任一不合法时抛 <see cref="ArgumentException"/>。</summary>
    public static int Compare(string left, string right)
    {
        if (!TryParse(left, out var a))
        {
            throw new ArgumentException($"版本号不合法：{left}", nameof(left));
        }

        if (!TryParse(right, out var b))
        {
            throw new ArgumentException($"版本号不合法：{right}", nameof(right));
        }

        for (var i = 0; i < MaxSegments; i++)
        {
            var result = a[i].CompareTo(b[i]);
            if (result != 0)
            {
                return result;
            }
        }

        return 0;
    }

    /// <summary>两个合法版本号相等（<c>1.4</c> 等于 <c>1.4.0</c>）；任一不合法时为 false。</summary>
    public static bool AreEqual(string? left, string? right) =>
        TryParse(left, out var a) && TryParse(right, out var b) && a.AsSpan().SequenceEqual(b);

    private static bool TryParse(string? text, out int[] segments)
    {
        segments = new int[MaxSegments];
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var index = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '.')
            {
                continue;
            }

            if (index >= MaxSegments)
            {
                return false;
            }

            var part = text.AsSpan(start, i - start);
            if (part.Length == 0 || (part.Length > 1 && part[0] == '0'))
            {
                return false;
            }

            long value = 0;
            foreach (var c in part)
            {
                if (c is < '0' or > '9')
                {
                    return false;
                }

                value = (value * 10) + (c - '0');
                if (value > int.MaxValue)
                {
                    return false;
                }
            }

            segments[index++] = (int)value;
            start = i + 1;
        }

        return true;
    }
}
