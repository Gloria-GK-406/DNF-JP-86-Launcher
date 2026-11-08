using System.Text;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Updates.SelfUpdate;
using Dfo.Launcher.Updates.Tests.Mocks;

namespace Dfo.Launcher.Updates.Tests.SelfUpdate;

public sealed class CurrentPointerTests
{
    [Fact]
    public void WriteThenReadRoundTripsWithExpectedShape()
    {
        using var directory = new TempDirectory("dfo-pointer-tests");
        var path = directory.PathOf("launcher/current.json");
        var pointer = new CurrentPointer("1.4.0", "1.3.0", false, 1);

        CurrentPointer.Write(path, pointer);

        Assert.Equal(
            "{\n  \"current\": \"1.4.0\",\n  \"previous\": \"1.3.0\",\n  \"confirmed\": false,\n  \"attempts\": 1\n}\n",
            File.ReadAllText(path));
        Assert.Equal(new CurrentPointerReadResult(CurrentPointerStatus.Valid, pointer), CurrentPointer.Read(path));

        CurrentPointer.Write(path, new CurrentPointer("1.4.0", null, true, 0));
        Assert.Equal(new CurrentPointer("1.4.0", null, true, 0), CurrentPointer.Read(path).Pointer);
        Assert.Contains("\"previous\": null", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal(["current.json"], Directory.EnumerateFiles(directory.PathOf("launcher")).Select(Path.GetFileName));
    }

    [Fact]
    public void DesignDocumentShapeAndExtrasAreAccepted()
    {
        // 设计稿第 5.2 节的形状没有 attempts；带 BOM、多余字段、previous 缺省都接受。
        Assert.Equal(
            new CurrentPointer("1.4.0", "1.3.0", true, 0),
            CurrentPointer.Parse("""{ "current": "1.4.0", "previous": "1.3.0", "confirmed": true }"""u8));
        Assert.Equal(
            new CurrentPointer("1.4.0", null, false, 0),
            CurrentPointer.Parse([.. new byte[] { 0xEF, 0xBB, 0xBF }, .. """{"current":"1.4.0","confirmed":false,"extra":{"a":[1,2]}}"""u8]));
    }

    public static TheoryData<string> CorruptContents => new()
    {
        string.Empty,
        " ",
        "{",
        "null",
        "[]",
        "\"1.0.0\"",
        """{"current":"1.0.0"}""",
        """{"confirmed":true}""",
        """{"current":null,"confirmed":true}""",
        """{"current":1,"confirmed":true}""",
        """{"current":"../evil","confirmed":true}""",
        """{"current":"1.0.0\\..\\x","confirmed":true}""",
        """{"current":"","confirmed":true}""",
        """{"current":"01.0","confirmed":true}""",
        """{"current":"1.0.0","confirmed":"true"}""",
        """{"current":"1.0.0","confirmed":true,"attempts":-1}""",
        """{"current":"1.0.0","confirmed":true,"attempts":1.5}""",
        """{"current":"1.0.0","confirmed":true,"attempts":"1"}""",
        """{"current":"1.0.0","confirmed":true,"previous":"x"}""",
        """{"current":"1.0.0","confirmed":true,"previous":7}""",
        """{"current":"1.0.0","current":"2.0.0","confirmed":true}""",
        """{"current":"1.0.0","confirmed":true}{}""",
        """{"current":"1.0.0","confirmed":true} x""",
        """{"current":"1.0.0",,"confirmed":true}""",
        """{"Current":"1.0.0","confirmed":true}""",
    };

    [Theory]
    [MemberData(nameof(CorruptContents))]
    public void CorruptContentIsReportedAsCorrupt(string content)
    {
        using var directory = new TempDirectory("dfo-pointer-tests");
        var path = directory.WriteFile("current.json", Encoding.UTF8.GetBytes(content));

        Assert.Equal(new CurrentPointerReadResult(CurrentPointerStatus.Corrupt, null), CurrentPointer.Read(path));
    }

    [Fact]
    public void MissingFileAndDirectoryAreMissing()
    {
        using var directory = new TempDirectory("dfo-pointer-tests");

        Assert.Equal(CurrentPointerStatus.Missing, CurrentPointer.Read(directory.PathOf("current.json")).Status);
        Assert.Equal(CurrentPointerStatus.Missing, CurrentPointer.Read(directory.PathOf("launcher/current.json")).Status);
    }

    [Fact]
    public void OversizedFileIsCorrupt()
    {
        using var directory = new TempDirectory("dfo-pointer-tests");
        var padding = new string(' ', CurrentPointer.MaxFileBytes);
        var path = directory.WriteFile("current.json", Encoding.UTF8.GetBytes("""{"current":"1.0.0","confirmed":true}""" + padding));

        Assert.Equal(CurrentPointerStatus.Corrupt, CurrentPointer.Read(path).Status);
    }

    [Fact]
    public void FailedWriteLeavesOldContentAndNoTemporaryFile()
    {
        using var directory = new TempDirectory("dfo-pointer-tests");
        var path = directory.PathOf("current.json");
        CurrentPointer.Write(path, new CurrentPointer("1.0.0", null, true, 0));
        var before = File.ReadAllBytes(path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // 覆盖被占用的文件：Windows 报拒绝访问或共享冲突，调用方两种都按 IO 失败处理。
            var exception = Assert.ThrowsAny<Exception>(() => CurrentPointer.Write(path, new CurrentPointer("2.0.0", "1.0.0", false, 0)));
            Assert.True(exception is IOException or UnauthorizedAccessException, exception.GetType().FullName);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(["current.json"], Directory.EnumerateFiles(directory.Path).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("../x", null, 0)]
    [InlineData("1.0.0", "..", 0)]
    [InlineData("1.0.0", null, -1)]
    public void InvalidPointerIsNotWritten(string current, string? previous, int attempts)
    {
        using var directory = new TempDirectory("dfo-pointer-tests");
        var path = directory.PathOf("current.json");

        Assert.Throws<ArgumentException>(() => CurrentPointer.Write(path, new CurrentPointer(current, previous, true, attempts)));
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    [Theory]
    [InlineData("current.json.0123456789abcdef0123456789abcdef.tmp", true)]
    [InlineData("current.json.tmp", false)]
    [InlineData("current.json", false)]
    [InlineData("other.json.0123456789abcdef0123456789abcdef.tmp", false)]
    public void TemporaryFileNamesAreRecognised(string name, bool expected) =>
        Assert.Equal(expected, CurrentPointer.IsTemporaryFileName(name));

    public static TheoryData<string> VersionTexts => new()
    {
        "0", "1", "1.0", "1.0.0", "1.2.3.4", "1.10.0", "2147483647.0", "10.0.14",
        string.Empty, ".", "1.", ".1", "1..0", "01.0", "1.00", "1.0.0.0.0", "a", "-1", "1.0-beta", "2147483648", " 1.0", "1.0 ", "1/0",
    };

    /// <summary>引导器不能引用 Contracts，版本号规则是单独实现的：必须与 <see cref="ReleaseVersion"/> 完全一致。</summary>
    [Theory]
    [MemberData(nameof(VersionTexts))]
    public void LauncherVersionAgreesWithReleaseVersion(string text) =>
        Assert.Equal(ReleaseVersion.TryParse(text, out _), LauncherVersion.IsValid(text));

    [Theory]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("1.4", "1.4.0", 0)]
    [InlineData("1.4.0.1", "1.4", 1)]
    [InlineData("0.9.9", "1.0", -1)]
    public void LauncherVersionComparesLikeReleaseVersion(string left, string right, int expected)
    {
        Assert.Equal(expected, Math.Sign(LauncherVersion.Compare(left, right)));
        Assert.Equal(expected, Math.Sign(ReleaseVersion.Parse(left).CompareTo(ReleaseVersion.Parse(right))));
        Assert.Equal(expected == 0, LauncherVersion.AreEqual(left, right));
    }

    [Theory]
    [InlineData("app-1.0.0", true, "1.0.0")]
    [InlineData("APP-1.2", true, "1.2")]
    [InlineData("app-1.0.0.tmp", false, "")]
    [InlineData("app-", false, "")]
    [InlineData("app-x", false, "")]
    [InlineData("staging", false, "")]
    [InlineData(null, false, "")]
    public void AppDirectoryNamesAreParsed(string? name, bool expected, string version)
    {
        Assert.Equal(expected, LauncherLayout.TryGetVersionFromAppDirectoryName(name, out var parsed));
        Assert.Equal(version, parsed);
    }

    [Fact]
    public void LayoutRejectsVersionsThatWouldEscapeTheLauncherDirectory()
    {
        Assert.Throws<ArgumentException>(() => LauncherLayout.GetAppDirectory("C:\\Game", "../x"));
        Assert.Throws<ArgumentException>(() => LauncherLayout.GetLauncherExePath("C:\\Game", "1.0\\..\\.."));
        Assert.False(LauncherLayout.HasLauncherExe("C:\\Game", "../x"));
        Assert.Equal(
            Path.Combine("C:\\Game", "launcher", "app-1.2.3", "Dfo.Launcher.exe"),
            LauncherLayout.GetLauncherExePath("C:\\Game", "1.2.3"));
    }
}
