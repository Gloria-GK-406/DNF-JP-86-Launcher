using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Downloads;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Dfo.Launcher.Gateway.Tests.Infrastructure;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>下载链接签发：签名、版本与对象校验、按 IP 每天与全局每月的额度；启动器安装包的签发。</summary>
public sealed class DownloadLinkTests : IAsyncLifetime
{
    private const string Bucket = "test-1250000000";
    private const string Region = "ap-beijing";
    private const string Host = Bucket + ".cos." + Region + ".myqcloud.com";
    private const string SecretId = "AKIDtest";
    private const string SecretKey = "test-secret-key";

    private static readonly string ShaA = new('a', 64);
    private static readonly string ShaB = new('b', 64);
    private static readonly string ShaC = new('c', 64);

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
    public async Task WithoutCosSettingsSigningIsDisabled()
    {
        var host = await this.StartAsync(cos: false);
        AddVersion(host, "1.0.0");

        var response = await RequestAsync(host, "1.0.0", ShaA);

        await AssertErrorAsync(response, HttpStatusCode.NotFound, ApiErrorCodes.DownloadSigningDisabled);
    }

    [Fact]
    public async Task IssuesSignedLinksAndRecordsTheGrant()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");

        var response = await RequestAsync(host, "1.0.0", ShaA, ShaB, ShaA.ToUpperInvariant());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<DownloadLinksResponse>(ContractJson.Options))!;
        Assert.Equal(host.Clock.GetUtcNow().AddSeconds(600), body.ExpiresAt);
        Assert.Equal([ShaA, ShaB], body.Links.Select(link => link.Sha256));
        var url = new Uri(body.Links[0].Url);
        Assert.Equal(Host, url.Host);
        Assert.Equal($"/1.0.0/objects/aa/{ShaA}", url.AbsolutePath);
        var query = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(SecretId, query["q-ak"]);
        Assert.Equal("host", query["q-header-list"]);
        Assert.Equal(Expected(url.AbsolutePath, query["q-key-time"]!, []), query["q-signature"]);

        // 同一请求里重复的对象只算一次：a 的 zsize 100 + b 的 size 200。
        Assert.Equal(300, host.Get<DownloadGrantRepository>().SumSince(DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task TrafficLimitIsSignedIntoTheLink()
    {
        var host = await this.StartAsync(extra: new() { ["Gateway:Cos:TrafficLimitBitsPerSecond"] = "819200" });
        AddVersion(host, "1.0.0");

        var body = (await (await RequestAsync(host, "1.0.0", ShaC)).Content.ReadFromJsonAsync<DownloadLinksResponse>(ContractJson.Options))!;

        var url = new Uri(body.Links.Single().Url);
        var query = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("819200", query["x-cos-traffic-limit"]);
        Assert.Equal("x-cos-traffic-limit", query["q-url-param-list"]);
        Assert.Equal(Expected(url.AbsolutePath, query["q-key-time"]!, [("x-cos-traffic-limit", "819200")]), query["q-signature"]);
    }

    [Fact]
    public async Task RejectsOtherVersionsUnknownObjectsAndBadRequests()
    {
        var host = await this.StartAsync();
        await AssertErrorAsync(await RequestAsync(host, "1.0.0", ShaA), HttpStatusCode.Conflict, ApiErrorCodes.VersionMismatch);

        AddVersion(host, "1.0.0");
        await AssertErrorAsync(await RequestAsync(host, "0.9.0", ShaA), HttpStatusCode.Conflict, ApiErrorCodes.VersionMismatch);
        await AssertErrorAsync(await RequestAsync(host, "1.0.0", new string('d', 64)), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        await AssertErrorAsync(await RequestAsync(host, "1.0.0"), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        await AssertErrorAsync(
            await RequestAsync(host, "1.0.0", [.. Enumerable.Repeat(ShaA, DownloadLimits.MaxObjectsPerRequest + 1)]),
            HttpStatusCode.BadRequest,
            ApiErrorCodes.InvalidRequest);
        using var malformed = new StringContent("{", Encoding.UTF8, "application/json");
        await AssertErrorAsync(await host.Client.PostAsync(GatewayRoutes.Downloads, malformed), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        Assert.Equal(0, host.Get<DownloadGrantRepository>().SumSince(DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task ObjectsOutsideTheBucketAreNotSigned()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0", objectBase: "https://cdn.example.com/objects/");

        await AssertErrorAsync(await RequestAsync(host, "1.0.0", ShaA), HttpStatusCode.Conflict, ApiErrorCodes.DownloadSigningDisabled);
    }

    [Fact]
    public async Task PerIpDailyQuotaResetsAtBeijingMidnight()
    {
        var host = await this.StartAsync(extra: new() { ["Gateway:Downloads:PerIpDailyBytes"] = "350" });
        AddVersion(host, "1.0.0");
        // 北京时间 23:59。
        host.Clock.Set(new DateTimeOffset(2026, 11, 11, 23, 59, 0, TimeSpan.FromHours(8)));

        Assert.Equal(HttpStatusCode.OK, (await RequestAsync(host, "1.0.0", ShaA, ShaB)).StatusCode);
        var rejected = await RequestAsync(host, "1.0.0", ShaA);
        var error = await AssertErrorAsync(rejected, HttpStatusCode.TooManyRequests, ApiErrorCodes.DownloadQuotaExceeded);
        Assert.Contains("今天", error.Message);

        // 另一个 IP 不受影响。
        Assert.Equal(HttpStatusCode.OK, (await RequestAsync(host, "1.0.0", ["198.51.100.99"], ShaA)).StatusCode);

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await RequestAsync(host, "1.0.0", ShaA)).StatusCode);
    }

    [Fact]
    public async Task MonthlyQuotaIsSharedByAllIps()
    {
        var host = await this.StartAsync(extra: new() { ["Gateway:Downloads:MonthlyBytes"] = "350" });
        AddVersion(host, "1.0.0");

        Assert.Equal(HttpStatusCode.OK, (await RequestAsync(host, "1.0.0", ShaA, ShaB)).StatusCode);
        var error = await AssertErrorAsync(
            await RequestAsync(host, "1.0.0", ["198.51.100.99"], ShaA),
            HttpStatusCode.TooManyRequests,
            ApiErrorCodes.DownloadQuotaExceeded);
        Assert.Contains("本月", error.Message);
    }

    [Fact]
    public async Task DownloadsAreIssuedDuringMaintenance()
    {
        var host = await this.StartAsync();
        AddVersion(host, "1.0.0");
        await host.Get<MaintenanceService>().SetAsync(true);

        Assert.Equal(HttpStatusCode.OK, (await RequestAsync(host, "1.0.0", ShaA)).StatusCode);
    }

    [Fact]
    public async Task SignsTheEffectiveLauncherPackageAndRecordsTheGrant()
    {
        var host = await this.StartAsync();
        AddLauncher(host, "1.0.0");
        AddLauncher(host, "1.0.1");

        var response = await RequestLauncherAsync(host, "1.0.1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<LauncherDownloadResponse>(ContractJson.Options))!;
        Assert.Equal("1.0.1", body.Version);
        Assert.Equal(host.Clock.GetUtcNow().AddSeconds(600), body.ExpiresAt);
        var url = new Uri(body.Url);
        Assert.Equal(Host, url.Host);
        Assert.Equal("/launcher/1.0.1/Dfo.Launcher-1.0.1-win-x64.zip", url.AbsolutePath);
        var query = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(SecretId, query["q-ak"]);
        Assert.Equal(Expected(url.AbsolutePath, query["q-key-time"]!, []), query["q-signature"]);

        // 按启动器配置的 size 记账，与游戏内容共用额度。
        Assert.Equal(4096, host.Get<DownloadGrantRepository>().SumSince(DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task LauncherPackageRejectsOtherVersionsAndBadRequests()
    {
        var host = await this.StartAsync();
        await AssertErrorAsync(await RequestLauncherAsync(host, "1.0.0"), HttpStatusCode.Conflict, ApiErrorCodes.VersionMismatch);

        AddLauncher(host, "1.0.1");
        await AssertErrorAsync(await RequestLauncherAsync(host, "1.0.0"), HttpStatusCode.Conflict, ApiErrorCodes.VersionMismatch);
        await AssertErrorAsync(await RequestLauncherAsync(host, "1.0.2"), HttpStatusCode.Conflict, ApiErrorCodes.VersionMismatch);
        await AssertErrorAsync(await RequestLauncherAsync(host, ""), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        using var malformed = new StringContent("{", Encoding.UTF8, "application/json");
        await AssertErrorAsync(await host.Client.PostAsync(GatewayRoutes.LauncherDownload, malformed), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        using var huge = new StringContent(new string(' ', 8 * 1024) + "{}", Encoding.UTF8, "application/json");
        await AssertErrorAsync(await host.Client.PostAsync(GatewayRoutes.LauncherDownload, huge), HttpStatusCode.RequestEntityTooLarge, ApiErrorCodes.InvalidRequest);
        Assert.Equal(0, host.Get<DownloadGrantRepository>().SumSince(DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task LauncherPackageOutsideTheBucketOrWithoutKeyIsNotSigned()
    {
        var host = await this.StartAsync();
        AddLauncher(host, "1.0.1", urlBase: "https://cdn.example.com/launcher/");
        await AssertErrorAsync(await RequestLauncherAsync(host, "1.0.1"), HttpStatusCode.Conflict, ApiErrorCodes.DownloadSigningDisabled);

        var unsigned = await this.StartAsync(cos: false);
        AddLauncher(unsigned, "1.0.1");
        await AssertErrorAsync(await RequestLauncherAsync(unsigned, "1.0.1"), HttpStatusCode.NotFound, ApiErrorCodes.DownloadSigningDisabled);
    }

    [Fact]
    public async Task LauncherPackageCountsAgainstTheSameQuotasAndIsIssuedDuringMaintenance()
    {
        var host = await this.StartAsync(extra: new() { ["Gateway:Downloads:PerIpDailyBytes"] = "4200" });
        AddVersion(host, "1.0.0");
        AddLauncher(host, "1.0.1");
        await host.Get<MaintenanceService>().SetAsync(true);

        Assert.Equal(HttpStatusCode.OK, (await RequestLauncherAsync(host, "1.0.1")).StatusCode);
        // 4096 + a 的 100 = 4196，再加 b 的 200 超过 4200。
        Assert.Equal(HttpStatusCode.OK, (await RequestAsync(host, "1.0.0", ShaA)).StatusCode);
        await AssertErrorAsync(await RequestAsync(host, "1.0.0", ShaB), HttpStatusCode.TooManyRequests, ApiErrorCodes.DownloadQuotaExceeded);
        var error = await AssertErrorAsync(await RequestLauncherAsync(host, "1.0.1"), HttpStatusCode.TooManyRequests, ApiErrorCodes.DownloadQuotaExceeded);
        Assert.Contains("今天", error.Message);

        // 另一个 IP 不受影响。
        Assert.Equal(HttpStatusCode.OK, (await RequestLauncherAsync(host, "1.0.1", "198.51.100.99")).StatusCode);
    }

    [Theory]
    [InlineData("2026-11-11T15:59:59Z", "2026-11-10T16:00:00Z", "2026-10-31T16:00:00Z")]
    [InlineData("2026-11-11T16:00:00Z", "2026-11-11T16:00:00Z", "2026-10-31T16:00:00Z")]
    [InlineData("2026-11-30T16:30:00Z", "2026-11-30T16:00:00Z", "2026-11-30T16:00:00Z")]
    public void DayAndMonthFollowBeijingTime(string now, string day, string month)
    {
        var at = DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(DateTimeOffset.Parse(day, System.Globalization.CultureInfo.InvariantCulture), DownloadService.DayStart(at));
        Assert.Equal(DateTimeOffset.Parse(month, System.Globalization.CultureInfo.InvariantCulture), DownloadService.MonthStart(at));
    }

    [Fact]
    public void OldDatabaseIsUpgradedWithTheNewTables()
    {
        var path = Path.Combine(Path.GetTempPath(), "gateway-upgrade-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE schema_version (id INTEGER PRIMARY KEY CHECK (id = 1), version INTEGER NOT NULL); INSERT INTO schema_version VALUES (1, 1);";
                command.ExecuteNonQuery();
            }

            var database = new GatewayDatabase(path);
            using (var connection = database.Open())
            {
                using var version = GatewayDatabase.Command(connection, "SELECT version FROM schema_version");
                Assert.Equal((long)GatewayDatabase.SchemaVersion, version.ExecuteScalar());
            }

            Assert.Equal(0, new DownloadGrantRepository(database).SumSince(DateTimeOffset.UnixEpoch));
            Assert.Null(new CosCredentialRepository(database).Load());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    private async Task<GatewayTestHost> StartAsync(bool cos = true, Dictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>(extra ?? []);
        if (cos)
        {
            settings["Gateway:Cos:SecretId"] = SecretId;
            settings["Gateway:Cos:SecretKey"] = SecretKey;
            settings["Gateway:Cos:Bucket"] = Bucket;
            settings["Gateway:Cos:Region"] = Region;
        }

        var host = await GatewayTestHost.StartAsync(new GatewayTestHostOptions { Settings = settings });
        this.hosts.Add(host);
        return host;
    }

    /// <summary>直接写一条有效版本（服务层不验签）：a 有 zsize 100，b 只有 size 200，c 有 zsize 50。</summary>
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

    /// <summary>直接写一条启动器版本（服务层不验签）：安装包 4096 字节，地址在 <paramref name="urlBase"/> 下。</summary>
    private static void AddLauncher(GatewayTestHost host, string version, string urlBase = $"https://{Host}/launcher/")
    {
        var manifest = $$"""
            {"version":"{{version}}","url":"{{urlBase}}{{version}}/Dfo.Launcher-{{version}}-win-x64.zip","sha256":"{{ShaA}}","size":4096,"signature":"x"}
            """;
        host.Get<LauncherVersionService>().Add(manifest, "测试");
    }

    private static Task<HttpResponseMessage> RequestLauncherAsync(GatewayTestHost host, string version, string? remoteIp = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.LauncherDownload)
        {
            Content = JsonContent.Create(new LauncherDownloadRequest(version), options: ContractJson.Options),
        };
        if (remoteIp is not null)
        {
            request.Headers.Add(GatewayTestHost.RemoteIpHeader, remoteIp);
        }

        return host.Client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RequestAsync(GatewayTestHost host, string version, params string[] objects) =>
        RequestAsync(host, version, [], objects);

    private static Task<HttpResponseMessage> RequestAsync(GatewayTestHost host, string version, string[] remoteIp, params string[] objects)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.Downloads)
        {
            Content = JsonContent.Create(new DownloadLinksRequest(version, objects), options: ContractJson.Options),
        };
        if (remoteIp.Length > 0)
        {
            request.Headers.Add(GatewayTestHost.RemoteIpHeader, remoteIp[0]);
        }

        return host.Client.SendAsync(request);
    }

    private static async Task<ApiError> AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options))!;
        Assert.Equal(code, error.Code);
        return error;
    }

    /// <summary>按 COS 文档独立计算的签名，用来核对 <see cref="CosUrlSigner"/>。</summary>
    private static string Expected(string path, string keyTime, (string Key, string Value)[] parameters)
    {
        static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
        var parameterText = string.Join('&', parameters.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
        var httpString = $"get\n{Uri.UnescapeDataString(path)}\n{parameterText}\nhost={Host}\n";
        var stringToSign = $"sha1\n{keyTime}\n{Hex(SHA1.HashData(Encoding.UTF8.GetBytes(httpString)))}\n";
        var signKey = Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(SecretKey), Encoding.UTF8.GetBytes(keyTime)));
        return Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(signKey), Encoding.UTF8.GetBytes(stringToSign)));
    }
}
