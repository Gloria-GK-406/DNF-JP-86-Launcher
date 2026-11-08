using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Content;

/// <summary>
/// 下载暂存目录 <c>&lt;游戏目录&gt;/.dnfupdate/staging/</c> 的文件命名（设计稿第 6.5、6.6 节）：
/// <list type="bullet">
/// <item><c>&lt;sha256&gt;</c>：已校验的成品，内容是解压后的原文件；</item>
/// <item><c>&lt;sha256&gt;.part</c>：下载中的对象原始字节（可能是 zstd 压缩的），断点续传从它的长度接着下；</item>
/// <item><c>&lt;sha256&gt;.tmp</c>：解压中的临时文件，校验通过才改名为成品。</item>
/// </list>
/// 文件名一律用小写 sha256。全部状态都在磁盘上，所以进程重启后同样能续传、复用成品。
/// </summary>
public static class ContentStaging
{
    public const string DirectoryName = "staging";
    public const string PartExtension = ".part";
    public const string TempExtension = ".tmp";

    public static string GetDirectory(string gameDirectory) =>
        Path.Combine(InstallState.GetDirectory(gameDirectory), DirectoryName);

    /// <summary>已校验成品的路径。</summary>
    public static string GetFinishedPath(string gameDirectory, string sha256) =>
        Path.Combine(GetDirectory(gameDirectory), Normalize(sha256));

    public static string GetPartPath(string gameDirectory, string sha256) =>
        GetFinishedPath(gameDirectory, sha256) + PartExtension;

    public static string GetTempPath(string gameDirectory, string sha256) =>
        GetFinishedPath(gameDirectory, sha256) + TempExtension;

    /// <summary>sha256 的规范形式（小写）；不是 64 位十六进制时抛 <see cref="ArgumentException"/>，防止拼出其他路径。</summary>
    public static string Normalize(string sha256)
    {
        if (!ContentManifestRules.IsSha256(sha256))
        {
            throw new ArgumentException($"sha256 不是 64 位十六进制：{sha256}", nameof(sha256));
        }

        return sha256.ToLowerInvariant();
    }
}
