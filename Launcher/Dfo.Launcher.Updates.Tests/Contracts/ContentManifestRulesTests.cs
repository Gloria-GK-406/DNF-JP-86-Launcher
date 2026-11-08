using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Tests.Contracts;

/// <summary>网关与启动器共用的版本文件结构规则（RQ-036）。</summary>
public sealed class ContentManifestRulesTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData("Script.pvf")]
    [InlineData("ImagePacks2/sub/sprite.NPK")]
    [InlineData("中文/说明.txt")]
    [InlineData(".hidden/file")]
    [InlineData("a b/c d.txt")]
    [InlineData("a~b.txt")]
    [InlineData("console.dat")]
    public void SafePathsAreAccepted(string path) => Assert.True(ContentManifestRules.IsSafeRelativePath(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/abs.dat")]
    [InlineData("a/")]
    [InlineData("a//b")]
    [InlineData(".")]
    [InlineData("a/./b")]
    [InlineData("..")]
    [InlineData("a/../b")]
    [InlineData("a\\b")]
    [InlineData("C:/a")]
    [InlineData("C:a")]
    [InlineData("a.dat:stream")]
    [InlineData("a*.dat")]
    [InlineData("a?.dat")]
    [InlineData("a\".dat")]
    [InlineData("a<b>.dat")]
    [InlineData("a|b")]
    [InlineData("a\tb")]
    [InlineData("a\u0000b")]
    [InlineData("Launcher.ini.")]
    [InlineData("dir./a")]
    [InlineData("a.dat ")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("sub/COM1.dat")]
    [InlineData("LAUNCH~1.INI")]
    [InlineData("DNFUPD~1/installed.json")]
    public void UnsafePathsAreRejected(string? path) => Assert.False(ContentManifestRules.IsSafeRelativePath(path));

    [Theory]
    [InlineData("https://cdn.example.com/objects/", true)]
    [InlineData("https://cdn.example.com", true)]
    [InlineData("http://127.0.0.1:5000/objects/", true)]
    [InlineData("http://localhost/objects/", true)]
    [InlineData("http://[::1]:8080/objects/", true)]
    [InlineData("http://cdn.example.com/objects/", false)]
    [InlineData("http://10.0.0.12/objects/", false)]
    [InlineData("ftp://cdn.example.com/objects/", false)]
    [InlineData("https://cdn.example.com/objects/?sig=1", false)]
    [InlineData("https://cdn.example.com/objects/#x", false)]
    [InlineData("https://user:pass@cdn.example.com/objects/", false)]
    [InlineData("/objects/", false)]
    [InlineData("", false)]
    public void ObjectBaseRule(string objectBase, bool expected) =>
        Assert.Equal(expected, ContentManifestRules.IsAllowedObjectBase(objectBase));

    /// <summary>B-1：启动器安装包地址与 <c>objectBase</c> 同一条规则（网关、发布工具、启动器三处共用）。</summary>
    [Theory]
    [InlineData("https://cdn.example.com/launcher/Dfo.Launcher-1.0.0-win-x64.zip", true)]
    [InlineData("http://127.0.0.1:18081/launcher/x.zip", true)]
    [InlineData("http://localhost/launcher/x.zip", true)]
    [InlineData("http://[::1]:8080/launcher/x.zip", true)]
    [InlineData("http://cdn.example.com/launcher/x.zip", false)]
    [InlineData("http://10.0.0.12/launcher/x.zip", false)]
    [InlineData("ftp://cdn.example.com/launcher/x.zip", false)]
    [InlineData("https://cdn.example.com/launcher/x.zip?sig=1", false)]
    [InlineData("https://cdn.example.com/launcher/x.zip#x", false)]
    [InlineData("https://user:pass@cdn.example.com/launcher/x.zip", false)]
    [InlineData("/launcher/x.zip", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void PackageUrlRule(string? url, bool expected)
    {
        Assert.Equal(expected, ContentManifestRules.IsAllowedPackageUrl(url));
        Assert.Equal(ContentManifestRules.IsAllowedObjectBase(url), ContentManifestRules.IsAllowedPackageUrl(url));
    }

    [Fact]
    public void ValidManifestHasNoErrors()
    {
        Assert.Empty(ContentManifestRules.Validate(Manifest()));
    }

    [Fact]
    public void EachViolationIsReported()
    {
        var manifest = Manifest() with
        {
            Schema = 2,
            Version = "v1",
            ObjectBase = "http://cdn.example.com/",
            Protect = ["Launcher.ini", "../x"],
            Files =
            [
                File("a.dat") with { Sha256 = "xyz" },
                File("A.DAT"),
                File("b.dat") with { Size = -1 },
                File("c.dat") with { Zsize = 0 },
                null!,
            ],
        };

        var errors = ContentManifestRules.Validate(manifest);

        Assert.Equal(9, errors.Count);
    }

    [Fact]
    public void ProtectedPathIsRejected()
    {
        var manifest = Manifest() with { Files = [File("Script.pvf"), File("screenshot/a.png")] };

        var error = Assert.Single(ContentManifestRules.Validate(manifest));

        Assert.Contains("protect", error, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyFilesIsRejected()
    {
        Assert.Single(ContentManifestRules.Validate(Manifest() with { Files = [] }));
    }

    private static ContentManifest Manifest() => new()
    {
        Schema = 1,
        Version = "1.0",
        CreatedAt = DateTimeOffset.UnixEpoch,
        ObjectBase = "https://cdn.example.com/objects/",
        Files = [File("Script.pvf"), File("ImagePacks2/a.NPK") with { Zsize = 5 }],
        Protect = ProtectMatcher.DefaultPatterns,
    };

    private static ManifestFile File(string path) => new() { Path = path, Size = 10, Sha256 = Sha };

    [Theory]
    [InlineData(".dnfupdate/installed.json")]
    [InlineData(".DNFUPDATE/staging/x")]
    [InlineData("launcher/app-1.0.0/Dfo.Launcher.exe")]
    [InlineData("Launcher/current.json")]
    [InlineData("DfoLauncher.exe")]
    [InlineData("Launcher.ini")]
    [InlineData("launcher.INI")]
    [InlineData("Launcher.settings.json")]
    [InlineData("LAUNCHER.SETTINGS.JSON")]
    [InlineData("Launcher.preferences.json")]
    [InlineData("launcher.Preferences.Json")]
    [InlineData("COM¹")]
    [InlineData("data/LPT³.txt")]
    [InlineData("CONIN$")]
    public void LauncherAreaAndExtraDeviceNamesAreRejected(string path) =>
        Assert.False(ContentManifestRules.IsSafeRelativePath(path));

    [Theory]
    [InlineData("launcher.dat")]
    [InlineData("ImagePacks2/launcher/x.NPK")]
    [InlineData("sub/DfoLauncher.exe")]
    [InlineData("sub/Launcher.ini")]
    [InlineData("config/Launcher.settings.json")]
    [InlineData("data/Launcher.preferences.json")]
    [InlineData("Launcher.ini.bak")]
    [InlineData("Launcher.settings.json.bak")]
    [InlineData("Launcher.preferences.json.old")]
    [InlineData("Launcher.settings.jsonx")]
    public void SimilarButNotReservedPathsAreAllowed(string path) =>
        Assert.True(ContentManifestRules.IsSafeRelativePath(path));

    [Theory]
    [InlineData(".dnfupdate/installed.json", true)]
    [InlineData("Launcher.ini", true)]
    [InlineData("LAUNCHER.SETTINGS.JSON", true)]
    [InlineData("Launcher.preferences.json", true)]
    [InlineData("sub/Launcher.preferences.json", false)]
    [InlineData("Launcher.preferences.json.bak", false)]
    public void LauncherReservedIsCaseInsensitiveAndOnlyAtTheRoot(string path, bool expected) =>
        Assert.Equal(expected, ContentManifestRules.IsLauncherReserved(path));

    [Theory]
    [InlineData("Launcher.settings.json")]
    [InlineData("launcher.preferences.json")]
    [InlineData("LAUNCHER.INI")]
    public void ManifestListingLauncherLocalFilesIsRejected(string path)
    {
        // protect 不包含它们也一样拒绝：不依赖签名版本文件里的 protect。
        var manifest = Manifest() with { Files = [File("Script.pvf"), File(path)], Protect = [] };

        var error = Assert.Single(ContentManifestRules.Validate(manifest));

        Assert.Contains(path, error, StringComparison.Ordinal);
        Assert.Contains("启动器", error, StringComparison.Ordinal);
    }
}
