using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Dfo.Launcher.Standalone.Hosting;

/// <summary>
/// 单机版与联网版相互隔离的标识：单实例锁、WebView2 用户数据目录、偏好文件名、配置文件名。
/// 组装代码只从这里取值，不在别处拼接。
/// </summary>
internal static class StandaloneIdentity
{
    public const string PreferencesFileName = "Launcher.local.preferences.json";

    public const string ConfigurationFileName = "Launcher.ini";

    private const string MutexPrefix = @"Local\DfoLauncherLocal-";

    private const string ApplicationDirectoryName = "DfoLauncherLocal";

    /// <summary>每个游戏目录一把锁，路径不区分大小写、忽略末尾分隔符（哈希规则与联网版相同）。</summary>
    public static string MutexName(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory)).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..32];
        return MutexPrefix + hash;
    }

    /// <summary><c>%LOCALAPPDATA%\DfoLauncherLocal\WebView2</c>。</summary>
    public static string WebView2DataDirectory(string localAppData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localAppData);
        return Path.Combine(localAppData, ApplicationDirectoryName, "WebView2");
    }
}
