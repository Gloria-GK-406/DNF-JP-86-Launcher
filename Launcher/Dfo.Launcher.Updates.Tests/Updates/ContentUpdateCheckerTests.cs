using System.Net;
using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>AC-032、AC-002（未配置信任根）与签名：检查更新只比版本号，外加 <c>Script.pvf</c> 校验。</summary>
public sealed class ContentUpdateCheckerTests : IDisposable
{
    private static readonly byte[] Pvf = GameFixture.Bytes("pvf v1");
    private static readonly byte[] Exe = GameFixture.Bytes("dnf exe v1");
    private static readonly byte[] Npk = GameFixture.Bytes("npk v1");

    private readonly GameFixture game = new();

    public void Dispose() => this.game.Dispose();

    private static Dictionary<string, byte[]> V1Files() => new()
    {
        ["Script.pvf"] = Pvf,
        ["DNF.exe"] = Exe,
        ["ImagePacks2/a.NPK"] = Npk,
    };

    [Fact]
    public async Task SameVersionAndPvfIsUpToDateWithoutReadingOtherFiles()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFiles(V1Files());
        this.game.WriteInstalled(v1);
        // 一个受管文件被独占锁住、另一个被删掉：只要检查读了它们，结果就不会是 UpToDate。
        File.Delete(this.game.PathOf("ImagePacks2/a.NPK"));
        using var locked = new FileStream(this.game.PathOf("DNF.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.UpToDate, result.Status);
        Assert.True(result.AllowsGameStart);
        Assert.Null(result.Plan);
        Assert.Equal("1.0", result.Target!.Version);
        Assert.Equal("1.0", result.Installed!.Version);
    }

    [Fact]
    public async Task DifferentVersionDiffsListsAndKeepsProtectedOldPaths()
    {
        var v1Files = new Dictionary<string, byte[]>(V1Files())
        {
            ["removed/old.dat"] = GameFixture.Bytes("old"),
            ["config/user.cfg"] = GameFixture.Bytes("cfg"),
        };
        var v1 = this.game.Manifest("1.0", v1Files);
        this.game.WriteFiles(v1Files);
        this.game.WriteInstalled(v1);
        var changedNpk = GameFixture.Bytes("npk v2");
        var added = GameFixture.Bytes("new file");
        var v2 = this.game.Manifest(
            "1.1",
            new Dictionary<string, byte[]>
            {
                ["Script.pvf"] = Pvf,
                ["DNF.exe"] = Exe,
                ["ImagePacks2/A.npk"] = changedNpk,
                ["ImagePacks2/new.NPK"] = added,
            },
            protect: ["Launcher.ini", ".dnfupdate/**", "config/**"],
            zsizes: new Dictionary<string, long> { ["ImagePacks2/new.NPK"] = 3 });

        var result = await this.CheckAsync(v2);

        Assert.Equal(ContentCheckStatus.UpdateAvailable, result.Status);
        Assert.False(result.AllowsGameStart);
        var plan = result.Plan!;
        Assert.Equal("1.0", plan.InstalledVersion);
        Assert.Equal("1.1", plan.TargetVersion);
        Assert.Same(result.Target, plan.Target);
        Assert.Equal(v2, plan.Target.Json);
        Assert.False(plan.IsRepair);
        Assert.False(plan.PvfMismatch);
        Assert.Equal(["ImagePacks2/A.npk", "ImagePacks2/new.NPK"], plan.Downloads.Select(d => d.File.Path));
        Assert.Equal(["removed/old.dat"], plan.Deletes);

        var npk = plan.Downloads[0];
        Assert.Equal(plan.Target.Manifest.GetObjectUri(npk.File), npk.ObjectUri);
        Assert.Equal(changedNpk.LongLength, npk.DownloadBytes);
        Assert.Equal(3, plan.Downloads[1].DownloadBytes);
        Assert.Equal(changedNpk.LongLength + 3, plan.TotalDownloadBytes);
    }

    [Fact]
    public async Task ModifiedPvfWithSameVersionDownloadsOnlyPvf()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFiles(V1Files());
        this.game.WriteInstalled(v1);
        this.game.WriteFile("Script.pvf", GameFixture.Bytes("tampered pvf"));

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.UpdateAvailable, result.Status);
        Assert.False(result.AllowsGameStart);
        var download = Assert.Single(result.Plan!.Downloads);
        Assert.Equal("Script.pvf", download.File.Path);
        Assert.Equal(GameFixture.Sha256(Pvf), download.File.Sha256);
        Assert.Empty(result.Plan.Deletes);
        Assert.True(result.Plan.PvfMismatch);
    }

    [Fact]
    public async Task MissingPvfWithSameVersionIsMismatch()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteInstalled(v1);

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("Script.pvf", Assert.Single(result.Plan!.Downloads).File.Path);
        Assert.True(result.Plan.PvfMismatch);
    }

    [Fact]
    public async Task ChangedPvfAcrossVersionsIsListedOnce()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFiles(V1Files());
        this.game.WriteInstalled(v1);
        var v2Files = new Dictionary<string, byte[]>(V1Files()) { ["Script.pvf"] = GameFixture.Bytes("pvf v2") };

        var result = await this.CheckAsync(this.game.Manifest("1.1", v2Files));

        Assert.Equal("Script.pvf", Assert.Single(result.Plan!.Downloads).File.Path);
        Assert.True(result.Plan.PvfMismatch);
    }

    [Fact]
    public async Task ManifestWithoutPvfSkipsPvfCheck()
    {
        var files = new Dictionary<string, byte[]> { ["DNF.exe"] = Exe };
        var v1 = this.game.Manifest("1.0", files);
        this.game.WriteInstalled(v1);

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.UpToDate, result.Status);
    }

    [Fact]
    public async Task MissingInstalledJsonNeedsRepair()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFiles(V1Files());

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.NeedsRepair, result.Status);
        Assert.Equal(RepairReason.MissingInstalled, result.RepairReason);
        Assert.Equal("没有找到版本信息", result.Message);
        Assert.False(result.AllowsGameStart);
        Assert.Equal(v1, result.Target!.Json);
        Assert.Null(result.Installed);
        Assert.Null(result.Plan);
    }

    [Fact]
    public async Task CorruptInstalledJsonNeedsRepair()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFile(".dnfupdate/installed.json", GameFixture.Bytes("{ not json"));

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.NeedsRepair, result.Status);
        Assert.Equal(RepairReason.CorruptInstalled, result.RepairReason);
    }

    [Fact]
    public async Task DirectoryWithoutGameFilesIsNotGameDirectory()
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFile("readme.txt", GameFixture.Bytes("not a client"));

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.NotGameDirectory, result.Status);
        Assert.Null(result.Target);
        Assert.False(result.AllowsGameStart);
    }

    [Theory]
    [InlineData("DNF.exe")]
    [InlineData("Script.pvf")]
    public async Task EitherGameFileMakesItAGameDirectory(string file)
    {
        var v1 = this.game.Manifest("1.0", V1Files());
        this.game.WriteFile(file, GameFixture.Bytes("x"));

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.NeedsRepair, result.Status);
        Assert.Equal(RepairReason.MissingInstalled, result.RepairReason);
    }

    [Fact]
    public async Task UntrustedSignatureIsInvalidManifest()
    {
        var other = Ed25519KeyPair.Generate();
        var forged = new Ed25519Signer(other.PrivateKey).Sign(GameFixture.ManifestNode("9.9", V1Files()).ToJsonString());
        this.game.WriteFiles(V1Files());
        this.game.WriteInstalled(this.game.Manifest("1.0", V1Files()));
        var before = this.game.Snapshot();

        var result = await this.CheckAsync(forged);

        Assert.Equal(ContentCheckStatus.InvalidManifest, result.Status);
        Assert.Equal(ContentCheckResult.InvalidSignatureCode, result.ErrorCode);
        Assert.Equal(ContentCheckResult.InvalidSignatureMessage, result.Message);
        Assert.Null(result.Target);
        Assert.Equal(before, this.game.Snapshot());
    }

    [Fact]
    public async Task TamperedSignedFieldIsInvalidManifest()
    {
        var signed = this.game.Manifest("1.0", V1Files());

        var result = await this.CheckAsync(signed.Replace("\"1.0\"", "\"1.1\"", StringComparison.Ordinal));

        Assert.Equal(ContentCheckStatus.InvalidManifest, result.Status);
        Assert.Equal(ContentCheckResult.InvalidSignatureCode, result.ErrorCode);
    }

    [Fact]
    public async Task TrustNotConfiguredRefusesWithoutAnyRequestOrFileAccess()
    {
        var handler = StubGatewayHandler.ServingContent(this.game.Manifest("1.0", V1Files()));
        using var client = handler.CreateClient();
        var before = this.game.Snapshot();

        var result = await new ContentUpdateChecker(client, UpdateTrust.NotConfigured)
            .CheckAsync(this.game.GameDirectory, CancellationToken.None);

        Assert.Equal(ContentCheckStatus.TrustNotConfigured, result.Status);
        Assert.False(result.AllowsGameStart);
        Assert.Empty(handler.Requests);
        Assert.Equal(before, this.game.Snapshot());
    }

    [Fact]
    public async Task NoVersionIsNoRemoteVersion()
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.NoVersion());
        using var client = handler.CreateClient();

        var result = await new ContentUpdateChecker(client, this.game.Trust).CheckAsync(this.game.GameDirectory, CancellationToken.None);

        Assert.Equal(ContentCheckStatus.NoRemoteVersion, result.Status);
        Assert.Equal("no_version", result.ErrorCode);
        Assert.False(result.AllowsGameStart);
    }

    [Fact]
    public async Task GatewayFailureIsGatewayError()
    {
        var handler = new StubGatewayHandler(_ => throw new HttpRequestException("down"));
        using var client = handler.CreateClient();

        var result = await new ContentUpdateChecker(client, this.game.Trust).CheckAsync(this.game.GameDirectory, CancellationToken.None);

        Assert.Equal(ContentCheckStatus.GatewayError, result.Status);
        Assert.Equal("network_error", result.ErrorCode);
        Assert.Equal("无法连接服务器，请检查网络后重试。", result.Message);
    }

    [Fact]
    public async Task ServerErrorIsGatewayError()
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(HttpStatusCode.InternalServerError, "<html/>", "text/html"));
        using var client = handler.CreateClient();

        var result = await new ContentUpdateChecker(client, this.game.Trust).CheckAsync(this.game.GameDirectory, CancellationToken.None);

        Assert.Equal(ContentCheckStatus.GatewayError, result.Status);
        Assert.Equal("request_failed", result.ErrorCode);
    }

    private async Task<ContentCheckResult> CheckAsync(string remoteManifest)
    {
        var handler = StubGatewayHandler.ServingContent(remoteManifest);
        using var client = handler.CreateClient();
        var result = await new ContentUpdateChecker(client, this.game.Trust).CheckAsync(this.game.GameDirectory, CancellationToken.None);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/root/api/launcher/v2/content", request.PathAndQuery);
        return result;
    }
}
