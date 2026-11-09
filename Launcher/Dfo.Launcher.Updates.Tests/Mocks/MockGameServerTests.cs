using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Updates.Tests.Mocks;

public sealed class MockGameServerTests : IAsyncLifetime
{
    private const string Token = "mock-token-0123456789";
    private const string Pvf = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string OtherPvf = "FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210";

    private static readonly string RegisterPath = GameServerRoutes.RegisterPath(MockGameServer.LoginPrefix);
    private static readonly string LoginPath = GameServerRoutes.LoginPath(MockGameServer.LoginPrefix);

    private MockGameServer server = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        this.server = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = Token,
            PvfSha256 = Pvf,
            Channel = new ChannelEndpoint("203.0.113.7", 7101),
        });
        this.client = new HttpClient { BaseAddress = this.server.BaseUri };
    }

    public async Task DisposeAsync()
    {
        this.client.Dispose();
        await this.server.DisposeAsync();
    }

    [Fact]
    public void ListensOnLoopbackWithRandomPort()
    {
        Assert.Equal("127.0.0.1", this.server.BaseUri.Host);
        Assert.NotEqual(0, this.server.BaseUri.Port);
        Assert.Equal("/", this.server.BaseUri.AbsolutePath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer wrong-token")]
    [InlineData("mock-token-0123456789")]
    [InlineData("Basic mock-token-0123456789")]
    public async Task StatusRejectsMissingOrWrongToken(string? authorization)
    {
        using var response = await this.SendStatusAsync(authorization);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options);
        Assert.False(string.IsNullOrEmpty(error!.Code));
    }

    [Fact]
    public async Task HealthyStatusIsValid()
    {
        using var response = await this.SendStatusAsync("Bearer " + Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var result = GameServerStatusValidator.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(result.IsValid, string.Join(" ", result.Errors));
        var status = result.Status!;
        Assert.Equal(Pvf, status.PvfSha256);
        Assert.Equal("/api/gate/v1", status.Login);
        Assert.Equal("a21", status.Launch);
        Assert.Equal("mock", status.Version);
        Assert.Equal(new ChannelEndpoint("203.0.113.7", 7101), status.Channel);
        Assert.True(status.Registration);
        Assert.Equal(1, this.server.StatusRequestCount);
    }

    [Fact]
    public async Task SetPvfAndRegistrationChangeStatus()
    {
        this.server.SetPvf(OtherPvf);
        this.server.SetRegistration(false);

        var status = await this.GetValidStatusAsync();

        Assert.Equal(OtherPvf, status.PvfSha256);
        Assert.False(status.Registration);
    }

    [Fact]
    public async Task InvalidModeReturnsContentThatFailsValidation()
    {
        this.server.SetMode(MockGameServerMode.Invalid);

        using var response = await this.SendStatusAsync("Bearer " + Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = GameServerStatusValidator.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(result.IsValid);
        Assert.Contains("缺少 pvfSha256。", result.Errors);
    }

    [Fact]
    public async Task UnauthorizedModeRejectsCorrectToken()
    {
        this.server.SetMode(MockGameServerMode.Unauthorized);

        using var status = await this.SendStatusAsync("Bearer " + Token);
        using var login = await this.PostAsync(LoginPath, "alice", "secret");

        Assert.Equal(HttpStatusCode.Unauthorized, status.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Theory]
    [InlineData(MockGameServerMode.RateLimited, HttpStatusCode.TooManyRequests, "too_many_requests")]
    [InlineData(MockGameServerMode.NotReady, HttpStatusCode.ServiceUnavailable, "service_unavailable")]
    [InlineData(MockGameServerMode.GateDisabled, HttpStatusCode.NotFound, "not_found")]
    public async Task GateRefusalModesAnswerAllThreeEndpoints(MockGameServerMode mode, HttpStatusCode expected, string code)
    {
        this.server.SetMode(mode);

        using var status = await this.SendStatusAsync("Bearer " + Token);
        using var register = await this.PostAsync(RegisterPath, "alice", "secret");
        using var login = await this.PostAsync(LoginPath, "alice", "secret");

        foreach (var response in new[] { status, register, login })
        {
            Assert.Equal(expected, response.StatusCode);
            Assert.Contains($"\"code\":\"{code}\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task NotReadyModeAuthenticatesFirst()
    {
        this.server.SetMode(MockGameServerMode.NotReady);

        using var status = await this.SendStatusAsync("Bearer wrong-token");
        using var login = await this.PostAsync(LoginPath, "alice", "secret", token: "wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, status.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task DownModeFailsTheConnection()
    {
        this.server.SetMode(MockGameServerMode.Down);

        await Assert.ThrowsAsync<HttpRequestException>(() => this.SendStatusAsync("Bearer " + Token));
        await Assert.ThrowsAsync<HttpRequestException>(() => this.PostAsync(LoginPath, "alice", "secret"));

        this.server.SetMode(MockGameServerMode.Healthy);
        await this.GetValidStatusAsync();
        var aborted = Assert.Single(this.server.Requests);
        Assert.Null(aborted.StatusCode);
    }

    [Fact]
    public async Task RegisterThenLoginSucceeds()
    {
        using var register = await this.PostAsync(RegisterPath, "alice", "secret", forwardedFor: "198.51.100.23");
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var registered = await register.Content.ReadFromJsonAsync<RegisterResponse>(ContractJson.Options);
        Assert.Equal("alice", registered!.LoginId);

        var before = DateTimeOffset.UtcNow;
        using var login = await this.PostAsync(LoginPath, "alice", "secret", forwardedFor: "198.51.100.24");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var session = await login.Content.ReadFromJsonAsync<LoginResponse>(ContractJson.Options);
        Assert.False(string.IsNullOrEmpty(session!.MId));
        Assert.Matches("^[0-9A-F]{32}$", session.Ticket);
        Assert.InRange(session.ExpiresAtUtc, before.AddSeconds(175), DateTimeOffset.UtcNow.AddSeconds(185));
        Assert.Equal(new ChannelEndpoint("203.0.113.7", 7101), session.Channel);

        Assert.Collection(
            this.server.Requests,
            first =>
            {
                Assert.Equal(RegisterPath, first.Path);
                Assert.Equal("alice", first.LoginId);
                Assert.Equal("198.51.100.23", first.ForwardedFor);
                Assert.True(first.AuthorizationValid);
                Assert.Equal(201, first.StatusCode);
            },
            second =>
            {
                Assert.Equal(LoginPath, second.Path);
                Assert.Equal("alice", second.LoginId);
                Assert.Equal("198.51.100.24", second.ForwardedFor);
                Assert.True(second.AuthorizationValid);
                Assert.Equal(200, second.StatusCode);
            });
    }

    [Fact]
    public async Task DuplicateRegistrationReturnsConflict()
    {
        using var first = await this.PostAsync(RegisterPath, "alice", "secret");
        using var second = await this.PostAsync(RegisterPath, "alice", "other");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var error = await second.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options);
        Assert.Equal("account_exists", error!.Code);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData(null)]
    public async Task WrongPasswordOrUnknownAccountReturnsInvalidCredentials(string? password)
    {
        this.server.AddAccount("alice", "secret");
        var loginId = password is null ? "nobody" : "alice";

        using var response = await this.PostAsync(LoginPath, loginId, password ?? "secret");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options);
        Assert.Equal("invalid_credentials", error!.Code);
        Assert.Equal(401, Assert.Single(this.server.Requests).StatusCode);
    }

    [Fact]
    public async Task EmptyFieldsReturnInvalidRequestWithFieldErrors()
    {
        using var response = await this.PostAsync(RegisterPath, "", "");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options);
        Assert.Equal(ApiErrorCodes.InvalidRequest, error!.Code);
        Assert.Equal(["loginId", "password"], error.FieldErrors!.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task MalformedBodyReturnsInvalidRequest()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RegisterPath.TrimStart('/'))
        {
            Content = new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await this.client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options);
        Assert.Equal(ApiErrorCodes.InvalidRequest, error!.Code);
    }

    [Fact]
    public async Task CredentialRequestsWithWrongTokenAreRejectedAndRecorded()
    {
        using var response = await this.PostAsync(RegisterPath, "alice", "secret", token: "wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var entry = Assert.Single(this.server.Requests);
        Assert.False(entry.AuthorizationValid);
        Assert.Equal("alice", entry.LoginId);

        using var login = await this.PostAsync(LoginPath, "alice", "secret");
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        var error = await login.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options);
        Assert.Equal("invalid_credentials", error!.Code);
    }

    [Fact]
    public async Task ControlEndpointsAreHiddenUnlessEnabled()
    {
        using var control = await this.client.PostAsJsonAsync("mock/control", new { mode = "down" });
        using var requests = await this.client.GetAsync("mock/requests");

        Assert.Equal(HttpStatusCode.NotFound, control.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, requests.StatusCode);
        Assert.Equal(MockGameServerMode.Healthy, this.server.Mode);
    }

    [Fact]
    public async Task ControlEndpointsSwitchStateWithoutToken()
    {
        await using var standalone = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = Token,
            PvfSha256 = Pvf,
            ControlEndpoints = true,
        });
        using var http = new HttpClient { BaseAddress = standalone.BaseUri };

        using var down = await http.PostAsJsonAsync("mock/control", new { mode = "Down", pvfSha256 = OtherPvf, registration = false });
        Assert.Equal(HttpStatusCode.OK, down.StatusCode);
        var state = await down.Content.ReadFromJsonAsync<MockGameServerState>(ContractJson.Options);
        Assert.Equal(new MockGameServerState("down", OtherPvf, false), state);
        Assert.Equal(MockGameServerMode.Down, standalone.Mode);

        using var request = new HttpRequestMessage(HttpMethod.Get, GameServerRoutes.Status);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.SendAsync(request));

        using var bad = await http.PostAsJsonAsync("mock/control", new { mode = "sleepy" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var numeric = await http.PostAsJsonAsync("mock/control", new { mode = "1" });
        Assert.Equal(HttpStatusCode.BadRequest, numeric.StatusCode);

        using var healthy = await http.PostAsJsonAsync("mock/control", new { mode = "healthy" });
        Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
        Assert.Equal(MockGameServerMode.Healthy, standalone.Mode);
        Assert.Equal(OtherPvf, standalone.PvfSha256);
        Assert.False(standalone.Registration);

        using var login = new HttpRequestMessage(HttpMethod.Post, LoginPath.TrimStart('/'))
        {
            Content = JsonContent.Create(new CredentialsRequest("bob", "pw"), options: ContractJson.Options),
        };
        login.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var loginResponse = await http.SendAsync(login);
        Assert.Equal(HttpStatusCode.Unauthorized, loginResponse.StatusCode);

        var recorded = await http.GetFromJsonAsync<List<MockGameServerRequest>>("mock/requests", ContractJson.Options);
        var entry = Assert.Single(recorded!);
        Assert.Equal(LoginPath, entry.Path);
        Assert.Equal("bob", entry.LoginId);
    }

    private async Task<GameServerStatus> GetValidStatusAsync()
    {
        using var response = await this.SendStatusAsync("Bearer " + Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = GameServerStatusValidator.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(result.IsValid, string.Join(" ", result.Errors));
        return result.Status!;
    }

    private Task<HttpResponseMessage> SendStatusAsync(string? authorization)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, GameServerRoutes.Status);
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        return this.SendAndDisposeRequestAsync(request);
    }

    private Task<HttpResponseMessage> PostAsync(
        string path,
        string loginId,
        string password,
        string? forwardedFor = null,
        string token = Token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path.TrimStart('/'))
        {
            Content = JsonContent.Create(new CredentialsRequest(loginId, password), options: ContractJson.Options),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return this.SendAndDisposeRequestAsync(request);
    }

    private async Task<HttpResponseMessage> SendAndDisposeRequestAsync(HttpRequestMessage request)
    {
        using (request)
        {
            return await this.client.SendAsync(request);
        }
    }
}
