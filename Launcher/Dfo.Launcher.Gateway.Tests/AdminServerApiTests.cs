using System.Net;
using System.Text.Json.Nodes;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>AC-012（后台查看部分）：服务端绑定、查看、刷新与维护开关的管理 API；token 不外露。</summary>
public sealed class AdminServerApiTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    private HttpClient Client => this.host.Client;

    public async Task InitializeAsync()
    {
        this.host = await GatewayTestHost.StartAsync();
        await this.host.LoginAsync();
    }

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task BindHealthyServerReturnsServerView()
    {
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.Pvf), "更新");

        using var response = await this.BindAsync(" 测试服 ", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = (await TestData.ReadJsonAsync(response)).AsObject();
        Assert.True((bool)view["bound"]!);
        Assert.Equal("测试服", (string)view["name"]!);
        Assert.Equal(this.host.Server.BaseUri.AbsoluteUri, (string)view["address"]!);
        Assert.Equal("••••6789", (string)view["tokenMask"]!);
        Assert.Equal("healthy", (string)view["health"]!);
        Assert.Equal(AuditActions.ServerBind, this.host.Get<AuditService>().List().Items[0].Action);
    }

    [Fact]
    public async Task WrongTokenIsTokenRejected()
    {
        using var response = await this.BindAsync("测试服", this.host.Server.BaseUri.ToString(), "wrong-token-0000");

        await AssertBindRejectedAsync(response, AdminErrorCodes.TokenRejected);
        this.AssertNothingBound();
    }

    [Fact]
    public async Task InvalidContentIsNotAServer()
    {
        this.host.Server.SetMode(MockGameServerMode.Invalid);

        using var response = await this.BindAsync("测试服", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        await AssertBindRejectedAsync(response, AdminErrorCodes.NotAServer);
        this.AssertNothingBound();
    }

    [Theory]
    [InlineData(MockGameServerMode.Unauthorized, AdminErrorCodes.TokenRejected, "401")]
    [InlineData(MockGameServerMode.RateLimited, AdminErrorCodes.TokenRejected, "429")]
    [InlineData(MockGameServerMode.NotReady, AdminErrorCodes.ServerNotReady, "503")]
    [InlineData(MockGameServerMode.GateDisabled, AdminErrorCodes.NotAServer, "404")]
    public async Task GateRefusalsReportTheirStatus(MockGameServerMode mode, string code, string status)
    {
        this.host.Server.SetMode(mode);

        using var response = await this.BindAsync("测试服", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await TestData.ReadErrorAsync(response);
        Assert.Equal(code, error.Code);
        Assert.Contains(status, error.Message, StringComparison.Ordinal);
        this.AssertNothingBound();
    }

    [Fact]
    public async Task ClosedPortIsUnreachable()
    {
        using var response = await this.BindAsync("测试服", $"127.0.0.1:{GatewayTestHost.FreePort()}", GatewayTestHost.Token);

        await AssertBindRejectedAsync(response, AdminErrorCodes.Unreachable);
        this.AssertNothingBound();
    }

    [Fact]
    public async Task MalformedAddressIsFieldError()
    {
        using var response = await this.BindAsync("测试服", "http://host/path", GatewayTestHost.Token);
        using var missing = await this.Client.PostAsync("/admin/api/server/bind", TestData.JsonContent(new { name = "测试服" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await TestData.ReadErrorAsync(response)).FieldErrors!.ContainsKey("address"));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("invalid_request", (await TestData.ReadErrorAsync(missing)).Code);
        Assert.Equal(0, this.host.Server.StatusRequestCount);
        this.AssertNothingBound();
    }

    [Fact]
    public async Task TokenNeverAppearsInAnyResponse()
    {
        var bodies = new List<string>();
        using (var bind = await this.BindAsync("测试服", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token))
        {
            bodies.Add(await bind.Content.ReadAsStringAsync());
        }

        this.host.Server.SetMode(MockGameServerMode.Unauthorized);
        foreach (var (method, path) in new[]
        {
            ("POST", "server/refresh"), ("GET", "server"), ("GET", "overview"), ("GET", "audit?pageSize=100"),
        })
        {
            using var response = await AdminAuthTests.Send(this.Client, method, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.All(bodies, body => Assert.DoesNotContain(GatewayTestHost.Token, body, StringComparison.Ordinal));
        Assert.All(bodies, body => Assert.DoesNotContain(GatewayTestHost.Token[..12], body, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ServerViewShowsLastSuccessAndPvfComparison()
    {
        await this.host.BindAsync();

        var unversioned = await this.GetServerAsync();
        Assert.Equal(TestData.Pvf, (string)unversioned["pvf"]!["serverPvf"]!);
        Assert.Null(unversioned["pvf"]!["clientVersion"]);
        Assert.Null(unversioned["pvf"]!["pvfMatch"]);

        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.Pvf.ToUpperInvariant()), "更新");
        var matching = await this.GetServerAsync();
        Assert.Equal("1.0", (string)matching["pvf"]!["clientVersion"]!);
        Assert.Equal(TestData.Pvf, (string)matching["pvf"]!["clientPvf"]!);
        Assert.True((bool)matching["pvf"]!["pvfMatch"]!);

        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.1", TestData.OtherPvf), "更新");
        var view = await this.GetServerAsync();
        Assert.False((bool)view["pvf"]!["pvfMatch"]!);
        Assert.Equal(TestData.OtherPvf, (string)view["pvf"]!["clientPvf"]!);
        Assert.False((bool)view["maintenance"]!);
        Assert.NotNull(view["lastPolledAt"]);
        Assert.NotNull(view["lastSuccessAt"]);
        Assert.NotNull(view["boundAt"]);
        var last = view["lastSuccess"]!;
        Assert.Equal(TestData.Pvf, (string)last["pvfSha256"]!);
        Assert.Equal("203.0.113.7", (string)last["channel"]!["host"]!);
        Assert.Equal(7101, (int)last["channel"]!["port"]!);
        Assert.NotNull(last["version"]);
        Assert.NotNull(last["online"]);
        Assert.NotNull(last["gamePorts"]);
        Assert.NotNull(last["login"]);

        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.2", pvfSha256: null), "更新");
        Assert.Null((await this.GetServerAsync())["pvf"]!["pvfMatch"]);
    }

    [Fact]
    public async Task UnboundServerView()
    {
        var view = await this.GetServerAsync();
        using var refresh = await AdminAuthTests.Send(this.Client, "POST", "server/refresh");

        Assert.False((bool)view["bound"]!);
        Assert.Null(view["name"]);
        Assert.Null(view["health"]);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.False((bool)(await TestData.ReadJsonAsync(refresh))["bound"]!);
    }

    [Fact]
    public async Task RefreshPollsImmediatelyAndKeepsLastSuccess()
    {
        await this.host.BindAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);
        this.host.Clock.Advance(TimeSpan.FromSeconds(10));

        using var response = await AdminAuthTests.Send(this.Client, "POST", "server/refresh");

        var view = await TestData.ReadJsonAsync(response);
        Assert.Equal("unreachable", (string)view["health"]!);
        Assert.False(string.IsNullOrEmpty((string?)view["healthDetail"]));
        Assert.Equal(TestData.Pvf, (string)view["lastSuccess"]!["pvfSha256"]!);
        Assert.NotEqual((string)view["lastPolledAt"]!, (string)view["lastSuccessAt"]!);
    }

    [Fact]
    public async Task MaintenanceToggleIsAuditedAndDoesNotTouchHealth()
    {
        await this.host.BindAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);
        var requests = this.host.Server.StatusRequestCount;

        using var on = await this.Client.PutAsync("/admin/api/maintenance", TestData.JsonContent(new { maintenance = true }));

        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal(requests, this.host.Server.StatusRequestCount);
        var view = await this.GetServerAsync();
        Assert.True((bool)view["maintenance"]!);
        Assert.Equal("healthy", (string)view["health"]!);
        Assert.Equal(AuditActions.MaintenanceOn, this.host.Get<AuditService>().List().Items[0].Action);
    }

    private Task<HttpResponseMessage> BindAsync(string name, string address, string token) =>
        this.Client.PostAsync("/admin/api/server/bind", TestData.JsonContent(new { name, address, token }));

    private async Task<JsonObject> GetServerAsync() =>
        (await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/server"))).AsObject();

    private static async Task AssertBindRejectedAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await TestData.ReadErrorAsync(response);
        Assert.Equal(code, error.Code);
        Assert.False(string.IsNullOrEmpty(error.Message));
    }

    private void AssertNothingBound()
    {
        Assert.Null(this.host.Get<ServerRepository>().Load().Binding);
        Assert.Empty(this.host.Get<AuditService>().List().Items);
    }
}

/// <summary>AC-015：重启网关后，后台账号与经管理 API 写入的数据仍在。</summary>
public sealed class AdminPersistenceTests : IAsyncLifetime
{
    private ReleaseWorkspace workspace = null!;
    private GatewayTestHost host = null!;

    public async Task InitializeAsync()
    {
        this.workspace = await ReleaseWorkspace.CreateAsync();
        this.host = await GatewayTestHost.StartAsync(new GatewayTestHostOptions { SigningPublicKey = this.workspace.PublicKey });
    }

    public async Task DisposeAsync()
    {
        await this.host.DisposeAsync();
        await this.workspace.DisposeAsync();
    }

    [Fact]
    public async Task AccountNoticesAndVersionsSurviveRestart()
    {
        await this.host.LoginAsync();
        var manifest = await File.ReadAllTextAsync(
            this.workspace.PublishContent("1.0", new Dictionary<string, byte[]> { ["Script.pvf"] = [1, 2, 3, 4] }).ManifestPath);
        using (var added = await this.host.Client.PostAsync("/admin/api/versions/content", TestData.JsonContent(new { manifest, notes = "第一版" })))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        using (var notice = await this.host.Client.PostAsync("/admin/api/notices", TestData.JsonContent(new { title = "公告", body = "内容" })))
        {
            Assert.Equal(HttpStatusCode.Created, notice.StatusCode);
        }

        var account = this.host.Get<AdminAccountRepository>().Get();

        await this.host.RestartAsync();

        Assert.Equal(account, this.host.Get<AdminAccountRepository>().Get());
        await this.host.LoginAsync();
        var notices = (await TestData.ReadJsonAsync(await this.host.Client.GetAsync("/admin/api/notices"))).AsArray();
        Assert.Equal("公告", (string)Assert.Single(notices)!["title"]!);
        var versions = (await TestData.ReadJsonAsync(await this.host.Client.GetAsync("/admin/api/versions/content"))).AsArray();
        Assert.Equal("第一版", (string)Assert.Single(versions)!["notes"]!);
        Assert.Equal(manifest, await this.host.Client.GetStringAsync(Contracts.Gateway.GatewayRoutes.Content));
    }
}
