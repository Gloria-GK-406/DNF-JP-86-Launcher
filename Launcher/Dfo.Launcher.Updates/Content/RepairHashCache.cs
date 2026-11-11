using System.Text.Json;
using System.Text.Json.Serialization;
using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Content;

/// <summary>
/// 重建版本信息时的哈希缓存 <c>&lt;游戏目录&gt;/.dnfupdate/hashcache.json</c>：相对路径 → （大小、最后写入时间、sha256）。
/// 全量校验一个客户端要读几个 GB，中途取消或崩溃后再来一次时，大小与写入时间都没变的文件直接用缓存的 sha256。
/// <list type="bullet">
/// <item>只在重建（没有可用的 <c>installed.json</c>）时使用；有版本信息时的"检查并修复"总是重新计算，用来发现被改动的文件。</item>
/// <item><c>installed.json</c> 提交后删除：平时不留缓存，也就不会有过期的缓存。</item>
/// <item>文件损坏或格式不对时当作空缓存；写缓存失败不影响校验结果。</item>
/// </list>
/// </summary>
public sealed class RepairHashCache
{
    public const string FileName = "hashcache.json";
    private const int CurrentVersion = 1;

    private readonly string path;
    private readonly Dictionary<string, Entry> entries;
    private bool dirty;

    private RepairHashCache(string path, Dictionary<string, Entry> entries)
    {
        this.path = path;
        this.entries = entries;
    }

    public int Count => this.entries.Count;

    public static string GetPath(string gameDirectory) => Path.Combine(InstallState.GetDirectory(gameDirectory), FileName);

    /// <summary>读取缓存；不存在、读不了或格式不对时返回空缓存。</summary>
    public static RepairHashCache Load(string gameDirectory)
    {
        var path = GetPath(gameDirectory);
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllBytes(path));
            if (document is { Version: CurrentVersion, Entries: { } stored })
            {
                foreach (var (key, entry) in stored)
                {
                    if (entry is not null && ContentManifestRules.IsSha256(entry.Sha256))
                    {
                        entries[key] = entry;
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            entries.Clear();
        }

        return new RepairHashCache(path, entries);
    }

    /// <summary>删除缓存文件；不存在或删不掉都不报错。</summary>
    public static void Delete(string gameDirectory)
    {
        try
        {
            File.Delete(GetPath(gameDirectory));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 留着也无妨：下次重建时大小或写入时间不符的条目会重新计算。
        }
    }

    /// <summary>大小与最后写入时间都与缓存相同时返回缓存的 sha256。</summary>
    public string? TryGet(string relativePath, long size, DateTime lastWriteUtc)
    {
        return this.entries.TryGetValue(relativePath, out var entry) && entry.Size == size && entry.LastWriteTicks == lastWriteUtc.Ticks
            ? entry.Sha256
            : null;
    }

    public void Set(string relativePath, long size, DateTime lastWriteUtc, string sha256)
    {
        this.entries[relativePath] = new Entry { Size = size, LastWriteTicks = lastWriteUtc.Ticks, Sha256 = sha256 };
        this.dirty = true;
    }

    /// <summary>有新条目时原子写回；失败时忽略（缓存只是加速）。</summary>
    public void Save()
    {
        if (!this.dirty)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
            var json = JsonSerializer.Serialize(new Document { Version = CurrentVersion, Entries = this.entries });
            InstallState.WriteAtomic(this.path, json);
            this.dirty = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class Document
    {
        [JsonPropertyName("version")]
        public int Version { get; init; }

        [JsonPropertyName("entries")]
        public Dictionary<string, Entry>? Entries { get; init; }
    }

    private sealed class Entry
    {
        [JsonPropertyName("size")]
        public long Size { get; init; }

        [JsonPropertyName("lastWrite")]
        public long LastWriteTicks { get; init; }

        [JsonPropertyName("sha256")]
        public string Sha256 { get; init; } = string.Empty;
    }
}
