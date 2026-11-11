using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Downloads;
using Dfo.Launcher.Gateway.Releases;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>后台的授权 key：查看、验证（拿当前有效版本测试）、保存后立即生效、覆盖配置文件里的 key。</summary>
public sealed class CosCredentialTests : IAsyncLifetime
{
    private const string Bucket = "dnf-1250000000";
    private const string Region = "ap-beijing";
    private const string Host = Bucket + ".cos." + Region + ".myqcloud.com";
    private const string SecretId = "AKIDadmin0000000000000000000001";
    private const string SecretKey = "adminSecretKey00000000000000001";

    private static readonly string ShaA = new('a', 64);
    private static readonly string ShaB = new('b', 64);
    private static readonly string ShaC = new('c', 64);

    private readonly FakeCos cos = new(Host, SecretId, SecretKey);
    private readonly List<GatewayTestHost> hosts = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var host in this.hosts)
        {
            await host.DisposeAsync();
        }
    }

    [Fact]
    public async Task WithoutAnyKeyTheViewIsNotConfigured()
    {
        var host = await this.StartAsync();

        var view = await GetAsync(host);

        Assert.False(view.GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task MalformedFieldsAreFieldErrors()
    {
        var host = await this.StartAsync();

        var response = await VerifyAsync(host, bucket: "dnf", secretId: ":" + SecretId, secretKey: "");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options))!;
        Assert.Equal(["bucket", "secretId", "secretKey"], error.FieldErrors!.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(this.cos.Requests);
    }

    [Fact]
    public async Task VerifiedKeyIsSavedAndUsedForSigningImmediately()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");

        var result = await ReadAsync(await VerifyAsync(host));

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(["ok", "ok", "ok"], Statuses(result));
        Assert.Contains("私有", result.GetProperty("checks")[2].GetProperty("text").GetString());
        // 抽查第一个、中间、最后一个对象，全部用签名的 GET；最后不带签名访问一次。
        Assert.Equal(4, this.cos.Requests.Count);
        Assert.All(this.cos.Requests, request => Assert.Equal("GET", request.Method));
        Assert.Equal(3, this.cos.Requests.Count(request => request.Signed));

        var saved = await ReadAsync(await SaveAsync(host, result.GetProperty("verificationId").GetString()));
        Assert.Equal("admin", saved.GetProperty("source").GetString());
        Assert.Equal(Bucket, saved.GetProperty("bucket").GetString());
        Assert.Equal("AKID••••••••0001", saved.GetProperty("secretIdMask").GetString());
        Assert.Equal("1.0.0", saved.GetProperty("verifiedVersion").GetString());
        Assert.DoesNotContain(SecretKey, saved.GetRawText(), StringComparison.Ordinal);

        // 不用重启：启动器申请的链接立刻用这把 key 签名。
        var links = await RequestLinksAsync(host, "1.0.0", ShaA);
        var url = new Uri(links.Links.Single().Url);
        Assert.Equal(SecretId, HttpUtility.ParseQueryString(url.Query)["q-ak"]);
        Assert.True(this.cos.Accepts(url));

        var audit = host.Get<AuditService>().List().Items;
        Assert.Equal(AuditActions.CosAdd, audit[0].Action);
        Assert.DoesNotContain(SecretKey, audit[0].Target, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongSecretKeyFailsAndCannotBeSaved()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");

        var result = await ReadAsync(await VerifyAsync(host, secretKey: "wrongSecretKey0000000000000001"));

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.False(result.TryGetProperty("verificationId", out var id) && id.ValueKind != JsonValueKind.Null);
        Assert.Equal(["ok", "bad"], Statuses(result));
        Assert.Contains("SecretKey 不对", result.GetProperty("checks")[1].GetProperty("text").GetString());

        var save = await SaveAsync(host, "0123456789abcdef0123456789abcdef");
        Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
        Assert.False((await GetAsync(host)).GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task UnknownSecretIdIsExplained()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");

        var result = await ReadAsync(await VerifyAsync(host, secretId: "AKIDother000000000000000000001"));

        Assert.Contains("SecretId 不存在或已被禁用", result.GetProperty("checks")[1].GetProperty("text").GetString());
    }

    [Fact]
    public async Task ObjectsOnAnotherBucketFailWithoutRequests()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0", objectBase: "https://other-1250000000.cos.ap-beijing.myqcloud.com/1.0.0/objects/");

        var result = await ReadAsync(await VerifyAsync(host));

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal(["bad"], Statuses(result));
        Assert.Contains("other-1250000000", result.GetProperty("checks")[0].GetProperty("text").GetString());
        Assert.Empty(this.cos.Requests);
    }

    [Fact]
    public async Task PublicBucketIsOnlyAWarning()
    {
        this.cos.PublicRead = true;
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");

        var result = await ReadAsync(await VerifyAsync(host));

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(["ok", "ok", "warn"], Statuses(result));
    }

    [Fact]
    public async Task WithoutAVersionTheBucketIsListed()
    {
        var host = await this.StartAsync();

        var result = await ReadAsync(await VerifyAsync(host));

        Assert.True(result.GetProperty("ok").GetBoolean());
        var request = Assert.Single(this.cos.Requests);
        Assert.Equal("/", request.Path);
        Assert.True(request.Signed);
    }

    [Fact]
    public async Task VerificationExpiresAndIsSingleUse()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");

        var first = (await ReadAsync(await VerifyAsync(host))).GetProperty("verificationId").GetString();
        host.Clock.Advance(CosCredentialService.VerificationLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(host, first)).StatusCode);

        var second = (await ReadAsync(await VerifyAsync(host))).GetProperty("verificationId").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, second)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(host, second)).StatusCode);
    }

    [Fact]
    public async Task AdminKeyOverridesTheConfiguredKeyAndSurvivesRestart()
    {
        var host = await this.StartAsync(new Dictionary<string, string>
        {
            ["Gateway:Cos:SecretId"] = "AKIDconfig",
            ["Gateway:Cos:SecretKey"] = "config-secret",
            ["Gateway:Cos:Bucket"] = Bucket,
            ["Gateway:Cos:Region"] = Region,
        });
        AddVersion(host, "1.0.0");
        Assert.Equal("config", (await GetAsync(host)).GetProperty("source").GetString());
        Assert.Equal("AKIDconfig", HttpUtility.ParseQueryString(new Uri((await RequestLinksAsync(host, "1.0.0", ShaA)).Links[0].Url).Query)["q-ak"]);

        var id = (await ReadAsync(await VerifyAsync(host))).GetProperty("verificationId").GetString();
        await ReadAsync(await SaveAsync(host, id));
        Assert.Equal(AuditActions.CosReplace, host.Get<AuditService>().List().Items[0].Action);

        await host.RestartAsync();
        await host.LoginAsync();
        Assert.Equal("admin", (await GetAsync(host)).GetProperty("source").GetString());
        Assert.Equal(SecretId, HttpUtility.ParseQueryString(new Uri((await RequestLinksAsync(host, "1.0.0", ShaA)).Links[0].Url).Query)["q-ak"]);
    }

    [Fact]
    public async Task SpotChecksOnThePrivateBucketUseSignedGet()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");
        await ReadAsync(await SaveAsync(host, (await ReadAsync(await VerifyAsync(host))).GetProperty("verificationId").GetString()));
        this.cos.Requests.Clear();

        var result = await host.Get<CdnClient>().CheckAsync(new Uri($"https://{Host}/1.0.0/objects/aa/{ShaA}"), CancellationToken.None);

        Assert.True(result.Ok, result.Detail);
        var request = Assert.Single(this.cos.Requests);
        Assert.Equal("GET", request.Method);
        Assert.True(request.Signed);
    }

    [Fact]
    public async Task EndpointsRequireLogin()
    {
        var host = await this.StartAsync();
        using var anonymous = host.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/admin/api/downloads/credentials")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.PostAsync("/admin/api/downloads/credentials/verify", TestData.JsonContent(new { bucket = Bucket }))).StatusCode);
    }

    private async Task<GatewayTestHost> StartAsync(Dictionary<string, string>? settings = null)
    {
        var host = await GatewayTestHost.StartAsync(new GatewayTestHostOptions
        {
            Settings = settings ?? [],
            ConfigureServices = services => services.AddHttpClient(CdnClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => this.cos),
        });
        this.hosts.Add(host);
        await host.LoginAsync();
        return host;
    }

    private static void AddVersion(GatewayTestHost host, string version, string objectBase = $"https://{Host}/1.0.0/objects/")
    {
        var manifest = $$"""
            {"schema":1,"version":"{{version}}","createdAt":"2026-11-11T00:00:00+00:00","objectBase":"{{objectBase}}",
             "files":[{"path":"Script.pvf","size":1000,"sha256":"{{ShaA}}","zsize":100},
                      {"path":"DNF.exe","size":200,"sha256":"{{ShaB}}"},
                      {"path":"c.dat","size":500,"sha256":"{{ShaC}}","zsize":50}],
             "protect":[]}
            """;
        host.Get<ContentVersionService>().Add(manifest, "测试");
    }

    private static Task<HttpResponseMessage> VerifyAsync(
        GatewayTestHost host, string bucket = Bucket, string region = Region, string secretId = SecretId, string secretKey = SecretKey) =>
        host.Client.PostAsync("/admin/api/downloads/credentials/verify", TestData.JsonContent(new { bucket, region, secretId, secretKey }));

    private static Task<HttpResponseMessage> SaveAsync(GatewayTestHost host, string? verificationId) =>
        host.Client.PostAsync("/admin/api/downloads/credentials", TestData.JsonContent(new { verificationId }));

    private static async Task<JsonElement> GetAsync(GatewayTestHost host) =>
        await ReadAsync(await host.Client.GetAsync("/admin/api/downloads/credentials"));

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string[] Statuses(JsonElement result) =>
        [.. result.GetProperty("checks").EnumerateArray().Select(check => check.GetProperty("status").GetString()!)];

    private static async Task<DownloadLinksResponse> RequestLinksAsync(GatewayTestHost host, string version, params string[] objects)
    {
        var response = await host.Client.PostAsync(
            GatewayRoutes.Downloads,
            JsonContent.Create(new DownloadLinksRequest(version, objects), options: ContractJson.Options));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DownloadLinksResponse>(ContractJson.Options))!;
    }

    /// <summary>
    /// 假的私有存储桶：按 COS 文档独立核对签名（只认 GET），错误时回 COS 的错误 XML。
    /// 不带签名时按 <see cref="PublicRead"/> 决定放行还是 AccessDenied。
    /// </summary>
    private sealed class FakeCos(string host, string secretId, string secretKey) : HttpMessageHandler
    {
        public bool PublicRead { get; set; }

        public List<(string Method, string Path, bool Signed)> Requests { get; } = [];

        public bool Accepts(Uri url) => this.Check(HttpMethod.Get, url) is null;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!;
            lock (this.Requests)
            {
                this.Requests.Add((request.Method.Method, url.AbsolutePath, url.Query.Contains("q-signature", StringComparison.Ordinal)));
            }

            var error = this.Check(request.Method, url);
            if (error is not null)
            {
                return Task.FromResult(new HttpResponseMessage(error.Value.Status)
                {
                    Content = new StringContent($"<?xml version='1.0' encoding='utf-8' ?><Error><Code>{error.Value.Code}</Code></Error>", Encoding.UTF8, "application/xml"),
                });
            }

            return Task.FromResult(new HttpResponseMessage(url.AbsolutePath == "/" ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([0]),
            });
        }

        private (HttpStatusCode Status, string Code)? Check(HttpMethod method, Uri url)
        {
            if (!string.Equals(url.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                return (HttpStatusCode.NotFound, "NoSuchBucket");
            }

            var query = HttpUtility.ParseQueryString(url.Query);
            if (query["q-signature"] is not { } signature)
            {
                return this.PublicRead ? null : (HttpStatusCode.Forbidden, "AccessDenied");
            }

            if (query["q-ak"] != secretId)
            {
                return (HttpStatusCode.Forbidden, "InvalidAccessKeyId");
            }

            static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
            var keyTime = query["q-key-time"]!;
            var parameterKeys = (query["q-url-param-list"] ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
            var parameterText = string.Join('&', parameterKeys.Order(StringComparer.Ordinal).Select(key => $"{key}={query[key]}"));
            var httpString = $"{method.Method.ToLowerInvariant()}\n{Uri.UnescapeDataString(url.AbsolutePath)}\n{parameterText}\nhost={host}\n";
            var stringToSign = $"sha1\n{keyTime}\n{Hex(SHA1.HashData(Encoding.UTF8.GetBytes(httpString)))}\n";
            var signKey = Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(keyTime)));
            var expected = Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(signKey), Encoding.UTF8.GetBytes(stringToSign)));
            return expected == signature ? null : (HttpStatusCode.Forbidden, "SignatureDoesNotMatch");
        }
    }
}
