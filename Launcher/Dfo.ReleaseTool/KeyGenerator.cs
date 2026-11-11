using System.Text;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.ReleaseTool;

public sealed record KeyGenerationResult(string PrivateKeyPath, string PublicKeyPath, string PublicKey);

/// <summary>生成签名密钥对（RQ-022）。只写到调用者指定的目录，任一目标文件已存在就拒绝。</summary>
public static class KeyGenerator
{
    public const string PrivateKeyFileName = "signing.key";
    public const string PublicKeyFileName = "signing.pub";

    public static KeyGenerationResult Generate(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        var privatePath = Path.Combine(outputDirectory, PrivateKeyFileName);
        var publicPath = Path.Combine(outputDirectory, PublicKeyFileName);
        ReleaseOutput.EnsureAbsent(privatePath);
        ReleaseOutput.EnsureAbsent(publicPath);

        Directory.CreateDirectory(outputDirectory);
        var keys = Ed25519KeyPair.Generate();
        WriteNew(privatePath, keys.PrivateKey);
        WriteNew(publicPath, keys.PublicKey);
        return new KeyGenerationResult(privatePath, publicPath, keys.PublicKey);
    }

    private static void WriteNew(string path, string base64)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(Encoding.ASCII.GetBytes(base64 + "\n"));
        }
        catch (IOException exception) when (File.Exists(path))
        {
            throw new ReleaseToolException($"输出文件已存在，拒绝覆盖：{path}", exception);
        }
    }
}
