using System.Diagnostics;
using System.Net;
using System.Text;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>RQ-016、AC-015：后台单账号认证、会话、初始化与重设密码。</summary>
public sealed class AdminAuthTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public static TheoryData<string, string> ProtectedEndpoints() => new()
    {
        { "GET", "overview" },
        { "GET", "notices" },
        { "POST", "notices" },
        { "DELETE", "notices/1" },
        { "GET", "events" },
        { "POST", "events" },
        { "PUT", "events/1" },
        { "DELETE", "events/1" },
        { "GET", "versions/content" },
        { "GET", "versions/launcher" },
        { "POST", "versions/content/preview" },
        { "POST", "versions/content" },
        { "POST", "versions/launcher/preview" },
        { "POST", "versions/launcher" },
        { "GET", "server" },
        { "POST", "server/bind" },
        { "POST", "server/refresh" },
        { "PUT", "maintenance" },
        { "GET", "audit" },
    };

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Theory]
    [MemberData(nameof(ProtectedEndpoints))]
    public async Task AnonymousRequestsAreRejectedWith401(string method, string path)
    {
        using var response = await Send(this.host.Client, method, path, """{"title":"t","body":"b","maintenance":true}""");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(AdminErrorCodes.Unauthorized, (await TestData.ReadErrorAsync(response)).Code);
        Assert.False(response.Headers.Contains("Location"));
        Assert.Empty(this.host.Get<NoticeService>().List());
        Assert.False(this.host.Get<MaintenanceService>().Get());
    }

    [Fact]
    public async Task AnonymousNonJsonRequestGets401Not415()
    {
        using var response = await this.host.Client.PostAsync("/admin/api/notices", new StringContent("x", Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WrongPasswordIs401AfterFixedDelay()
    {
        var watch = Stopwatch.StartNew();
        using var response = await this.host.Client.PostAsync("/admin/api/session", TestData.JsonContent(new { password = "not-the-password" }));
        watch.Stop();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(AdminErrorCodes.InvalidCredentials, (await TestData.ReadErrorAsync(response)).Code);
        Assert.True(watch.Elapsed >= AdminAuthentication.LoginFailureDelay - TimeSpan.FromMilliseconds(50), $"耗时 {watch.Elapsed}");
        using var overview = await this.host.Client.GetAsync("/admin/api/overview");
        Assert.Equal(HttpStatusCode.Unauthorized, overview.StatusCode);
    }

    [Fact]
    public async Task MissingPasswordIs401()
    {
        using var response = await this.host.Client.PostAsync("/admin/api/session", TestData.JsonContent(new { }));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CorrectPasswordLogsInAndSessionReportsIt()
    {
        var before = await TestData.ReadJsonAsync(await this.host.Client.GetAsync("/admin/api/session"));
        Assert.False((bool)before["authenticated"]!);
        Assert.True((bool)before["initialized"]!);

        await this.host.LoginAsync();

        var after = await TestData.ReadJsonAsync(await this.host.Client.GetAsync("/admin/api/session"));
        Assert.True((bool)after["authenticated"]!);
        using var overview = await this.host.Client.GetAsync("/admin/api/overview");
        Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
    }

    [Fact]
    public async Task SessionCookieIsHttpOnlyStrictAndLasts12Hours()
    {
        using var raw = this.host.CreateClient(handleCookies: false);

        using var response = await raw.PostAsync("/admin/api/session", TestData.JsonContent(new { password = this.host.AdminPassword }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith(AdminAuthentication.CookieName + "=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/admin", cookie, StringComparison.OrdinalIgnoreCase);
        var expires = cookie.Split(';').Select(part => part.Trim())
            .Single(part => part.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var lifetime = DateTimeOffset.Parse(expires, System.Globalization.CultureInfo.InvariantCulture) - this.host.Clock.GetUtcNow();
        Assert.InRange(lifetime, TimeSpan.FromHours(12) - TimeSpan.FromMinutes(1), TimeSpan.FromHours(12) + TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task LogoutEndsSession()
    {
        await this.host.LoginAsync();

        using var logout = await this.host.Client.DeleteAsync("/admin/api/session");

        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        using var overview = await this.host.Client.GetAsync("/admin/api/overview");
        Assert.Equal(HttpStatusCode.Unauthorized, overview.StatusCode);
    }

    [Fact]
    public async Task ModificationsOnlyAcceptJson()
    {
        await this.host.LoginAsync();

        using var plain = await this.host.Client.PostAsync("/admin/api/notices", new StringContent("""{"title":"t","body":"b"}""", Encoding.UTF8, "text/plain"));
        using var form = await this.host.Client.PostAsync("/admin/api/notices", new FormUrlEncodedContent([new("title", "t"), new("body", "b")]));
        using var put = await this.host.Client.PutAsync("/admin/api/maintenance", new StringContent("""{"maintenance":true}""", Encoding.UTF8, "text/plain"));
        using var login = await this.host.CreateClient().PostAsync("/admin/api/session", new StringContent(this.host.AdminPassword!, Encoding.UTF8, "text/plain"));

        foreach (var response in new[] { plain, form, put, login })
        {
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
            Assert.Equal(AdminErrorCodes.UnsupportedMediaType, (await TestData.ReadErrorAsync(response)).Code);
        }

        Assert.Empty(this.host.Get<NoticeService>().List());
        Assert.False(this.host.Get<MaintenanceService>().Get());
    }

    [Fact]
    public async Task MalformedJsonIs400()
    {
        await this.host.LoginAsync();

        using var response = await this.host.Client.PostAsync("/admin/api/notices", new StringContent("{oops", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", (await TestData.ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task DatabaseHasNoPlaintextPassword()
    {
        await this.host.LoginAsync();
        var account = this.host.Get<AdminAccountRepository>().Get()!;
        SqliteConnection.ClearAllPools();

        var bytes = await File.ReadAllBytesAsync(this.host.DatabasePath);

        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(this.host.AdminPassword!)));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(this.host.AdminPassword!)));
        Assert.True(account.Iterations >= 210_000);
        Assert.Equal(16, Convert.FromBase64String(account.Salt).Length);
        Assert.Equal(32, Convert.FromBase64String(account.PasswordHash).Length);
    }

    [Fact]
    public async Task ExistingAccountIgnoresInitialPassword()
    {
        var accounts = this.host.Get<AdminAccountService>();

        Assert.False(accounts.CreateIfMissing(GatewayTestHostOptions.NewPassword()));

        await this.host.LoginAsync();
    }

    [Fact]
    public async Task ResetAdminPasswordReplacesPasswordAndEndsSessions()
    {
        await this.host.LoginAsync();
        var newPassword = GatewayTestHostOptions.NewPassword();
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = AdminPasswordCommand.Run(
            new StringReader(newPassword + "\n"),
            interactive: false,
            output,
            error,
            this.host.Get<AdminAccountService>());

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain(newPassword, output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());

        // 旧会话立即失效。
        using (var overview = await this.host.Client.GetAsync("/admin/api/overview"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, overview.StatusCode);
        }

        using var client = this.host.CreateClient();
        using (var old = await client.PostAsync("/admin/api/session", TestData.JsonContent(new { password = this.host.AdminPassword })))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        }

        using var fresh = await client.PostAsync("/admin/api/session", TestData.JsonContent(new { password = newPassword }));
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("short\n", false)]
    [InlineData("long-enough-1\nlong-enough-2\n", true)]
    public async Task ResetAdminPasswordRejectsBadInputAndKeepsOldPassword(string input, bool interactive)
    {
        var error = new StringWriter();

        var exitCode = AdminPasswordCommand.Run(new StringReader(input), interactive, new StringWriter(), error, this.host.Get<AdminAccountService>());

        Assert.Equal(1, exitCode);
        Assert.NotEqual(string.Empty, error.ToString());
        await this.host.LoginAsync();
    }

    [Fact]
    public async Task InteractiveResetAsksTwice()
    {
        var newPassword = GatewayTestHostOptions.NewPassword();

        var exitCode = AdminPasswordCommand.Run(
            new StringReader($"{newPassword}\n{newPassword}\n"),
            interactive: true,
            new StringWriter(),
            new StringWriter(),
            this.host.Get<AdminAccountService>());

        Assert.Equal(0, exitCode);
        Assert.NotNull(this.host.Get<AdminAccountService>().Verify(newPassword));
    }

    internal static async Task<HttpResponseMessage> Send(HttpClient client, string method, string path, string? json = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "/admin/api/" + path);
        if (method is "POST" or "PUT")
        {
            request.Content = new StringContent(json ?? "{}", Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request);
    }
}

/// <summary>没有账号也没有初始密码时，管理 API 一律拒绝，登录返回 <c>admin_not_initialized</c>。</summary>
public sealed class AdminNotInitializedTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public async Task InitializeAsync() =>
        this.host = await GatewayTestHost.StartAsync(new GatewayTestHostOptions { AdminPassword = null });

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task LoginReportsAdminNotInitialized()
    {
        using var response = await this.host.Client.PostAsync("/admin/api/session", TestData.JsonContent(new { password = "anything-at-all" }));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(AdminErrorCodes.AdminNotInitialized, (await TestData.ReadErrorAsync(response)).Code);
        var session = await TestData.ReadJsonAsync(await this.host.Client.GetAsync("/admin/api/session"));
        Assert.False((bool)session["initialized"]!);
        Assert.False((bool)session["authenticated"]!);
        Assert.Null(this.host.Get<AdminAccountRepository>().Get());
    }

    [Theory]
    [MemberData(nameof(AdminAuthTests.ProtectedEndpoints), MemberType = typeof(AdminAuthTests))]
    public async Task ManagementApiIsRejected(string method, string path)
    {
        using var response = await AdminAuthTests.Send(this.host.Client, method, path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ResetCommandCreatesTheAccount()
    {
        var password = GatewayTestHostOptions.NewPassword();

        var exitCode = AdminPasswordCommand.Run(
            new StringReader(password + "\n"),
            interactive: false,
            new StringWriter(),
            new StringWriter(),
            this.host.Get<AdminAccountService>());

        Assert.Equal(0, exitCode);
        using var response = await this.host.Client.PostAsync("/admin/api/session", TestData.JsonContent(new { password }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
