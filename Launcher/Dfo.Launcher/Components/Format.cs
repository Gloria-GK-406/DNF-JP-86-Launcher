using System.Globalization;
using System.Reflection;
using Dfo.Launcher.Content;

namespace Dfo.Launcher.Components;

internal static class Format
{
    public static string LauncherVersion { get; } =
        (typeof(Format).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(Format).Assembly.GetName().Version?.ToString(3)
            ?? "0.0.0").Split('+')[0];

    public static string Megabytes(long bytes) =>
        (bytes / 1_000_000d).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    public static string Speed(double bytesPerSecond) =>
        (bytesPerSecond / 1_000_000d).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";

    public static string Remaining(long remainingBytes, double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return "—";
        }

        var seconds = (int)Math.Ceiling(remainingBytes / bytesPerSecond);
        return seconds < 60 ? $"{seconds} 秒" : $"{seconds / 60} 分 {seconds % 60} 秒";
    }

    public static string ShortDate(DateOnly date) => date.ToString("MM/dd", CultureInfo.InvariantCulture);

    public static string LongDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static (string Label, string Css) Kind(NewsKind kind) => kind switch
    {
        NewsKind.Event => ("活动", "e"),
        NewsKind.Update => ("更新", "u"),
        NewsKind.Maintenance => ("维护", "m"),
        _ => ("公告", "n"),
    };

    public static (string Label, string Css) Kind(ChangelogKind kind) => kind switch
    {
        ChangelogKind.Client => ("客户端", "client"),
        ChangelogKind.Launcher => ("启动器", "launcher"),
        _ => ("服务端", "server"),
    };
}
