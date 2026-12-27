using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>AC-011：ready 时原样转发注册与登录；其余状态 503 且不转发。</summary>
public sealed class ForwardingTests : IAsyncLifetime
{
    private static readonly string RegisterPath = GameServerRoutes.RegisterPath(MockGameServer.LoginPrefix);
    private static readonly string LoginPath = GameServerRoutes.LoginPath(MockGameServer.LoginPrefix);

    private GatewayTestHost host = null!;

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task RegisterIsForwardedAsIs()
    {
        await this.ReadyAsync();

        using var response = await this.PostAsync(GatewayRoutes.Register, new CredentialsRequest("player1", "secret-1"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        var body = await response.Content.ReadFromJsonAsync<RegisterResponse>(ContractJson.Options);
        Assert.Equal(new RegisterResponse("player1"), body);
        var request = Assert.Single(this.host.Server.Requests);
        Assert.Equal(RegisterPath, request.Path);
        Assert.Equal("player1", request.LoginId);
        Assert.True(request.AuthorizationValid);
        Assert.Equal(GatewayTestHost.ClientIp.ToString(), request.ForwardedFor);
        Assert.Equal(201, request.StatusCode);
    }

    [Fact]
    public async Task PasswordChangeForwardsIdentityAndOnlyTheNewPasswordWorks()
    {
        await this.ReadyAsync();
        var old = new CredentialsRequest("player1", "secret-1");
        var next = old with { Password = "secret-2" };
        this.host.Server.AddAccount(old.LoginId, old.Password);

        using var response = await this.host.Client.PostAsJsonAsync(GatewayRoutes.Password,
            new PasswordChangeRequest(old.LoginId, old.Password, next.Password), ContractJson.Options);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        var request = Assert.Single(this.host.Server.Requests);
        Assert.Equal("/api/gate/v1/password", request.Path);
        Assert.True(request.AuthorizationValid);
        Assert.Equal(GatewayTestHost.ClientIp.ToString(), request.ForwardedFor);
        using var denied = await this.PostAsync(GatewayRoutes.Login, old);
        using var accepted = await this.PostAsync(GatewayRoutes.Login, next);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Theory]
    [InlineData(MockGameServerMode.Unauthorized, 401, "unauthorized")]
    [InlineData(MockGameServerMode.NotReady, 503, "service_unavailable")]
    [InlineData(MockGameServerMode.Down, 503, "server_unavailable")]
    public async Task PasswordChangeHandlesServerFailureBetweenPolls(MockGameServerMode mode, int status, string code)
    {
        await this.ReadyAsync();
        this.host.Server.SetMode(mode);
        using var response = await this.host.Client.PostAsJsonAsync(GatewayRoutes.Password,
            new PasswordChangeRequest("player1", "secret-1", "secret-2"), ContractJson.Options);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(code, (await TestData.ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task PasswordChangeForwardsCredentialAndFieldErrors()
    {
        await this.ReadyAsync();
        this.host.Server.AddAccount("player1", "secret-1");
        var request = new PasswordChangeRequest("player1", "wrong", "secret-2");
        using var wrong = await this.host.Client.PostAsJsonAsync(GatewayRoutes.Password, request, ContractJson.Options);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal("invalid_credentials", (await TestData.ReadErrorAsync(wrong)).Code);
        using var invalid = await this.host.Client.PostAsJsonAsync(GatewayRoutes.Password,
            request with { OldPassword = "secret-1", NewPassword = "short" }, ContractJson.Options);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var error = await TestData.ReadErrorAsync(invalid);
        Assert.Equal("invalid_request", error.Code);
        Assert.Contains("newPassword", error.FieldErrors!.Keys);
    }

    [Fact]
    public async Task LoginIsForwardedAsIs()
    {
        await this.ReadyAsync();
        this.host.Server.AddAccount("player1", "secret-1");

        using var response = await this.PostAsync(GatewayRoutes.Login, new CredentialsRequest("player1", "secret-1"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<LoginResponse>(ContractJson.Options);
        Assert.False(string.IsNullOrEmpty(body!.MId));
        Assert.Equal(32, body.Ticket.Length);
        Assert.Equal(new ChannelEndpoint("203.0.113.7", 7101), body.Channel);
        var request = Assert.Single(this.host.Server.Requests);
        Assert.Equal(LoginPath, request.Path);
        Assert.True(request.AuthorizationValid);
        Assert.Equal(GatewayTestHost.ClientIp.ToString(), request.ForwardedFor);
    }

    [Fact]
    public async Task WrongPasswordErrorIsForwardedAsIs()
    {
        await this.ReadyAsync();
        this.host.Server.AddAccount("player1", "secret-1");

        using var response = await this.PostAsync(GatewayRoutes.Login, new CredentialsRequest("player1", "wrong"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var error = await TestData.ReadErrorAsync(response);
        Assert.Equal("invalid_credentials", error.Code);
        Assert.Equal(401, Assert.Single(this.host.Server.Requests).StatusCode);
    }

    /// <summary>
    /// N-5：服务端换了 token、网关下次轮询之前，转发的登录收到 401 <c>unauthorized</c>，原样返回，
    /// 与账号密码错误的 401 <c>invalid_credentials</c> 只能靠 <c>code</c> 区分（约定文档第 2、4 节）。
    /// </summary>
    [Fact]
    public async Task TokenRejectedBeforeNextPollIsForwardedAsUnauthorized()
    {
        await this.ReadyAsync();
        this.host.Server.AddAccount("player1", "secret-1");
        this.host.Server.SetMode(MockGameServerMode.Unauthorized);

        using var response = await this.PostAsync(GatewayRoutes.Login, new CredentialsRequest("player1", "secret-1"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await TestData.ReadErrorAsync(response)).Code);
        Assert.Equal(401, Assert.Single(this.host.Server.Requests).StatusCode);
    }

    [Fact]
    public async Task ErrorBodyIsReturnedByteForByte()
    {
        await this.ReadyAsync();

        using var response = await this.PostAsync(GatewayRoutes.Register, new CredentialsRequest("", ""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(ApiErrorCodes.InvalidRequest, (string)json["code"]!);
        Assert.NotNull(json["fieldErrors"]!["loginId"]);
        Assert.NotNull(json["fieldErrors"]!["password"]);
    }

    [Fact]
    public async Task DuplicateRegistrationConflictIsForwarded()
    {
        await this.ReadyAsync();
        this.host.Server.AddAccount("player1", "secret-1");

        using var response = await this.PostAsync(GatewayRoutes.Register, new CredentialsRequest("player1", "secret-2"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("account_exists", (await TestData.ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task ClientSuppliedForwardedForIsReplaced()
    {
        await this.ReadyAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.Register)
        {
            Content = JsonContent.Create(new CredentialsRequest("player1", "secret-1"), options: ContractJson.Options),
        };
        request.Headers.Add("X-Forwarded-For", "10.9.8.7");

        using var response = await this.host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(GatewayTestHost.ClientIp.ToString(), Assert.Single(this.host.Server.Requests).ForwardedFor);
    }

    [Theory]
    [InlineData(GatewayRoutes.Register)]
    [InlineData(GatewayRoutes.Login)]
    [InlineData(GatewayRoutes.Password)]
    public async Task MaintenanceRejectsWithoutForwarding(string route)
    {
        await this.ReadyAsync();
        await this.host.Get<MaintenanceService>().SetAsync(true);

        await this.AssertRejectedAsync(route, ApiErrorCodes.Maintenance);
    }

    [Theory]
    [InlineData(GatewayRoutes.Register, MockGameServerMode.Down)]
    [InlineData(GatewayRoutes.Password, MockGameServerMode.Down)]
    [InlineData(GatewayRoutes.Login, MockGameServerMode.Down)]
    [InlineData(GatewayRoutes.Login, MockGameServerMode.Unauthorized)]
    [InlineData(GatewayRoutes.Login, MockGameServerMode.Invalid)]
    public async Task UnhealthyServerRejectsWithoutForwarding(string route, MockGameServerMode mode)
    {
        await this.ReadyAsync();
        this.host.Server.SetMode(mode);
        await this.host.RefreshAsync();

        await this.AssertRejectedAsync(route, ApiErrorCodes.ServerUnavailable);
    }

    [Theory]
    [InlineData(GatewayRoutes.Register)]
    [InlineData(GatewayRoutes.Login)]
    [InlineData(GatewayRoutes.Password)]
    public async Task UnboundRejectsWithServerUnavailable(string route)
    {
        await this.AssertRejectedAsync(route, ApiErrorCodes.ServerUnavailable);
    }

    [Theory]
    [InlineData(GatewayRoutes.Register)]
    [InlineData(GatewayRoutes.Login)]
    [InlineData(GatewayRoutes.Password)]
    public async Task PvfMismatchRejectsWithoutForwarding(string route)
    {
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.OtherPvf), "");
        await this.host.BindAsync();

        await this.AssertRejectedAsync(route, ApiErrorCodes.PvfMismatch);
    }

    [Fact]
    public async Task ServerFailingBetweenPollsGivesServerUnavailable()
    {
        await this.ReadyAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);

        using var response = await this.PostAsync(GatewayRoutes.Login, new CredentialsRequest("player1", "secret-1"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ApiErrorCodes.ServerUnavailable, (await TestData.ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task PasswordChangeAcceptsEscapedCredentialsUpToTheGateLimit()
    {
        await this.ReadyAsync();
        var player = new string('<', 256);
        var password = string.Concat(Enumerable.Repeat("😀", 128));
        this.host.Server.AddAccount(player, password);
        var change = new PasswordChangeRequest(player, password, password);
        var json = System.Text.Json.JsonSerializer.Serialize(change, ContractJson.Options);
        Assert.True(Encoding.UTF8.GetByteCount(json) > 4096);
        using var valid = await this.host.Client.PostAsJsonAsync(GatewayRoutes.Password, change, ContractJson.Options);
        Assert.Equal(HttpStatusCode.NoContent, valid.StatusCode);

        using var tooLarge = await this.host.Client.PostAsJsonAsync(GatewayRoutes.Password,
            change with { NewPassword = new string('x', 8193) }, ContractJson.Options);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Single(this.host.Server.Requests);
    }

    [Fact]
    public async Task BodyOverFourKilobytesIsRejected()
    {
        await this.ReadyAsync();
        var big = new CredentialsRequest("player1", new string('x', 5000));

        using var response = await this.PostAsync(GatewayRoutes.Login, big);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidRequest, (await TestData.ReadErrorAsync(response)).Code);
        Assert.Empty(this.host.Server.Requests);
    }

    [Fact]
    public async Task ChunkedBodyOverFourKilobytesIsRejected()
    {
        await this.ReadyAsync();
        var payload = Encoding.UTF8.GetBytes("{\"loginId\":\"p\",\"password\":\"" + new string('x', 5000) + "\"}");
        using var content = new StreamContent(new MemoryStream(payload));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, GatewayRoutes.Login) { Content = content };
        request.Headers.TransferEncodingChunked = true;

        using var response = await this.host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(this.host.Server.Requests);
    }

    private async Task ReadyAsync()
    {
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.Pvf), "");
        await this.host.BindAsync();
        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    private Task<HttpResponseMessage> PostAsync(string route, CredentialsRequest body) =>
        this.host.Client.PostAsJsonAsync(route, body, ContractJson.Options);

    private async Task AssertRejectedAsync(string route, string code)
    {
        this.host.Server.ClearRequests();

        using var response = await this.PostAsync(route, new CredentialsRequest("player1", "secret-1"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var error = await TestData.ReadErrorAsync(response);
        Assert.Equal(code, error.Code);
        Assert.False(string.IsNullOrEmpty(error.Message));
        Assert.Empty(this.host.Server.Requests);
    }
}
