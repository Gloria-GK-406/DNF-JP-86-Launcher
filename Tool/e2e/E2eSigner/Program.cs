using System.Text;
using System.Text.Json;
using Dfo.Launcher.Contracts.Signing;

// 用法：Dfo.E2eSigner --key <私钥文件> --in <JSON 文件> --out <输出文件>
// 用私钥对 JSON 签名（替换已有的 signature），写到输出文件；输出文件已存在时拒绝覆盖。
// 不做任何内容校验：它的用途正是构造内容违规、但签名有效的文档。
const string Usage = "用法：Dfo.E2eSigner --key <私钥文件> --in <JSON 文件> --out <输出文件>";

var options = new Dictionary<string, string>(StringComparer.Ordinal);
for (var i = 0; i < args.Length; i += 2)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length || !options.TryAdd(args[i][2..], args[i + 1]))
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }
}

if (!options.TryGetValue("key", out var keyPath) || !options.TryGetValue("in", out var inputPath)
    || !options.TryGetValue("out", out var outputPath) || options.Count != 3)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

try
{
    var signer = new Ed25519Signer(File.ReadAllText(keyPath).Trim());
    var signed = signer.Sign(File.ReadAllText(inputPath));
    if (File.Exists(outputPath))
    {
        Console.Error.WriteLine($"输出文件已存在，拒绝覆盖：{outputPath}");
        return 1;
    }

    File.WriteAllText(outputPath, signed, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    Console.WriteLine(outputPath);
    return 0;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
{
    Console.Error.WriteLine($"签名失败：{exception.Message}");
    return 1;
}
