using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Tests.Contracts;

public sealed class ProtectMatcherTests
{
    private static readonly ProtectMatcher Defaults = new(ProtectMatcher.DefaultPatterns);

    [Theory]
    [InlineData("Launcher.ini", true)]
    [InlineData("launcher.INI", true)]
    [InlineData("sub/Launcher.ini", true)]
    [InlineData("Launcher.ini.bak", false)]
    [InlineData("launcher/app-1.4.0/Dfo.Launcher.exe", true)]
    [InlineData("Launcher/current.json", true)]
    [InlineData("sub/launcher/x.dll", false)]
    [InlineData("launcherx/a", false)]
    [InlineData(".dnfupdate/installed.json", true)]
    [InlineData("screenshot/a/b.png", true)]
    [InlineData("user.ini.user", true)]
    [InlineData("ImagePacks2/deep.ini.user", true)]
    [InlineData("Script.pvf", false)]
    [InlineData("ImagePacks2/a.NPK", false)]
    public void DefaultPatterns(string path, bool expected)
    {
        Assert.Equal(expected, Defaults.IsProtected(path));
    }

    [Theory]
    [InlineData("launcher", true)]
    [InlineData("Screenshot", true)]
    [InlineData(".dnfupdate", true)]
    [InlineData("sub/launcher", false)]
    [InlineData("ImagePacks2", false)]
    public void DirectoriesCoveredByDoubleStarAreSkipped(string path, bool expected)
    {
        Assert.Equal(expected, Defaults.IsProtectedDirectory(path));
    }

    [Theory]
    [InlineData("**/cache/**", "cache/a", true)]
    [InlineData("**/cache/**", "a/b/cache/c/d", true)]
    [InlineData("**/cache/**", "cachex/a", false)]
    [InlineData("data/*.log", "data/a.log", true)]
    [InlineData("data/*.log", "data/sub/a.log", false)]
    [InlineData("data/?.txt", "data/a.txt", true)]
    [InlineData("data/?.txt", "data/ab.txt", false)]
    [InlineData("a+b(1).txt", "a+b(1).txt", true)]
    public void GlobSyntax(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, new ProtectMatcher([pattern]).IsProtected(path));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("/abs")]
    [InlineData("a\\b")]
    [InlineData("a//b")]
    [InlineData(" ")]
    public void InvalidPatternThrowsArgumentException(string pattern)
    {
        Assert.Throws<ArgumentException>(() => new ProtectMatcher([pattern]));
    }
}
