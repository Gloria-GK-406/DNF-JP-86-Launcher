using System.Globalization;
using Dfo.Launcher.Contracts;

namespace Dfo.Launcher.Mocks;

/// <summary>
/// 独立运行的命令行：
/// <c>gameserver --port &lt;p&gt; [--token &lt;t&gt;] --pvf &lt;sha256&gt; [--channel-host &lt;h&gt;] [--channel-port &lt;p&gt;]</c>，
/// <c>cdn --port &lt;p&gt; --root &lt;目录&gt;</c>。启动后打印 <c>listening: http://127.0.0.1:xxxx</c>，运行到取消为止。
/// 没有 <c>--token</c> 时从环境变量 <see cref="TokenEnvironmentVariable"/> 读取：命令行能被本机任何进程读到，环境变量不能。
/// </summary>
public static class MockCli
{
    /// <summary>gameserver 的 token 来源（未给 <c>--token</c> 时）。</summary>
    public const string TokenEnvironmentVariable = "DFO_MOCK_SERVER_TOKEN";

    public const string Usage = """
        用法：
          Dfo.Launcher.Mocks gameserver --port <p> [--token <t>] --pvf <sha256> [--channel-host <h>] [--channel-port <p>]
          Dfo.Launcher.Mocks cdn --port <p> --root <目录>
        gameserver 未给 --token 时读环境变量 DFO_MOCK_SERVER_TOKEN（推荐，命令行能被其他进程读到）。
        --port 为 0 时随机分配端口。启动后打印 listening: <地址>，按 Ctrl+C 停止。
        """;

    /// <param name="getEnvironmentVariable">读环境变量，缺省为 <see cref="Environment.GetEnvironmentVariable(string)"/>；测试可注入。</param>
    /// <returns>0 正常停止；2 参数错误。</returns>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken stop,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
        if (args.Length == 0)
        {
            await stderr.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        Dictionary<string, string> options;
        try
        {
            options = ParseOptions(args.AsSpan(1));
        }
        catch (FormatException exception)
        {
            await stderr.WriteLineAsync(exception.Message).ConfigureAwait(false);
            await stderr.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        IAsyncDisposable host;
        Uri baseUri;
        try
        {
            switch (args[0])
            {
                case "gameserver":
                    var server = await MockGameServer.StartAsync(new MockGameServerOptions
                    {
                        Port = Port(options, "port"),
                        Token = Token(options, getEnvironmentVariable),
                        PvfSha256 = Required(options, "pvf"),
                        Channel = new ChannelEndpoint(
                            options.GetValueOrDefault("channel-host", "127.0.0.1"),
                            options.ContainsKey("channel-port") ? Port(options, "channel-port") : 7001),
                        ControlEndpoints = true,
                    }, stop).ConfigureAwait(false);
                    (host, baseUri) = (server, server.BaseUri);
                    break;
                case "cdn":
                    var cdn = await MockCdn.StartAsync(
                        Required(options, "root"),
                        Port(options, "port"),
                        controlEndpoints: true,
                        stop).ConfigureAwait(false);
                    (host, baseUri) = (cdn, cdn.BaseUri);
                    break;
                default:
                    throw new FormatException($"未知子命令：{args[0]}");
            }
        }
        catch (Exception exception) when (exception is FormatException or DirectoryNotFoundException)
        {
            await stderr.WriteLineAsync(exception.Message).ConfigureAwait(false);
            await stderr.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        await using (host.ConfigureAwait(false))
        {
            await stdout.WriteLineAsync($"listening: {MockHost.Origin(baseUri)}").ConfigureAwait(false);
            await stdout.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await Task.Delay(Timeout.Infinite, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        return 0;
    }

    private static Dictionary<string, string> ParseOptions(ReadOnlySpan<string> args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (!name.StartsWith("--", StringComparison.Ordinal) || name.Length == 2)
            {
                throw new FormatException($"无法识别的参数：{name}");
            }

            if (i + 1 >= args.Length)
            {
                throw new FormatException($"{name} 缺少值。");
            }

            options[name[2..]] = args[++i];
        }

        return options;
    }

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out var value) && value.Length > 0
            ? value
            : throw new FormatException($"缺少 --{name}。");

    private static string Token(Dictionary<string, string> options, Func<string, string?> getEnvironmentVariable)
    {
        if (options.ContainsKey("token"))
        {
            return Required(options, "token");
        }

        var value = getEnvironmentVariable(TokenEnvironmentVariable);
        return string.IsNullOrEmpty(value)
            ? throw new FormatException($"缺少 --token，环境变量 {TokenEnvironmentVariable} 也没有设置。")
            : value;
    }

    private static int Port(Dictionary<string, string> options, string name)
    {
        var text = Required(options, name);
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port <= 65535
            ? port
            : throw new FormatException($"--{name} 不是 0–65535 的端口：{text}");
    }
}
