using System.Security.Cryptography;
using Dfo.Launcher.Contracts.Manifests;
using ZstdSharp;

namespace Dfo.ReleaseTool;

/// <summary>写入对象的结果。</summary>
/// <param name="Zsize">对象以 zstd 存放时的压缩后大小；原样存放时为 null。</param>
/// <param name="Written">本次是否新写了对象（对象已存在时为 false）。</param>
public sealed record StoredObject(long? Zsize, bool Written);

/// <summary>
/// 内容寻址对象目录（BD-003）：<c>objects/&lt;sha256 前两位&gt;/&lt;sha256&gt;</c>。
/// 对象已存在就不再写；只有压缩后至少小 5% 才存 zstd 版本，否则存原文件。
/// 先写同目录临时文件再改名，中断不会留下半个对象。
/// </summary>
public sealed class ObjectStore
{
    /// <summary>zstd 压缩级别：兼顾压缩率与数 GB 客户端的发布耗时。</summary>
    public const int CompressionLevel = 9;

    private static readonly byte[] ZstdMagic = [0x28, 0xB5, 0x2F, 0xFD];

    private readonly string objectsRoot;

    public ObjectStore(string outputRoot)
    {
        this.objectsRoot = Path.Combine(outputRoot, "objects");
    }

    public static string ComputeSha256(string path)
    {
        using var stream = OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>压缩后大小是否达到"至少小 5%"。</summary>
    public static bool IsWorthCompressing(long size, long compressedSize) =>
        size > 0 && compressedSize * 100 <= size * 95;

    /// <summary>对象的本地路径：<c>objects/</c> + <see cref="ContentManifest.GetObjectKey"/>，与版本文件中的下载地址一一对应。</summary>
    public string GetObjectPath(string sha256) =>
        Path.Combine(this.objectsRoot, ContentManifest.GetObjectKey(sha256).Replace('/', Path.DirectorySeparatorChar));

    /// <summary>保证 <paramref name="sha256"/> 对应的对象存在，返回其存放形式。</summary>
    public StoredObject Store(string sourcePath, string sha256, long size)
    {
        var target = this.GetObjectPath(sha256);
        if (File.Exists(target))
        {
            return new StoredObject(InspectExisting(target, size), Written: false);
        }

        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{sha256}.{Guid.NewGuid():N}.tmp");
        try
        {
            long? zsize = null;
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var input = OpenRead(sourcePath))
                using (var compressor = new CompressionStream(output, CompressionLevel, leaveOpen: true))
                {
                    input.CopyTo(compressor);
                }

                if (IsWorthCompressing(size, output.Length))
                {
                    zsize = output.Length;
                }
                else
                {
                    output.SetLength(0);
                    using var input = OpenRead(sourcePath);
                    input.CopyTo(output);
                }
            }

            File.Move(temp, target, overwrite: false);
            return new StoredObject(zsize, Written: true);
        }
        catch (IOException) when (File.Exists(target))
        {
            // 另一个发布进程刚写入同一对象：内容由 sha256 决定，按已存在处理。
            return new StoredObject(InspectExisting(target, size), Written: false);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// 已存在的对象：长度等于原文件为原样存放；更短且以 zstd 帧头开头为压缩存放；
    /// 其余情况说明对象损坏，报错而不是猜。
    /// </summary>
    private static long? InspectExisting(string path, long size)
    {
        var length = new FileInfo(path).Length;
        if (length == size)
        {
            return null;
        }

        if (length < size && IsWorthCompressing(size, length) && StartsWithZstdMagic(path))
        {
            return length;
        }

        throw new ReleaseToolException($"已存在的对象与源文件不符（长度 {length}，源文件 {size}），请检查后删除：{path}");
    }

    private static bool StartsWithZstdMagic(string path)
    {
        Span<byte> header = stackalloc byte[4];
        using var stream = OpenRead(path);
        return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
            && header.SequenceEqual(ZstdMagic);
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1 << 16);
}
