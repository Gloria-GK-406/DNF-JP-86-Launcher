using System.Text;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Content;

/// <summary>本地已安装版本：<c>installed.json</c> 解析出的版本文件与原文。</summary>
public sealed record InstalledContent(ContentManifest Manifest, string Json)
{
    public string Version => this.Manifest.Version;
}

/// <summary>未提交的应用记录（<c>applying.json</c> 及保留下来的更早记录）。</summary>
/// <param name="Manifests">能解析的记录。</param>
/// <param name="Corrupt">至少有一份记录解析不了：游戏目录处于未知状态，需要"检查并修复"。</param>
public sealed record PendingApply(IReadOnlyList<InstalledContent> Manifests, bool Corrupt)
{
    public static PendingApply None { get; } = new([], false);
}

/// <summary>
/// 本地安装状态 <c>&lt;游戏目录&gt;/.dnfupdate/installed.json</c>（设计稿第 6.4 节），内容是已安装版本的版本文件原文。
/// 读取时只解析、不验签（第 6.1 节：信任本地）。
/// <para>
/// 另有未提交的应用记录 <c>applying.json</c>（对设计稿第 6.6 节的补充）：应用器在改动第一个游戏文件之前写入目标版本文件原文，
/// <c>installed.json</c> 提交后删除。应用中断后、恢复前有效版本又变了时，检查更新靠它把"中断时可能已写入的内容"也算进差异。
/// 写入新记录时，如果已有一份不同版本的记录，先把它另存为 <c>applying-&lt;版本&gt;.json</c>，连续多次中断也不丢。
/// </para>
/// </summary>
public static class InstallState
{
    public const string DirectoryName = ".dnfupdate";
    public const string FileName = "installed.json";
    public const string ApplyingFileName = "applying.json";
    private const string PreservedPrefix = "applying-";
    private const string JsonExtension = ".json";

    public static string GetDirectory(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        return Path.Combine(gameDirectory, DirectoryName);
    }

    public static string GetPath(string gameDirectory) => Path.Combine(GetDirectory(gameDirectory), FileName);

    public static string GetApplyingPath(string gameDirectory) => Path.Combine(GetDirectory(gameDirectory), ApplyingFileName);

    /// <summary>
    /// 读取已安装版本。文件缺失，或内容解析不出版本文件（JSON 非法、缺字段、版本号不合法、<c>files</c> 有空元素）时
    /// 返回 null，即"缺失"，由调用者当作需要修复处理。其他读文件错误（如被占用）照常抛出。
    /// </summary>
    public static InstalledContent? Read(string gameDirectory)
    {
        var path = GetPath(gameDirectory);
        string json;
        try
        {
            json = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        return Parse(json);
    }

    /// <summary>
    /// 读取全部未提交的应用记录。没有时返回 <see cref="PendingApply.None"/>；文件被占用等 IO 错误照常抛出。
    /// </summary>
    public static PendingApply ReadPending(string gameDirectory) => ReadPending(gameDirectory, installedVersion: null);

    /// <summary>
    /// 读取未提交的应用记录，忽略版本号不大于 <paramref name="installedVersion"/> 的记录。
    /// 提交时总会清除全部记录，而网关的有效版本只增不减，所以这类记录只可能是提交后清除失败的残留；
    /// 顺带再尝试删除一次，删不掉就留着，下次照样忽略。<paramref name="installedVersion"/> 为 null 时不忽略任何记录。
    /// </summary>
    public static PendingApply ReadPending(string gameDirectory, string? installedVersion)
    {
        var directory = GetDirectory(gameDirectory);
        if (!Directory.Exists(directory))
        {
            return PendingApply.None;
        }

        ReleaseVersion? installed = installedVersion is not null && ReleaseVersion.TryParse(installedVersion, out var parsed) ? parsed : null;
        var manifests = new List<InstalledContent>();
        var corrupt = false;
        foreach (var path in Directory.EnumerateFiles(directory).Where(path => IsPendingName(Path.GetFileName(path))).Order(StringComparer.Ordinal))
        {
            string json;
            try
            {
                json = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            if (Parse(json) is not { } manifest)
            {
                corrupt = true;
            }
            else if (installed is not null && ReleaseVersion.Parse(manifest.Version) <= installed)
            {
                TryDelete(path);
            }
            else
            {
                manifests.Add(manifest);
            }
        }

        return manifests.Count == 0 && !corrupt ? PendingApply.None : new PendingApply(manifests, corrupt);
    }

    /// <summary>
    /// 原子写入 <c>applying.json</c>。已有一份能解析、版本不同的记录时，先把它另存为 <c>applying-&lt;版本&gt;.json</c>；
    /// 解析不了的旧记录直接覆盖（此时计划来自"检查并修复"的全量扫描）。
    /// </summary>
    public static void WriteApplying(string gameDirectory, string targetVersion, string manifestJson)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        var target = ReleaseVersion.Parse(targetVersion);
        var directory = GetDirectory(gameDirectory);
        Directory.CreateDirectory(directory);
        var path = GetApplyingPath(gameDirectory);
        string? existing = null;
        try
        {
            existing = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (FileNotFoundException)
        {
            // 没有旧记录。
        }

        if (existing is not null
            && Parse(existing) is { } previous
            && ReleaseVersion.Parse(previous.Version) != target)
        {
            var preserved = Path.Combine(directory, PreservedPrefix + ReleaseVersion.Parse(previous.Version) + JsonExtension);
            if (!File.Exists(preserved))
            {
                WriteAtomic(preserved, existing);
            }
        }

        WriteAtomic(path, manifestJson);
    }

    /// <summary>
    /// 删除全部未提交的应用记录（提交后调用）。删不掉的留着：它们的版本不大于已安装版本，
    /// 检查时被 <see cref="ReadPending(string, string?)"/> 忽略并再删一次。
    /// </summary>
    public static void ClearPending(string gameDirectory)
    {
        var directory = GetDirectory(gameDirectory);
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory).Where(path => IsPendingName(Path.GetFileName(path))))
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // 见上。
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 见上。
        }
    }

    private static bool IsPendingName(string name) =>
        string.Equals(name, ApplyingFileName, StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith(PreservedPrefix, StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(JsonExtension, StringComparison.OrdinalIgnoreCase)
            && ReleaseVersion.TryParse(name[PreservedPrefix.Length..^JsonExtension.Length], out _));

    private static InstalledContent? Parse(string json)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<ContentManifest>(json, ContractJson.Options);
            return manifest is not null
                && ReleaseVersion.TryParse(manifest.Version, out _)
                && manifest.Files is not null
                && manifest.Files.All(file => file is not null)
                    ? new InstalledContent(manifest, json)
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 原子写入：先写同目录下的临时文件并刷到磁盘，再用 <see cref="File.Move(string, string, bool)"/>（覆盖）改名到位。
    /// 同一卷上这是一次改名（Windows 上为带 REPLACE_EXISTING 的 MoveFileEx），读者要么看到旧内容、要么看到新内容。
    /// 失败时删掉临时文件，原文件不变。
    /// </summary>
    public static void Write(string gameDirectory, string manifestJson)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        var directory = GetDirectory(gameDirectory);
        Directory.CreateDirectory(directory);
        WriteAtomic(Path.Combine(directory, FileName), manifestJson);
    }

    internal static void WriteAtomic(string target, string manifestJson)
    {
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(manifestJson);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, target, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 残留的临时文件不影响正确性，下次写入换新名字；残留的过期记录下次检查时再删。
        }
    }
}
