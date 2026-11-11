using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Dfo.ReleaseTool;
using Microsoft.AspNetCore.Http;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>
/// AC-014：版本的预检与添加。用发布工具的核心类在临时目录生成真实的对象、版本文件与安装包，
/// 由 mock CDN 提供下载；网关配置同一把密钥的公钥。
/// </summary>
public sealed class AdminVersionApiTests : IAsyncLifetime
{
    private static readonly byte[] PvfV1 = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("pvf-v1 ", 4000)));
    private static readonly byte[] PvfV2 = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("pvf-v2 ", 4000)));
    private static readonly byte[] Npk = Encoding.UTF8.GetBytes("npk-shared");
    private static readonly byte[] Ogg = Encoding.UTF8.GetBytes("ogg-only-in-v1");
    private static readonly byte[] NewFile = Encoding.UTF8.GetBytes("new-in-v2");

    private ReleaseWorkspace workspace = null!;
    private GatewayTestHost host = null!;

    private HttpClient Client => this.host.Client;

    public async Task InitializeAsync()
    {
        this.workspace = await ReleaseWorkspace.CreateAsync();
        this.host = await GatewayTestHost.StartAsync(new GatewayTestHostOptions { SigningPublicKey = this.workspace.PublicKey });
        await this.host.LoginAsync();
    }

    public async Task DisposeAsync()
    {
        await this.host.DisposeAsync();
        await this.workspace.DisposeAsync();
    }

    [Fact]
    public async Task ValidContentVersionPreviewsAndBecomesEffective()
    {
        var v1 = this.PublishV1();
        var manifest = await File.ReadAllTextAsync(v1.ManifestPath);

        var preview = await this.PostAsync("versions/content/preview", new { manifest });

        Assert.Equal(HttpStatusCode.OK, preview.Status);
        Assert.True((bool)preview.Body["valid"]!, preview.Body.ToJsonString());
        Assert.Empty(preview.Body["errors"]!.AsArray());
        Assert.Equal("1.0.0", (string)preview.Body["version"]!);
        Assert.Equal(3, (int)preview.Body["fileCount"]!);
        Assert.Equal(PvfV1.Length + Npk.Length + Ogg.Length, (long)preview.Body["totalSize"]!);
        Assert.Equal(Sha(PvfV1), (string)preview.Body["pvfSha256"]!);
        Assert.Null(preview.Body["baseVersion"]);
        Assert.Equal(3, (int)preview.Body["changedFiles"]!);
        Assert.Empty(preview.Body["unusedObjects"]!.AsArray());
        Assert.False((bool)preview.Body["maintenance"]!);
        var checks = preview.Body["spotChecks"]!.AsArray();
        Assert.Equal(3, checks.Count);
        Assert.Equal("Script.pvf", (string)checks[0]!["path"]!);
        Assert.All(checks, check => Assert.True((bool)check!["ok"]!));
        Assert.Null(this.host.Get<ContentVersionService>().GetEffective());

        var added = await this.PostAsync("versions/content", new { manifest, notes = "【新增】\n\n第一版" });

        Assert.Equal(HttpStatusCode.Created, added.Status);
        Assert.Equal(AdminApiWarning, (string)added.Body["warning"]!);
        Assert.Equal("1.0.0", (string)added.Body["version"]!["version"]!);
        Assert.Equal("【新增】\n\n第一版", (string)added.Body["version"]!["notes"]!);
        var effective = this.host.Get<ContentVersionService>().GetEffective()!;
        Assert.Equal(manifest, effective.ManifestJson);
        Assert.Equal(manifest, await this.Client.GetStringAsync(GatewayRoutes.Content));
        Assert.Equal(Sha(PvfV1), effective.PvfSha256);
        Assert.Equal(AuditActions.ContentAdd, this.host.Get<AuditService>().List().Items[0].Action);
    }

    [Fact]
    public async Task SecondVersionReportsDiffAndUnusedObjectsLikeTheReleaseTool()
    {
        var v1 = this.PublishV1();
        Assert.Equal(HttpStatusCode.Created, (await this.PostAsync("versions/content", new { manifest = await File.ReadAllTextAsync(v1.ManifestPath), notes = "v1" })).Status);
        var v2 = this.workspace.PublishContent(
            "1.1.0",
            new Dictionary<string, byte[]>
            {
                ["Script.pvf"] = PvfV2,
                ["ImagePacks2/a.NPK"] = Npk,
                ["sound/new.ogg"] = NewFile,
            },
            v1.ManifestPath);
        await this.host.Get<MaintenanceService>().SetAsync(true);
        var manifest = await File.ReadAllTextAsync(v2.ManifestPath);

        var preview = await this.PostAsync("versions/content/preview", new { manifest });

        Assert.True((bool)preview.Body["valid"]!, preview.Body.ToJsonString());
        var diff = v2.Diff!;
        Assert.Equal("1.0.0", (string)preview.Body["baseVersion"]!);
        Assert.Equal(diff.ChangedFiles, (int)preview.Body["changedFiles"]!);
        Assert.Equal(2, diff.ChangedFiles);
        Assert.Equal(diff.DownloadBytes, (long)preview.Body["downloadBytes"]!);
        Assert.Equal(diff.RemovedFiles, (int)preview.Body["removedFiles"]!);
        Assert.Equal(diff.UnusedObjects, preview.Body["unusedObjects"]!.AsArray().Select(node => (string)node!));
        Assert.Equal(new[] { Sha(PvfV1), Sha(Ogg) }.Order(StringComparer.Ordinal), diff.UnusedObjects);
        var v1Files = v1.Manifest.Files.Where(file => diff.UnusedObjects.Contains(file.Sha256));
        Assert.Equal(v1Files.Sum(file => file.Zsize ?? file.Size), (long)preview.Body["unusedBytes"]!);
        Assert.True((bool)preview.Body["maintenance"]!);

        // 抽查：Script.pvf 优先，其次是新对象。
        var checkedPaths = preview.Body["spotChecks"]!.AsArray().Select(check => (string)check!["path"]!).ToList();
        Assert.Equal(["Script.pvf", "sound/new.ogg", "ImagePacks2/a.NPK"], checkedPaths);

        var added = await this.PostAsync("versions/content", new { manifest, notes = "v2" });

        Assert.Equal(HttpStatusCode.Created, added.Status);
        Assert.Null(added.Body["warning"]);
        Assert.Equal(diff.UnusedObjects, added.Body["preview"]!["unusedObjects"]!.AsArray().Select(node => (string)node!));
        Assert.Equal("1.1.0", this.host.Get<ContentVersionService>().GetEffective()!.Version);

        var list = (await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/versions/content"))).AsArray();
        Assert.Equal(["1.1.0", "1.0.0"], list.Select(item => (string)item!["version"]!));
        Assert.Equal("v2", (string)list[0]!["notes"]!);
        Assert.Equal(3, (int)list[0]!["fileCount"]!);
        Assert.Equal(Sha(PvfV2), (string)list[0]!["pvfSha256"]!);
        Assert.NotNull(list[0]!["addedAt"]);
    }

    [Fact]
    public async Task TamperedManifestIsInvalidSignature()
    {
        var manifest = await File.ReadAllTextAsync(this.PublishV1().ManifestPath);
        var tampered = manifest.Replace("\"1.0.0\"", "\"1.0.1\"", StringComparison.Ordinal);
        Assert.NotEqual(manifest, tampered);

        await this.AssertContentRejectedAsync(tampered, AdminErrorCodes.InvalidSignature);

        // 验签失败时不访问任何地址。
        Assert.Empty(this.workspace.Cdn.Requests);
    }

    [Fact]
    public async Task ManifestSignedWithAnotherKeyIsInvalidSignature()
    {
        var manifest = await File.ReadAllTextAsync(this.PublishV1().ManifestPath);
        var otherKey = Ed25519KeyPair.Generate();
        var resigned = new Ed25519Signer(otherKey.PrivateKey).Sign(manifest);

        await this.AssertContentRejectedAsync(resigned, AdminErrorCodes.InvalidSignature);

        // 验签失败时不访问任何地址。
        Assert.Empty(this.workspace.Cdn.Requests);
    }

    [Fact]
    public async Task UnsignedManifestIsInvalidSignature()
    {
        var node = JsonNode.Parse(await File.ReadAllTextAsync(this.PublishV1().ManifestPath))!.AsObject();
        node.Remove("signature");

        await this.AssertContentRejectedAsync(node.ToJsonString(), AdminErrorCodes.InvalidSignature);

        // 验签失败时不访问任何地址。
        Assert.Empty(this.workspace.Cdn.Requests);
    }

    [Fact]
    public async Task VersionNotGreaterThanEffectiveIsRejected()
    {
        var v1 = await File.ReadAllTextAsync(this.PublishV1().ManifestPath);
        Assert.Equal(HttpStatusCode.Created, (await this.PostAsync("versions/content", new { manifest = v1, notes = "v1" })).Status);
        var older = await File.ReadAllTextAsync(this.workspace.PublishContent("0.9", new Dictionary<string, byte[]> { ["Script.pvf"] = PvfV2 }).ManifestPath);
        var sameNumber = await File.ReadAllTextAsync(this.workspace.PublishContent("1.0", new Dictionary<string, byte[]> { ["Script.pvf"] = PvfV2 }).ManifestPath);

        await this.AssertContentRejectedAsync(v1, AdminErrorCodes.VersionNotGreater);
        await this.AssertContentRejectedAsync(older, AdminErrorCodes.VersionNotGreater);
        await this.AssertContentRejectedAsync(sameNumber, AdminErrorCodes.VersionNotGreater);
        Assert.Equal("1.0.0", this.host.Get<ContentVersionService>().GetEffective()!.Version);
    }

    [Fact]
    public async Task DeletedObjectOnCdnIsRejected()
    {
        var v1 = this.PublishV1();
        File.Delete(this.workspace.ObjectPath(Sha(PvfV1)));
        var manifest = await File.ReadAllTextAsync(v1.ManifestPath);

        var preview = await this.PostAsync("versions/content/preview", new { manifest });

        Assert.False((bool)preview.Body["valid"]!);
        Assert.Equal(AdminErrorCodes.ObjectUnavailable, (string)preview.Body["errors"]![0]!["code"]!);
        var pvfCheck = preview.Body["spotChecks"]!.AsArray().Single(check => (string)check!["path"]! == "Script.pvf")!;
        Assert.False((bool)pvfCheck["ok"]!);
        Assert.Equal(404, (int)pvfCheck["statusCode"]!);
        Assert.Equal(new Uri(new Uri(this.workspace.ObjectBase), $"{Sha(PvfV1)[..2]}/{Sha(PvfV1)}").AbsoluteUri, (string)pvfCheck["url"]!);

        await this.AssertContentRejectedAsync(manifest, AdminErrorCodes.ObjectUnavailable);
    }

    [Fact]
    public async Task StructurallyInvalidSignedManifestsAreRejected()
    {
        var original = JsonNode.Parse(await File.ReadAllTextAsync(this.PublishV1().ManifestPath))!.AsObject();

        foreach (var mutate in new Action<JsonObject>[]
        {
            node => node["schema"] = 2,
            node => node["files"]!.AsArray()[0]!["path"] = "../evil.dll",
            node => node["files"]!.AsArray()[0]!["path"] = "C:/Windows/evil.dll",
            node => node["files"]!.AsArray()[0]!["path"] = "/abs/evil.dll",
            node => node["files"]!.AsArray()[0]!["path"] = "a\\b.dll",
            node => node["files"]!.AsArray().Add((JsonNode?)null),
            node => node["files"]!.AsArray().Add(node["files"]!.AsArray()[0]!.DeepClone()),
            node => node["files"]!.AsArray()[0]!["sha256"] = "xyz",
            node => node["objectBase"] = "ftp://cdn.example.com/objects/",
            node => node["files"] = new JsonArray(),
            node => node["protect"] = new JsonArray("../x"),
            node => node["version"] = "v1",

            // 以下为与启动器共享的规则（ContentManifestRules）带来的更严格检查。
            node => node["objectBase"] = "http://cdn.example.com/objects/",
            node => node["protect"] = new JsonArray((string)node["files"]!.AsArray()[0]!["path"]!),
            node => node["files"]!.AsArray()[0]!["path"] = "Launcher.ini.",
            node => node["files"]!.AsArray()[0]!["path"] = "LAUNCH~1.INI",
            node => node["files"]!.AsArray()[0]!["zsize"] = 0,
        })
        {
            var copy = original.DeepClone().AsObject();
            mutate(copy);
            var signed = this.workspace.Sign(copy.ToJsonString());

            await this.AssertContentRejectedAsync(signed, AdminErrorCodes.InvalidManifest);
        }

        Assert.Empty(this.workspace.Cdn.Requests);
    }

    [Fact]
    public async Task HeadNotSupportedFallsBackToRangedGet()
    {
        var requests = new List<string>();
        await using var cdn = await ScriptedServer.StartAsync(context =>
        {
            lock (requests)
            {
                requests.Add($"{context.Request.Method} {context.Request.Headers.Range}");
            }

            context.Response.StatusCode = HttpMethods.IsHead(context.Request.Method)
                ? StatusCodes.Status405MethodNotAllowed
                : StatusCodes.Status206PartialContent;
            return Task.CompletedTask;
        });
        var node = JsonNode.Parse(await File.ReadAllTextAsync(this.PublishV1().ManifestPath))!.AsObject();
        node["objectBase"] = new Uri(cdn.BaseUri, "objects/").AbsoluteUri;

        var preview = await this.PostAsync("versions/content/preview", new { manifest = this.workspace.Sign(node.ToJsonString()) });

        Assert.True((bool)preview.Body["valid"]!, preview.Body.ToJsonString());
        Assert.All(preview.Body["spotChecks"]!.AsArray(), check => Assert.Equal("GET", (string)check!["method"]!));
        Assert.Equal(3, requests.Count(request => request == "HEAD "));
        Assert.Equal(3, requests.Count(request => request == "GET bytes=0-0"));
    }

    [Fact]
    public async Task NotesAreRequired()
    {
        var manifest = await File.ReadAllTextAsync(this.PublishV1().ManifestPath);

        var response = await this.PostAsync("versions/content", new { manifest, notes = "  " });

        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Equal("invalid_request", (string)response.Body["code"]!);
        Assert.NotNull(response.Body["fieldErrors"]!["notes"]);
        Assert.Null(this.host.Get<ContentVersionService>().GetEffective());
    }

    [Fact]
    public async Task LauncherVersionIsVerifiedAgainstPackage()
    {
        var published = this.workspace.PublishLauncher("1.4.0", new Dictionary<string, byte[]> { ["Dfo.Launcher.exe"] = Encoding.UTF8.GetBytes("launcher") });
        var manifest = await File.ReadAllTextAsync(published.ManifestPath);

        var preview = await this.PostAsync("versions/launcher/preview", new { manifest });

        Assert.True((bool)preview.Body["valid"]!, preview.Body.ToJsonString());
        Assert.True((bool)preview.Body["packageVerified"]!);
        Assert.Equal("1.4.0", (string)preview.Body["version"]!);
        Assert.Equal(published.Manifest.Sha256, (string)preview.Body["sha256"]!);

        var added = await this.PostAsync("versions/launcher", new { manifest, notes = "全新界面" });

        Assert.Equal(HttpStatusCode.Created, added.Status);
        Assert.Equal(manifest, await this.Client.GetStringAsync(GatewayRoutes.Launcher));
        Assert.Equal(AuditActions.LauncherAdd, this.host.Get<AuditService>().List().Items[0].Action);
        var list = (await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/versions/launcher"))).AsArray();
        Assert.Equal("1.4.0", (string)Assert.Single(list)!["version"]!);
        Assert.Equal(published.Manifest.Url, (string)list[0]!["url"]!);
        Assert.Equal("全新界面", (string)list[0]!["notes"]!);

        // 版本号不大于有效版本。
        await this.AssertLauncherRejectedAsync(manifest, AdminErrorCodes.VersionNotGreater);
    }

    [Fact]
    public async Task LauncherPackageWithDifferentContentIsRejected()
    {
        var published = this.workspace.PublishLauncher("1.4.0", new Dictionary<string, byte[]> { ["Dfo.Launcher.exe"] = Encoding.UTF8.GetBytes("launcher") });
        var bytes = await File.ReadAllBytesAsync(published.PackagePath);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(published.PackagePath, bytes);

        var body = await this.AssertLauncherRejectedAsync(await File.ReadAllTextAsync(published.ManifestPath), AdminErrorCodes.PackageMismatch);

        Assert.Contains("sha256", (string)body["message"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LauncherPackageWithDifferentSizeIsRejected()
    {
        var published = this.workspace.PublishLauncher("1.4.0", new Dictionary<string, byte[]> { ["Dfo.Launcher.exe"] = Encoding.UTF8.GetBytes("launcher") });
        await File.AppendAllTextAsync(published.PackagePath, "extra");

        await this.AssertLauncherRejectedAsync(await File.ReadAllTextAsync(published.ManifestPath), AdminErrorCodes.PackageMismatch);
    }

    [Fact]
    public async Task MissingLauncherPackageIsRejected()
    {
        var published = this.workspace.PublishLauncher("1.4.0", new Dictionary<string, byte[]> { ["Dfo.Launcher.exe"] = Encoding.UTF8.GetBytes("launcher") });
        File.Delete(published.PackagePath);

        await this.AssertLauncherRejectedAsync(await File.ReadAllTextAsync(published.ManifestPath), AdminErrorCodes.PackageUnavailable);
    }

    /// <summary>
    /// B-1：启动器配置的 <c>url</c> 按与启动器共用的 <see cref="Dfo.Launcher.Contracts.Manifests.ContentManifestRules.IsAllowedPackageUrl"/> 校验。
    /// 启动器会拒绝的地址，预检与添加都返回 <c>invalid_manifest</c>，且不下载安装包、不新增版本。
    /// </summary>
    [Theory]
    [InlineData("http://cdn.example.com/launcher/Dfo.Launcher-1.4.0-win-x64.zip")]
    [InlineData("http://10.0.0.12/launcher/Dfo.Launcher-1.4.0-win-x64.zip")]
    [InlineData("https://cdn.example.com/launcher/Dfo.Launcher-1.4.0-win-x64.zip?sig=1")]
    [InlineData("https://cdn.example.com/launcher/Dfo.Launcher-1.4.0-win-x64.zip#x")]
    [InlineData("https://user:pass@cdn.example.com/launcher/Dfo.Launcher-1.4.0-win-x64.zip")]
    [InlineData("ftp://cdn.example.com/launcher/Dfo.Launcher-1.4.0-win-x64.zip")]
    public async Task LauncherUrlRejectedBySharedRuleIsInvalidManifest(string url)
    {
        var published = this.workspace.PublishLauncher("1.4.0", new Dictionary<string, byte[]> { ["Dfo.Launcher.exe"] = Encoding.UTF8.GetBytes("launcher") });
        var node = JsonNode.Parse(await File.ReadAllTextAsync(published.ManifestPath))!.AsObject();
        node["url"] = url;
        var signed = this.workspace.Sign(node.ToJsonString());
        this.workspace.Cdn.ClearRequests();

        var body = await this.AssertLauncherRejectedAsync(signed, AdminErrorCodes.InvalidManifest);

        Assert.Contains("url", (string)body["message"]!, StringComparison.Ordinal);
        Assert.Empty(this.workspace.Cdn.Requests);
        Assert.Null(this.host.Get<LauncherVersionService>().GetEffective());
    }

    [Fact]
    public async Task LauncherManifestWithBadSignatureIsRejected()
    {
        var published = this.workspace.PublishLauncher("1.4.0", new Dictionary<string, byte[]> { ["Dfo.Launcher.exe"] = Encoding.UTF8.GetBytes("launcher") });
        var resigned = new Ed25519Signer(Ed25519KeyPair.Generate().PrivateKey).Sign(await File.ReadAllTextAsync(published.ManifestPath));
        this.workspace.Cdn.ClearRequests();

        await this.AssertLauncherRejectedAsync(resigned, AdminErrorCodes.InvalidSignature);

        Assert.Empty(this.workspace.Cdn.Requests);
    }

    [Theory]
    [InlineData("content/1")]
    [InlineData("launcher/1")]
    [InlineData("content")]
    [InlineData("launcher")]
    public async Task VersionsCannotBeDeletedOrModified(string path)
    {
        var manifest = await File.ReadAllTextAsync(this.PublishV1().ManifestPath);
        Assert.Equal(HttpStatusCode.Created, (await this.PostAsync("versions/content", new { manifest, notes = "v1" })).Status);

        foreach (var method in new[] { "DELETE", "PUT", "PATCH" })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), "/admin/api/versions/" + path)
            {
                Content = new StringContent("""{"notes":"x"}""", Encoding.UTF8, "application/json"),
            };
            using var response = await this.Client.SendAsync(request);
            Assert.True(
                response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                $"{method} {path}: {response.StatusCode}");
        }

        Assert.Equal("v1", this.host.Get<ContentVersionService>().GetEffective()!.Notes);
    }

    private const string AdminApiWarning = Api.AdminApi.NotInMaintenanceWarning;

    private ContentPublishResult PublishV1() =>
        this.workspace.PublishContent(
            "1.0.0",
            new Dictionary<string, byte[]>
            {
                ["Script.pvf"] = PvfV1,
                ["ImagePacks2/a.NPK"] = Npk,
                ["sound/old.ogg"] = Ogg,
            });

    private async Task AssertContentRejectedAsync(string manifest, string code)
    {
        var count = this.host.Get<ContentVersionService>().List().Count;

        var preview = await this.PostAsync("versions/content/preview", new { manifest });
        Assert.Equal(HttpStatusCode.OK, preview.Status);
        Assert.False((bool)preview.Body["valid"]!);
        Assert.Contains(code, preview.Body["errors"]!.AsArray().Select(error => (string)error!["code"]!));

        var added = await this.PostAsync("versions/content", new { manifest, notes = "不应添加" });
        Assert.Equal(HttpStatusCode.BadRequest, added.Status);
        Assert.Equal(code, (string)added.Body["code"]!);
        Assert.False((bool)added.Body["preview"]!["valid"]!);
        Assert.Equal(count, this.host.Get<ContentVersionService>().List().Count);
    }

    private async Task<JsonObject> AssertLauncherRejectedAsync(string manifest, string code)
    {
        var count = this.host.Get<LauncherVersionService>().List().Count;

        var preview = await this.PostAsync("versions/launcher/preview", new { manifest });
        Assert.False((bool)preview.Body["valid"]!);
        Assert.False((bool)preview.Body["packageVerified"]!);
        Assert.Equal(code, (string)preview.Body["errors"]![0]!["code"]!);

        var added = await this.PostAsync("versions/launcher", new { manifest, notes = "不应添加" });
        Assert.Equal(HttpStatusCode.BadRequest, added.Status);
        Assert.Equal(code, (string)added.Body["code"]!);
        Assert.Equal(count, this.host.Get<LauncherVersionService>().List().Count);
        return added.Body;
    }

    private async Task<(HttpStatusCode Status, JsonObject Body)> PostAsync<T>(string path, T body)
    {
        using var response = await this.Client.PostAsync("/admin/api/" + path, TestData.JsonContent(body));
        return (response.StatusCode, (await TestData.ReadJsonAsync(response)).AsObject());
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
}

/// <summary>网关没有配置签名公钥时，预检与添加一律返回 <c>signing_key_not_configured</c>。</summary>
public sealed class SigningKeyNotConfiguredTests : IAsyncLifetime
{
    private ReleaseWorkspace workspace = null!;
    private GatewayTestHost host = null!;

    public async Task InitializeAsync()
    {
        this.workspace = await ReleaseWorkspace.CreateAsync();
        this.host = await GatewayTestHost.StartAsync();
        await this.host.LoginAsync();
    }

    public async Task DisposeAsync()
    {
        await this.host.DisposeAsync();
        await this.workspace.DisposeAsync();
    }

    [Fact]
    public async Task ContentAndLauncherAreRejected()
    {
        var content = await File.ReadAllTextAsync(this.workspace.PublishContent("1.0", new Dictionary<string, byte[]> { ["Script.pvf"] = [1, 2, 3] }).ManifestPath);
        var launcher = await File.ReadAllTextAsync(this.workspace.PublishLauncher("1.0", new Dictionary<string, byte[]> { ["a.exe"] = [1] }).ManifestPath);

        foreach (var (path, manifest) in new[] { ("content", content), ("launcher", launcher) })
        {
            using var preview = await this.host.Client.PostAsync($"/admin/api/versions/{path}/preview", TestData.JsonContent(new { manifest }));
            var previewBody = await TestData.ReadJsonAsync(preview);
            Assert.Equal(AdminErrorCodes.SigningKeyNotConfigured, (string)previewBody["errors"]![0]!["code"]!);

            using var added = await this.host.Client.PostAsync($"/admin/api/versions/{path}", TestData.JsonContent(new { manifest, notes = "x" }));
            Assert.Equal(HttpStatusCode.BadRequest, added.StatusCode);
            Assert.Equal(AdminErrorCodes.SigningKeyNotConfigured, (string)(await TestData.ReadJsonAsync(added))["code"]!);
        }

        Assert.Null(this.host.Get<ContentVersionService>().GetEffective());
        Assert.Null(this.host.Get<LauncherVersionService>().GetEffective());
        Assert.Empty(this.workspace.Cdn.Requests);
    }
}
