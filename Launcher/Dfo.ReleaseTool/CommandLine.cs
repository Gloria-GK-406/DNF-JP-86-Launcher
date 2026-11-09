namespace Dfo.ReleaseTool;

/// <summary>
/// 只支持 <c>--name value</c> 形式的参数解析。每个选项必须带值；
/// 只有调用方声明为可重复的选项才允许出现多次。
/// </summary>
public sealed class CommandLine
{
    private readonly Dictionary<string, List<string>> values;

    private CommandLine(Dictionary<string, List<string>> values)
    {
        this.values = values;
    }

    /// <param name="args">命令名之后的参数。</param>
    /// <param name="allowed">允许的选项名（不含 <c>--</c>）。</param>
    /// <param name="repeatable">允许出现多次的选项名。</param>
    public static CommandLine Parse(
        IReadOnlyList<string> args,
        IReadOnlyCollection<string> allowed,
        IReadOnlyCollection<string>? repeatable = null)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i += 2)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length == 2)
            {
                throw new UsageException($"无法识别的参数“{token}”，参数必须写成 --名称 值。");
            }

            var name = token[2..];
            if (!allowed.Contains(name))
            {
                throw new UsageException($"未知选项 --{name}。");
            }

            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new UsageException($"选项 --{name} 缺少值。");
            }

            if (!values.TryGetValue(name, out var list))
            {
                list = [];
                values[name] = list;
            }
            else if (repeatable is null || !repeatable.Contains(name))
            {
                throw new UsageException($"选项 --{name} 只能出现一次。");
            }

            list.Add(args[i + 1]);
        }

        return new CommandLine(values);
    }

    public string Required(string name) =>
        this.Optional(name) ?? throw new UsageException($"缺少必填选项 --{name}。");

    public string? Optional(string name) =>
        this.values.TryGetValue(name, out var list) ? list[0] : null;

    public IReadOnlyList<string> All(string name) =>
        this.values.TryGetValue(name, out var list) ? list : [];
}
