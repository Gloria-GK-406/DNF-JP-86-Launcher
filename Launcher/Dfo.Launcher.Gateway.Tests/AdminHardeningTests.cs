using System.Net;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Storage;
using Dfo.Launcher.Gateway.Tests.Infrastructure;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>TASK-06 的网关小改：登录限流、会话密钥持久化、重设密码拒绝首尾空白。</summary>
public sealed class AdminHardeningTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task LoginIsLimitedPerRemoteIpPerWindow()
    {
        using var client = this.host.CreateClient();
        for (var i = 0; i < AdminLoginRateLimiting.PermitsPerIpPerWindow; i++)
        {
            using var ok = await this.LoginAsync(client, this.host.AdminPassword!, "203.0.113.10");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var limited = await this.LoginAsync(client, this.host.AdminPassword!, "203.0.113.10");
        using var otherIp = await this.LoginAsync(client, this.host.AdminPassword!, "203.0.113.11");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(AdminErrorCodes.TooManyRequests, (await TestData.ReadErrorAsync(limited)).Code);
        Assert.Equal(HttpStatusCode.OK, otherIp.StatusCode);
    }

    [Fact]
    public async Task OtherRequestsAreNotLimited()
    {
        using var client = this.host.CreateClient();
        for (var i = 0; i < AdminLoginRateLimiting.PermitsPerIpPerWindow * 2; i++)
        {
            using var session = await client.GetAsync("/admin/api/session");
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        }

        using var login = await this.LoginAsync(client, this.host.AdminPassword!, GatewayTestHost.ClientIp.ToString());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task ConcurrentLoginsBeyondQueueAreRejected()
    {
        // 每个请求来自不同 IP，排除按 IP 限流；错误密码让每个请求占住并发许可约 1 秒。
        var total = AdminLoginRateLimiting.ConcurrencyLimit + AdminLoginRateLimiting.QueueLimit + 1;
        using var client = this.host.CreateClient();
        var responses = await Task.WhenAll(Enumerable.Range(0, total)
            .Select(i => this.LoginAsync(client, "wrong-password-" + i, $"203.0.113.{100 + i}")));

        try
        {
            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.TooManyRequests));
            Assert.Equal(total - 1, responses.Count(response => response.StatusCode == HttpStatusCode.Unauthorized));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(" leading-space-password\n", false)]
    [InlineData("trailing-space-password \n", false)]
    [InlineData("　fullwidth-space-password\n", false)]
    [InlineData("trailing-space-password \ntrailing-space-password \n", true)]
    public async Task ResetAdminPasswordRejectsSurroundingWhitespace(string input, bool interactive)
    {
        var error = new StringWriter();
        var accounts = this.host.Get<AdminAccountService>();

        var exitCode = AdminPasswordCommand.Run(new StringReader(input), interactive, new StringWriter(), error, accounts);

        Assert.Equal(1, exitCode);
        Assert.Contains("首尾", error.ToString(), StringComparison.Ordinal);
        Assert.Null(accounts.Verify(input.Split('\n')[0]));
        await this.host.LoginAsync();
    }

    [Fact]
    public async Task InnerSpacesAreAllowed()
    {
        var accounts = this.host.Get<AdminAccountService>();

        var exitCode = AdminPasswordCommand.Run(new StringReader("inner space password\n"), false, new StringWriter(), new StringWriter(), accounts);

        Assert.Equal(0, exitCode);
        Assert.NotNull(accounts.Verify("inner space password"));
    }

    private async Task<HttpResponseMessage> LoginAsync(HttpClient client, string password, string remoteIp)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/api/session") { Content = TestData.JsonContent(new { password }) };
        request.Headers.Add(GatewayTestHost.RemoteIpHeader, remoteIp);
        return await client.SendAsync(request);
    }
}

/// <summary>会话密钥持久化到数据库同目录的 <c>keys/</c>：网关重启后已登录的会话仍然有效。</summary>
public sealed class AdminSessionKeyPersistenceTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public async Task InitializeAsync() =>
        this.host = await GatewayTestHost.StartAsync(new GatewayTestHostOptions { PersistentDataProtection = true });

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task SessionSurvivesRestart()
    {
        string cookie;
        using (var raw = this.host.CreateClient(handleCookies: false))
        using (var login = await raw.PostAsync("/admin/api/session", TestData.JsonContent(new { password = this.host.AdminPassword })))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
        }

        var keys = AdminDataProtection.KeysDirectory(this.host.Get<GatewayDatabase>());
        Assert.Equal(Path.Combine(Path.GetDirectoryName(this.host.DatabasePath)!, "keys"), keys);
        Assert.NotEmpty(Directory.GetFiles(keys, "key-*.xml"));

        await this.host.RestartAsync();

        using var client = this.host.CreateClient(handleCookies: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/api/overview");
        request.Headers.Add("Cookie", cookie);
        using var overview = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
    }
}
