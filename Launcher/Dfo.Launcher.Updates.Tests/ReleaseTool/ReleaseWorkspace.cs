using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;
using Dfo.ReleaseTool;
using ZstdSharp;

namespace Dfo.Launcher.Updates.Tests.ReleaseTool;

/// <summary>每个测试一个临时目录：密钥、源目录、CDN 输出目录都在里面，测试结束删除。</summary>
internal sealed class ReleaseWorkspace : IDisposable
{
    public const string ObjectBase = "https://cdn.example.com/objects/";

    public ReleaseWorkspace()
    {
        this.Root = Path.Combine(Path.GetTempPath(), "dfo-releasetool-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.Root);
        this.Keys = KeyGenerator.Generate(this.PathOf("keys"));
    }

    public string Root { get; }

    public KeyGenerationResult Keys { get; }

    public string KeyPath => this.Keys.PrivateKeyPath;

    public string Client => this.PathOf("client");

    public string Cdn => this.PathOf("cdn");

    public Ed25519Verifier Verifier => new(File.ReadAllText(this.Keys.PublicKeyPath).Trim());

    public string PathOf(string relative) => Path.Combine(this.Root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>在 <paramref name="baseDirectory"/> 下写文件，自动建目录。</summary>
    public static string WriteFile(string baseDirectory, string relative, byte[] content)
    {
        var path = Path.Combine(baseDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    public static byte[] Compressible(int size, string seed)
    {
        var line = Encoding.UTF8.GetBytes($"[{seed}] 可压缩的重复内容 0123456789 abcdefghijklmnopqrstuvwxyz\n");
        var bytes = new byte[size];
        for (var i = 0; i < size; i++)
        {
            bytes[i] = line[i % line.Length];
        }

        return bytes;
    }

    public static byte[] Random(int size) => RandomNumberGenerator.GetBytes(size);

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>造一个小客户端：几个文件、子目录、可压缩的大文件、不可压缩文件，以及默认 protect 会排除的文件。</summary>
    public void CreateClient()
    {
        WriteFile(this.Client, "Script.pvf", Compressible(1 << 20, "pvf"));
        WriteFile(this.Client, "DNF.exe", Random(64 * 1024));
        WriteFile(this.Client, "ImagePacks2/sprite_a.NPK", Random(8 * 1024));
        WriteFile(this.Client, "ImagePacks2/sub/sprite_b.NPK", Compressible(32 * 1024, "b"));
        WriteFile(this.Client, "中文/说明.txt", Encoding.UTF8.GetBytes("说明"));
        WriteFile(this.Client, "empty.dat", []);
        WriteFile(this.Client, "Launcher.ini", Encoding.UTF8.GetBytes("[Launcher]\nGateway=http://127.0.0.1\n"));
        WriteFile(this.Client, "launcher/app-1.0.0/Dfo.Launcher.exe", Random(1024));
        WriteFile(this.Client, ".dnfupdate/installed.json", Encoding.UTF8.GetBytes("{}"));
        WriteFile(this.Client, "screenshot/shot.png", Random(512));
        WriteFile(this.Client, "user.ini.user", Encoding.UTF8.GetBytes("x"));
        WriteFile(this.Client, "ImagePacks2/deep.ini.user", Encoding.UTF8.GetBytes("y"));
    }

    public string[] ContentArgs(string version, params string[] extra) =>
    [
        "content", "--source", this.Client, "--version", version, "--key", this.KeyPath,
        "--out", this.Cdn, "--object-base", ObjectBase, .. extra,
    ];

    public (int ExitCode, string Stdout, string Stderr) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = ReleaseToolCli.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    public string ObjectPath(string sha256) => Path.Combine(this.Cdn, "objects", sha256[..2], sha256);

    /// <summary>读出对象并按 zsize 还原为原文件内容。</summary>
    public byte[] ReadObject(ManifestFile file)
    {
        var stored = File.ReadAllBytes(this.ObjectPath(file.Sha256));
        if (file.Zsize is null)
        {
            Assert.Equal(file.Size, stored.LongLength);
            return stored;
        }

        Assert.Equal(file.Zsize.Value, stored.LongLength);
        using var input = new MemoryStream(stored);
        using var decompressor = new DecompressionStream(input);
        using var output = new MemoryStream();
        decompressor.CopyTo(output);
        return output.ToArray();
    }

    public ContentManifest ReadContentManifest(string version)
    {
        var json = File.ReadAllText(ContentPublisher.GetManifestPath(this.Cdn, version));
        var parsed = SignedDocument.Parse<ContentManifest>(json, this.Verifier);
        Assert.Equal(SignedDocumentStatus.Valid, parsed.Status);
        return parsed.Value!;
    }

    /// <summary>建目录联接（Windows 无需管理员权限）或符号链接。</summary>
    public static void CreateDirectoryLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
    }

    /// <summary>删除临时目录；杀毒或索引服务短暂占用文件时重试几次，仍失败就留给系统清理。</summary>
    public void Dispose()
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(this.Root); attempt++)
        {
            try
            {
                Directory.Delete(this.Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
