using System.IO;

namespace Dfo.Launcher.Standalone.Hosting;

/// <summary>
/// 命令行只认 <c>--preview</c> 与 <c>--preview=&lt;场景&gt;</c>，其他参数忽略。场景原样保存为小写字符串，
/// 是否受支持由预览工厂判断。没有 <c>--game-dir</c>：游戏目录固定为程序所在目录。
/// </summary>
public sealed record StandaloneArguments(string? PreviewScenario)
{
    public const string DefaultPreviewScenario = "ready";

    private const string PreviewOption = "--preview";

    public bool IsPreview => this.PreviewScenario is not null;

    /// <summary>游戏目录：程序所在目录的完整路径，不带末尾分隔符。</summary>
    public static string GameDirectory =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

    public static StandaloneArguments Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (var argument in arguments)
        {
            if (string.Equals(argument, PreviewOption, StringComparison.OrdinalIgnoreCase))
            {
                return new StandaloneArguments(DefaultPreviewScenario);
            }

            if (argument.StartsWith(PreviewOption + "=", StringComparison.OrdinalIgnoreCase))
            {
                return new StandaloneArguments(argument[(PreviewOption.Length + 1)..].Trim().ToLowerInvariant());
            }
        }

        return new StandaloneArguments((string?)null);
    }
}
