using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.ReleaseTool;

/// <summary><c>launcher</c> 命令的输入。</summary>
/// <param name="Source">启动器发布目录，或已打好的 zip。</param>
/// <param name="UrlBase">CDN 根地址；安装包地址为 <c>&lt;UrlBase&gt;/launcher/&lt;文件名&gt;</c>。</param>
public sealed record LauncherPublishOptions(
    string Source,
    string Version,
    string KeyPath,
    string Output,
    string UrlBase);

public sealed record LauncherPublishResult(string PackagePath, string ManifestPath, LauncherManifest Manifest);

/// <summary>启动器发布（RQ-021）：产出安装包 zip 与签名的启动器配置。</summary>
public static class LauncherPublisher
{
    public static string GetPackageFileName(string version) => $"Dfo.Launcher-{version}-win-x64.zip";

    public static string GetManifestPath(string output, string version) =>
        Path.Combine(output, "manifests", $"launcher-{version}.json");

    public static LauncherPublishResult Publish(LauncherPublishOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var version = ReleaseOutput.ParseVersion(options.Version).ToString();
        var urlBase = ReleaseOutput.ParseBaseUrl(options.UrlBase, "url-base", ContentManifestRules.IsAllowedPackageUrl);
        var fileName = GetPackageFileName(version);

        // 拼好的安装包地址在写出任何产物前再按同一规则查一次：网关与启动器校验的是它，而不是 --url-base。
        var url = $"{urlBase}/launcher/{fileName}";
        if (!ContentManifestRules.IsAllowedPackageUrl(url))
        {
            throw new UsageException($"由 --url-base 拼出的安装包地址不合法：{url}");
        }

        var signer = ReleaseOutput.LoadSigner(options.KeyPath);
        var packagePath = Path.Combine(options.Output, "launcher", fileName);
        var manifestPath = GetManifestPath(options.Output, version);
        ReleaseOutput.EnsureAbsent(packagePath);
        ReleaseOutput.EnsureAbsent(manifestPath);

        if (Directory.Exists(options.Source))
        {
            PathGuard.EnsureOutputOutsideSource(options.Source, options.Output);
            var files = SourceScanner.Scan(options.Source);
            if (files.Count == 0)
            {
                throw new ReleaseToolException($"启动器发布目录为空：{options.Source}");
            }

            ReleaseOutput.WriteViaTemp(packagePath, temp => Pack(files, temp));
        }
        else if (File.Exists(options.Source)
            && string.Equals(Path.GetExtension(options.Source), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            EnsureReadableZip(options.Source);
            ReleaseOutput.WriteViaTemp(packagePath, temp => File.Copy(options.Source, temp));
        }
        else
        {
            throw new ReleaseToolException($"--source 必须是启动器发布目录或 .zip 文件：{options.Source}");
        }

        string sha256;
        long size;
        using (var stream = File.OpenRead(packagePath))
        {
            size = stream.Length;
            sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        var manifest = new LauncherManifest
        {
            Version = version,
            Url = url,
            Sha256 = sha256,
            Size = size,
        };
        ReleaseOutput.WriteNewText(manifestPath, signer.Sign(JsonSerializer.Serialize(manifest, ContractJson.Options)));
        return new LauncherPublishResult(packagePath, manifestPath, manifest);
    }

    private static void Pack(IReadOnlyList<SourceFile> files, string zipPath)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in files)
        {
            archive.CreateEntryFromFile(file.FullPath, file.RelativePath, CompressionLevel.Optimal);
        }
    }

    private static void EnsureReadableZip(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.Entries.Count == 0)
            {
                throw new ReleaseToolException($"启动器安装包是空的 zip：{path}");
            }
        }
        catch (InvalidDataException exception)
        {
            throw new ReleaseToolException($"启动器安装包不是合法的 zip：{path}", exception);
        }
    }
}
