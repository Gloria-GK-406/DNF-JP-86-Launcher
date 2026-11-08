using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.ReleaseTool;

/// <summary><c>content</c> 命令的输入。</summary>
/// <param name="Source">客户端目录。</param>
/// <param name="Version">版本号。</param>
/// <param name="KeyPath">私钥文件。</param>
/// <param name="Output">CDN 根目录。</param>
/// <param name="ObjectBase">对象下载地址前缀。</param>
/// <param name="BasePath">上一版版本文件，可空。</param>
/// <param name="Protect">protect 模式；为空时用 <see cref="ProtectMatcher.DefaultPatterns"/>。</param>
public sealed record ContentPublishOptions(
    string Source,
    string Version,
    string KeyPath,
    string Output,
    string ObjectBase,
    string? BasePath = null,
    IReadOnlyList<string>? Protect = null);

/// <summary>与上一版的差异。</summary>
/// <param name="ChangedFiles">新增或变更的文件数。</param>
/// <param name="DownloadBytes">玩家需下载的字节数：新增与变更文件的 zsize，没有 zsize 时用 size。</param>
/// <param name="RemovedFiles">上一版有、这一版没有的文件数。</param>
/// <param name="UnusedObjects">上一版引用、这一版不再引用的对象 sha256，按序数排序。</param>
public sealed record ContentDiff(
    string BaseVersion,
    int ChangedFiles,
    long DownloadBytes,
    int RemovedFiles,
    IReadOnlyList<string> UnusedObjects);

public sealed record ContentPublishResult(
    string ManifestPath,
    ContentManifest Manifest,
    int ObjectsWritten,
    int ObjectsSkipped,
    ContentDiff? Diff,
    string? UnusedListPath);

/// <summary>内容发布（RQ-020）：写内容寻址对象，生成并签名版本文件，可选地与上一版比较。</summary>
public sealed class ContentPublisher
{
    private readonly TimeProvider timeProvider;

    public ContentPublisher(TimeProvider? timeProvider = null)
    {
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static string GetManifestPath(string output, string version) =>
        Path.Combine(output, "manifests", $"content-{version}.json");

    public static string GetUnusedListPath(string output, string version) =>
        Path.Combine(output, "manifests", $"unused-{version}.txt");

    public ContentPublishResult Publish(ContentPublishOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var version = ReleaseOutput.ParseVersion(options.Version);
        var objectBase = ReleaseOutput.ParseBaseUrl(options.ObjectBase, "object-base") + "/";
        var protect = CreateProtectMatcher(
            options.Protect is { Count: > 0 } patterns ? patterns : ProtectMatcher.DefaultPatterns);
        var signer = ReleaseOutput.LoadSigner(options.KeyPath);
        PathGuard.EnsureOutputOutsideSource(options.Source, options.Output);

        var manifestPath = GetManifestPath(options.Output, version.ToString());
        ReleaseOutput.EnsureAbsent(manifestPath);
        string? unusedPath = null;
        ContentManifest? baseManifest = null;
        if (options.BasePath is not null)
        {
            baseManifest = LoadBase(options.BasePath, signer, version);
            unusedPath = GetUnusedListPath(options.Output, version.ToString());
            ReleaseOutput.EnsureAbsent(unusedPath);
        }

        var sources = SourceScanner.Scan(options.Source, protect);
        if (sources.Count == 0)
        {
            throw new ReleaseToolException($"源目录中没有可发布的文件：{options.Source}");
        }

        var store = new ObjectStore(options.Output);
        var files = new List<ManifestFile>(sources.Count);
        int written = 0, skipped = 0;
        foreach (var source in sources)
        {
            var size = new FileInfo(source.FullPath).Length;
            var sha256 = ObjectStore.ComputeSha256(source.FullPath);
            var stored = store.Store(source.FullPath, sha256, size);
            if (stored.Written)
            {
                written++;
            }
            else
            {
                skipped++;
            }

            files.Add(new ManifestFile { Path = source.RelativePath, Size = size, Sha256 = sha256, Zsize = stored.Zsize });
        }

        var manifest = new ContentManifest
        {
            Schema = ContentManifest.CurrentSchema,
            Version = version.ToString(),
            CreatedAt = TruncateToSeconds(this.timeProvider.GetUtcNow()),
            ObjectBase = objectBase,
            Files = files,
            Protect = [.. protect.Patterns],
        };
        var signed = signer.Sign(JsonSerializer.Serialize(manifest, ContractJson.Options));
        ReleaseOutput.WriteNewText(manifestPath, signed);

        ContentDiff? diff = null;
        if (baseManifest is not null)
        {
            diff = Compare(baseManifest, manifest);
            ReleaseOutput.WriteNewText(
                unusedPath!,
                string.Concat(diff.UnusedObjects.Select(sha256 => sha256 + "\n")));
        }

        return new ContentPublishResult(manifestPath, manifest, written, skipped, diff, unusedPath);
    }

    /// <summary>比较两份版本文件。路径按忽略大小写匹配，与 <see cref="ContentManifest.FindFile"/> 一致。</summary>
    public static ContentDiff Compare(ContentManifest previous, ContentManifest current)
    {
        var previousByPath = new Dictionary<string, ManifestFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in previous.Files)
        {
            previousByPath.TryAdd(file.Path, file);
        }

        var currentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = 0;
        long download = 0;
        foreach (var file in current.Files)
        {
            currentPaths.Add(file.Path);
            if (!previousByPath.TryGetValue(file.Path, out var old)
                || !string.Equals(old.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                changed++;
                download += file.Zsize ?? file.Size;
            }
        }

        var removed = previousByPath.Keys.Count(path => !currentPaths.Contains(path));
        var currentObjects = current.Files.Select(file => file.Sha256.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var unused = previous.Files
            .Select(file => file.Sha256.ToLowerInvariant())
            .Where(sha256 => !currentObjects.Contains(sha256))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        return new ContentDiff(previous.Version, changed, download, removed, unused);
    }

    /// <summary>protect 模式非法属于命令行用法错误。</summary>
    private static ProtectMatcher CreateProtectMatcher(IReadOnlyList<string> patterns)
    {
        try
        {
            return new ProtectMatcher(patterns);
        }
        catch (ArgumentException exception)
        {
            throw new UsageException(exception.Message);
        }
    }

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);

    private static ContentManifest LoadBase(string path, Ed25519Signer signer, ReleaseVersion version)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ReleaseToolException($"无法读取上一版版本文件：{path}（{exception.Message}）", exception);
        }

        var parsed = SignedDocument.Parse<ContentManifest>(json, new Ed25519Verifier(signer.PublicKey));
        if (parsed.Status == SignedDocumentStatus.InvalidSignature)
        {
            throw new ReleaseToolException($"上一版版本文件的签名无效（或不是用这把私钥签的）：{path}");
        }

        if (!parsed.Succeeded)
        {
            throw new ReleaseToolException($"上一版版本文件内容不完整或格式不对：{path}");
        }

        var baseManifest = parsed.Value!;
        if (!ReleaseVersion.TryParse(baseManifest.Version, out var baseVersion) || baseVersion >= version)
        {
            throw new ReleaseToolException(
                $"新版本号 {version} 必须大于上一版的版本号 {baseManifest.Version}。");
        }

        return baseManifest;
    }
}
