namespace Dfo.ReleaseTool;

/// <summary>命令行入口：解析参数、调用发布类、输出结果。退出码 0 成功，1 发布失败，2 用法错误。</summary>
public static class ReleaseToolCli
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int UsageError = 2;

    private const string Usage = """
        用法：
          Dfo.ReleaseTool keygen --out <目录>
          Dfo.ReleaseTool content --source <客户端目录> --version <版本号> --key <私钥文件> --out <CDN 根目录>
                                  --object-base <对象地址前缀> [--base <上一版版本文件>] [--protect <模式>]...
          Dfo.ReleaseTool launcher --source <启动器发布目录或 zip> --version <版本号> --key <私钥文件>
                                   --out <CDN 根目录> --url-base <CDN 根地址>
        """;

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        try
        {
            if (args.Count == 0)
            {
                throw new UsageException("缺少命令。");
            }

            var rest = args.Skip(1).ToList();
            switch (args[0])
            {
                case "keygen":
                    RunKeygen(rest, stdout);
                    break;
                case "content":
                    RunContent(rest, stdout);
                    break;
                case "launcher":
                    RunLauncher(rest, stdout);
                    break;
                default:
                    throw new UsageException($"未知命令“{args[0]}”。");
            }

            return Success;
        }
        catch (UsageException exception)
        {
            stderr.WriteLine($"错误：{exception.Message}");
            stderr.WriteLine(Usage);
            return UsageError;
        }
        catch (ReleaseToolException exception)
        {
            stderr.WriteLine($"错误：{exception.Message}");
            return Failure;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"错误：文件读写失败：{exception.Message}");
            return Failure;
        }
    }

    private static void RunKeygen(IReadOnlyList<string> args, TextWriter stdout)
    {
        var options = CommandLine.Parse(args, ["out"]);
        var result = KeyGenerator.Generate(options.Required("out"));
        stdout.WriteLine($"私钥：{result.PrivateKeyPath}（妥善保管，不要放进仓库）");
        stdout.WriteLine($"公钥：{result.PublicKeyPath}");
        stdout.WriteLine($"公钥 base64：{result.PublicKey}");
    }

    private static void RunContent(IReadOnlyList<string> args, TextWriter stdout)
    {
        var options = CommandLine.Parse(
            args,
            ["source", "version", "key", "out", "object-base", "base", "protect"],
            ["protect"]);
        var result = new ContentPublisher().Publish(new ContentPublishOptions(
            options.Required("source"),
            options.Required("version"),
            options.Required("key"),
            options.Required("out"),
            options.Required("object-base"),
            options.Optional("base"),
            options.All("protect")));

        stdout.WriteLine($"版本文件：{result.ManifestPath}");
        stdout.WriteLine(
            $"文件 {result.Manifest.Files.Count} 个；新写对象 {result.ObjectsWritten} 个，已存在跳过 {result.ObjectsSkipped} 个。");
        if (result.Diff is { } diff)
        {
            stdout.WriteLine($"相对 {diff.BaseVersion}：新增或变更 {diff.ChangedFiles} 个文件，需下载 {diff.DownloadBytes} 字节；删除 {diff.RemovedFiles} 个文件。");
            stdout.WriteLine($"不再使用的对象 {diff.UnusedObjects.Count} 个（清单：{result.UnusedListPath}）：");
            foreach (var sha256 in diff.UnusedObjects)
            {
                stdout.WriteLine(sha256);
            }
        }
    }

    private static void RunLauncher(IReadOnlyList<string> args, TextWriter stdout)
    {
        var options = CommandLine.Parse(args, ["source", "version", "key", "out", "url-base"]);
        var result = LauncherPublisher.Publish(new LauncherPublishOptions(
            options.Required("source"),
            options.Required("version"),
            options.Required("key"),
            options.Required("out"),
            options.Required("url-base")));

        stdout.WriteLine($"安装包：{result.PackagePath}（{result.Manifest.Size} 字节，sha256 {result.Manifest.Sha256}）");
        stdout.WriteLine($"启动器配置：{result.ManifestPath}");
        stdout.WriteLine($"下载地址：{result.Manifest.Url}");
    }
}
