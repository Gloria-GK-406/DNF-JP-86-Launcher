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

    /// <summary>1 MB = 1024 × 1024 字节，与后台和 Windows 资源管理器一致（2026-11-09 用户裁定）。</summary>
    public const long BytesPerMegabyte = 1024 * 1024;

    public static string Megabytes(long bytes) =>
        ((double)bytes / BytesPerMegabyte).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    public static string Speed(double bytesPerSecond) =>
        (bytesPerSecond / BytesPerMegabyte).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";

    /// <summary>剩余时间；速度为 0 时下载器给不出估计（null），显示"—"。</summary>
    public static string Remaining(TimeSpan? remaining)
    {
        if (remaining is not { } value || value < TimeSpan.Zero)
        {
            return "—";
        }

        var seconds = (long)Math.Ceiling(value.TotalSeconds);
        return seconds < 60 ? $"{seconds} 秒" : $"{seconds / 60} 分 {seconds % 60} 秒";
    }

    public static string ShortDate(DateOnly? date) => date?.ToString("MM/dd", CultureInfo.InvariantCulture) ?? string.Empty;

    public static string LongDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>活动起止时间，写法与运营后台活动看板一致：缺开始为"即日起"，缺结束为"长期"。</summary>
    public static string EventPeriod(DateTime? startsAt, DateTime? endsAt) =>
        $"{startsAt?.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) ?? "即日起"} → "
        + (endsAt?.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) ?? "长期");

    public static (string Label, string Css) Kind(NewsKind kind) => kind switch
    {
        NewsKind.Event => ("活动", "e"),
        _ => ("公告", "n"),
    };

    public static (string Label, string Css) Kind(ChangelogKind kind) => kind switch
    {
        ChangelogKind.Launcher => ("启动器", "launcher"),
        _ => ("游戏", "client"),
    };
}
