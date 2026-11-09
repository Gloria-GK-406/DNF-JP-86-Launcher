using System.Text;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.ReleaseTool;

/// <summary>发布命令共用的输入校验与输出写入。</summary>
internal static class ReleaseOutput
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static ReleaseVersion ParseVersion(string text) =>
        ReleaseVersion.TryParse(text, out var version)
            ? version
            : throw new UsageException($"版本号“{text}”非法：应为 1–4 段以点分隔的非负整数，如 0.2.14。");

    /// <summary>读取私钥文件（base64 的 32 字节 Ed25519 私钥）并创建签名器。</summary>
    public static Ed25519Signer LoadSigner(string keyPath)
    {
        string text;
        try
        {
            text = File.ReadAllText(keyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ReleaseToolException($"无法读取私钥文件：{keyPath}（{exception.Message}）", exception);
        }

        try
        {
            return new Ed25519Signer(text.Trim());
        }
        catch (ArgumentException exception)
        {
            throw new ReleaseToolException($"私钥文件内容不是 32 字节 Ed25519 私钥的 base64：{keyPath}", exception);
        }
    }

    /// <summary>
    /// 按网关与启动器共用的地址规则（<paramref name="isAllowed"/>，来自 <see cref="ContentManifestRules"/>）校验 CDN 地址，
    /// 返回去掉末尾 <c>/</c> 的形式。不合格时报用法错误，不写任何产物。
    /// </summary>
    public static string ParseBaseUrl(string text, string optionName, Func<string?, bool> isAllowed)
    {
        ArgumentNullException.ThrowIfNull(isAllowed);
        if (!isAllowed(text))
        {
            throw new UsageException(
                $"--{optionName} 必须是不带查询串、片段与用户信息的 https 绝对地址，http 只允许本机地址：{text}");
        }

        return text.TrimEnd('/');
    }

    /// <summary>写入新文件；目标已存在时拒绝覆盖。先写临时文件再改名。</summary>
    public static void WriteNewText(string path, string content)
    {
        EnsureAbsent(path);
        WriteViaTemp(path, temp => File.WriteAllText(temp, content, Utf8NoBom));
    }

    public static void EnsureAbsent(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            throw new ReleaseToolException($"输出文件已存在，拒绝覆盖：{path}");
        }
    }

    /// <summary>由 <paramref name="write"/> 写临时文件，再改名为 <paramref name="path"/>（不覆盖）。</summary>
    public static void WriteViaTemp(string path, Action<string> write)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            write(temp);
            try
            {
                File.Move(temp, path, overwrite: false);
            }
            catch (IOException exception) when (File.Exists(path))
            {
                throw new ReleaseToolException($"输出文件已存在，拒绝覆盖：{path}", exception);
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
