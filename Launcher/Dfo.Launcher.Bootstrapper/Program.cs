using System.ComponentModel;
using System.Diagnostics;

namespace Dfo.Launcher.Bootstrapper;

/// <summary>
/// 引导器入口：游戏目录取自身所在目录，按 <see cref="BootstrapDecision"/> 的决定启动启动器后立即退出
/// （退出后启动器可以替换引导器本身）。没有可启动的版本或启动失败时弹窗提示并以 1 退出。
/// </summary>
internal static class Program
{
    private const string Caption = "DNF 启动器";
    private const string MissingMessage = "启动器文件缺失，请重新安装。";
    private const string StartFailedMessage = "启动器启动失败，请重新安装。";

    private static int Main(string[] args)
    {
        var gameDirectory = AppContext.BaseDirectory;
        BootstrapResult result;
        try
        {
            result = BootstrapDecision.Decide(gameDirectory, args);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            NativeMethods.ShowError(Caption, StartFailedMessage);
            return 1;
        }

        if (result.ExecutablePath is null)
        {
            NativeMethods.ShowError(Caption, MissingMessage);
            return 1;
        }

        var info = new ProcessStartInfo(result.ExecutablePath)
        {
            WorkingDirectory = BootstrapDecision.NormalizeGameDirectory(gameDirectory),
            UseShellExecute = false,
        };
        foreach (var argument in result.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                NativeMethods.ShowError(Caption, StartFailedMessage);
                return 1;
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            NativeMethods.ShowError(Caption, StartFailedMessage);
            return 1;
        }

        return 0;
    }
}
