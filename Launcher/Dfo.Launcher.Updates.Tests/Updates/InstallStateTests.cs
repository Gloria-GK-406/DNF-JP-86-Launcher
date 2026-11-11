using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Updates.Tests.Updates;

public sealed class InstallStateTests : IDisposable
{
    private readonly GameFixture game = new();

    public void Dispose() => this.game.Dispose();

    private string V1 => this.game.Manifest("1.0", new Dictionary<string, byte[]> { ["DNF.exe"] = GameFixture.Bytes("exe") });

    private string V2 => this.game.Manifest("1.1", new Dictionary<string, byte[]> { ["DNF.exe"] = GameFixture.Bytes("exe 2") });

    [Fact]
    public void MissingFileIsMissing()
    {
        Assert.Null(InstallState.Read(this.game.GameDirectory));
    }

    [Fact]
    public void WriteStoresRawTextAndReadParsesWithoutVerifying()
    {
        // 不验签：签名被破坏的原文照样读出（第 6.1 节：信任本地）。
        var json = this.V1.Replace("\"signature\"", "\"signature_\"", StringComparison.Ordinal);

        InstallState.Write(this.game.GameDirectory, json);

        Assert.Equal(this.game.PathOf(".dnfupdate/installed.json"), InstallState.GetPath(this.game.GameDirectory));
        Assert.Equal(json, File.ReadAllText(InstallState.GetPath(this.game.GameDirectory)));
        var installed = InstallState.Read(this.game.GameDirectory);
        Assert.Equal("1.0", installed!.Version);
        Assert.Equal(json, installed.Json);
        Assert.Equal("DNF.exe", Assert.Single(installed.Manifest.Files).Path);
    }

    [Fact]
    public void WriteReplacesExistingAndLeavesNoTemporaryFiles()
    {
        InstallState.Write(this.game.GameDirectory, this.V1);

        InstallState.Write(this.game.GameDirectory, this.V2);

        Assert.Equal("1.1", InstallState.Read(this.game.GameDirectory)!.Version);
        Assert.Equal(
            [InstallState.FileName],
            Directory.GetFiles(InstallState.GetDirectory(this.game.GameDirectory)).Select(Path.GetFileName));
    }

    [Fact]
    public void FailedWriteKeepsOldContentAndCleansUp()
    {
        InstallState.Write(this.game.GameDirectory, this.V1);
        var path = InstallState.GetPath(this.game.GameDirectory);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<Exception>(() => InstallState.Write(this.game.GameDirectory, this.V2));
        }

        Assert.Equal(this.V1, File.ReadAllText(path));
        Assert.Equal([InstallState.FileName], Directory.GetFiles(InstallState.GetDirectory(this.game.GameDirectory)).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"schema":1,"version":"1.0"}""")]
    [InlineData("""{"schema":1,"version":"v1","createdAt":"2026-11-09T00:00:00Z","objectBase":"https://x/","files":[]}""")]
    [InlineData("""{"schema":1,"version":"1.0","createdAt":"2026-11-09T00:00:00Z","objectBase":"https://x/","files":[null]}""")]
    public void CorruptFileIsMissing(string content)
    {
        this.game.WriteFile(".dnfupdate/installed.json", GameFixture.Bytes(content));

        Assert.Null(InstallState.Read(this.game.GameDirectory));
    }
}
