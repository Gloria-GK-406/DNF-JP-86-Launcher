using System.Net;
using System.Net.Http.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>反向代理后面：只信任配置的代理传来的 X-Forwarded-For 与 X-Forwarded-Proto。</summary>
public sealed class ForwardedHeadersTests : IAsyncLifetime
{
    private const string Proxy = "10.0.0.5";
    private const string Player = "203.0.113.9";
    private const string Host = "test-1250000000.cos.ap-beijing.myqcloud.com";
    private static readonly string Sha = new('a', 64);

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
    public async Task TrustedProxyForwardsTheClientIp()
    {
        var host = await this.StartAsync(trusted: true);

        await RequestAsync(host, remoteIp: Proxy, forwardedFor: $"198.51.100.1, {Player}");

        Assert.Equal([Player], GrantIps(host));
    }

    [Fact]
    public async Task OtherSendersCannotSpoofTheirIp()
    {
        var host = await this.StartAsync(trusted: true);

        await RequestAsync(host, remoteIp: "198.51.100.77", forwardedFor: Player);

        Assert.Equal(["198.51.100.77"], GrantIps(host));
    }

    [Fact]
    public async Task WithoutTrustedProxiesTheHeaderIsIgnored()
    {
        var host = await this.StartAsync(trusted: false);

        await RequestAsync(host, remoteIp: Proxy, forwardedFor: Player);

        Assert.Equal([Proxy], GrantIps(host));
    }

    [Fact]
    public async Task ForwardedHttpsMakesTheSessionCookieSecure()
    {
        var host = await this.StartAsync(trusted: true);
        using var client = host.CreateClient(handleCookies: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/api/session")
        {
            Content = TestData.JsonContent(new { password = host.AdminPassword }),
        };
        request.Headers.Add(GatewayTestHost.RemoteIpHeader, Proxy);
        request.Headers.Add("X-Forwarded-For", Player);
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<GatewayTestHost> StartAsync(bool trusted)
    {
        var settings = new Dictionary<string, string>
        {
            ["Gateway:Cos:SecretId"] = "AKIDtest",
            ["Gateway:Cos:SecretKey"] = "test-secret-key",
            ["Gateway:Cos:Bucket"] = "test-1250000000",
            ["Gateway:Cos:Region"] = "ap-beijing",
        };
        if (trusted)
        {
            settings["Gateway:TrustedProxies:0"] = Proxy;
        }

        var host = await GatewayTestHost.StartAsync(new GatewayTestHostOptions { Settings = settings });
        this.hosts.Add(host);
        host.Get<ContentVersionService>().Add(
            $$"""
            {"schema":1,"version":"1.0.0","createdAt":"2026-11-11T00:00:00+00:00","objectBase":"https://{{Host}}/1.0.0/objects/",
             "files":[{"path":"Script.pvf","size":10,"sha256":"{{Sha}}"}],"protect":[]}
            """,
            "测试");
        return host;
    }

    private static async Task RequestAsync(GatewayTestHost host, string remoteIp, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.Downloads)
        {
            Content = JsonContent.Create(new DownloadLinksRequest("1.0.0", [Sha]), options: ContractJson.Options),
        };
        request.Headers.Add(GatewayTestHost.RemoteIpHeader, remoteIp);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static List<string> GrantIps(GatewayTestHost host)
    {
        using var connection = new SqliteConnection($"Data Source={host.DatabasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ip FROM download_grants ORDER BY id";
        using var reader = command.ExecuteReader();
        var ips = new List<string>();
        while (reader.Read())
        {
            ips.Add(reader.GetString(0));
        }

        return ips;
    }
}
