using System.IO;
using Dfo.Launcher.Preview;
using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Hosting;

/// <summary>
/// 命令行：<c>--game-dir &lt;目录&gt;</c>（引导器总会传入）、<c>--from-update</c>（"立即重启"后由引导器转来）、
/// <c>--preview[=场景]</c>。不认识的参数忽略。
/// </summary>
public sealed record LauncherArguments(string? GameDirectory, bool FromUpdate, PreviewOptions? Preview)
{
    public const string GameDirectoryOption = "--game-dir";

    public static LauncherArguments Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string? gameDirectory = null;
        var fromUpdate = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (string.Equals(argument, GameDirectoryOption, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < arguments.Count && !string.IsNullOrWhiteSpace(arguments[i + 1]))
                {
                    gameDirectory = arguments[++i];
                }
            }
            else if (string.Equals(argument, LauncherSelfUpdater.FromUpdateArgument, StringComparison.OrdinalIgnoreCase))
            {
                fromUpdate = true;
            }
        }

        return new LauncherArguments(gameDirectory, fromUpdate, PreviewOptions.Parse(arguments));
    }

    /// <summary>游戏目录：<c>--game-dir</c> 的完整路径；没有时为程序所在目录（开发运行、直接打开旧版启动器）。</summary>
    public string ResolveGameDirectory(string programDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(this.GameDirectory ?? programDirectory));
}
