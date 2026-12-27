using System.Text.Json;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Mocks;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;
using Microsoft.AspNetCore.Http;

namespace Dfo.Launcher.Standalone.Tests.Gate;

public sealed class GateClientTests
{
    private const string Login = "/api/gate/v1";

    [Fact]
    public async Task Status_is_requested_at_the_root_path_with_the_bearer_token()
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Respond(200, ScriptedServer.StatusJson()));
        using var client = Create(server.BaseUri, token);

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.Equal(GateOutcome.Ok, result.Outcome);
        Assert.Equal(200, result.HttpStatus);
        Assert.Equal("a21", result.Value!.Launch);
        Assert.Equal(Login, result.Value.Login);
        var request = Assert.Single(server.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/api/gate/v1/status", request.Path);
        Assert.Equal("Bearer " + token, request.Authorization);
        AssertNoToken(result, token);
    }

    [Theory]
    [InlineData("/api/gate/v1", "/api/gate/v1/register", "/api/gate/v1/login")]
    [InlineData("/custom/prefix/", "/custom/prefix/register", "/custom/prefix/login")]
    public async Task Register_and_login_post_credentials_under_the_login_prefix_with_the_bearer_token(
        string login,
        string registerPath,
        string loginPath)
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(context =>
            context.Request.Path.Value!.EndsWith("/register", StringComparison.Ordinal)
                ? ScriptedServer.Respond(201, """{"loginId":"player"}""")(context)
                : ScriptedServer.Respond(200, LoginJson())(context));
        using var client = Create(server.BaseUri, token);

        var registered = await client.RegisterAsync(login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);
        var loggedIn = await client.LoginAsync(login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        Assert.Equal(GateOutcome.Ok, registered.Outcome);
        Assert.Equal(201, registered.HttpStatus);
        Assert.Equal("player", registered.Value!.LoginId);
        Assert.Equal(GateOutcome.Ok, loggedIn.Outcome);
        Assert.Equal("100001", loggedIn.Value!.MId);
        Assert.Equal(7001, loggedIn.Value.Channel.Port);
        Assert.Collection(
            server.Requests,
            request =>
            {
                Assert.Equal("POST", request.Method);
                Assert.Equal(registerPath, request.Path);
                Assert.Equal("Bearer " + token, request.Authorization);
                AssertCredentialsBody(request.Body);
            },
            request =>
            {
                Assert.Equal("POST", request.Method);
                Assert.Equal(loginPath, request.Path);
                Assert.Equal("Bearer " + token, request.Authorization);
                AssertCredentialsBody(request.Body);
            });
        AssertNoToken(registered, token);
        AssertNoToken(loggedIn, token);
    }

    [Theory]
    [InlineData(204, GateOutcome.Ok)]
    [InlineData(200, GateOutcome.InvalidResponse)]
    public async Task ChangePasswordUsesBearerAndRequiresNoContent(int status, GateOutcome expected)
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Respond(status, null));
        using var client = Create(server.BaseUri, token);
        var change = new PasswordChangeRequest("player", "secret-1", "secret-2");

        var result = await client.ChangePasswordAsync(Login, change, CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
        var request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/api/gate/v1/password", request.Path);
        Assert.Equal("Bearer " + token, request.Authorization);
        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal(3, json.RootElement.EnumerateObject().Count());
        Assert.Equal(change.LoginId, json.RootElement.GetProperty("loginId").GetString());
        Assert.Equal(change.OldPassword, json.RootElement.GetProperty("oldPassword").GetString());
        Assert.Equal(change.NewPassword, json.RootElement.GetProperty("newPassword").GetString());
    }

    public static TheoryData<int, string?, string, GateOutcome> StatusResponses() => new()
    {
        { 200, """{"version":"x"}""", "application/json", GateOutcome.InvalidResponse },
        { 200, "<html>gate</html>", "text/html", GateOutcome.InvalidResponse },
        { 200, null, "application/json", GateOutcome.InvalidResponse },
        { 200, new string(' ', 70 * 1024) + ScriptedServer.StatusJson(), "application/json", GateOutcome.InvalidResponse },
        { 204, null, "application/json", GateOutcome.InvalidResponse },
        { 401, """{"code":"unauthorized","message":"token 缺失或不匹配。"}""", "application/json", GateOutcome.TokenRejected },
        { 429, """{"code":"too_many_requests","message":"失败次数过多。"}""", "application/json", GateOutcome.TokenRejected },
        { 404, null, "application/json", GateOutcome.GateDisabled },
        { 503, """{"code":"service_unavailable","message":"未就绪。"}""", "application/json", GateOutcome.NotReady },
        { 500, """{"code":"internal_error","message":"内部错误。"}""", "application/json", GateOutcome.InvalidResponse },
        { 418, null, "application/json", GateOutcome.InvalidResponse },
    };

    [Theory]
    [MemberData(nameof(StatusResponses))]
    public async Task Status_responses_map_to_the_gate_outcomes(int statusCode, string? body, string contentType, GateOutcome expected)
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Respond(statusCode, body, contentType));
        using var client = Create(server.BaseUri, token);

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(statusCode, result.HttpStatus);
        Assert.Null(result.Value);
        if (expected == GateOutcome.InvalidResponse)
        {
            Assert.Equal(GateClientMessages.InvalidResponse, result.Message);
        }

        AssertNoToken(result, token);
    }

    [Theory]
    [InlineData(StatusCodes.Status301MovedPermanently)]
    [InlineData(StatusCodes.Status302Found)]
    [InlineData(StatusCodes.Status307TemporaryRedirect)]
    [InlineData(StatusCodes.Status308PermanentRedirect)]
    public async Task Redirects_are_not_followed_and_count_as_invalid_responses(int statusCode)
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Redirect(statusCode));
        using var client = Create(server.BaseUri, token);

        var status = await client.GetStatusAsync(CancellationToken.None);
        var login = await client.LoginAsync(Login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        Assert.Equal(GateOutcome.InvalidResponse, status.Outcome);
        Assert.Equal(statusCode, status.HttpStatus);
        Assert.Equal(GateOutcome.InvalidResponse, login.Outcome);
        Assert.Equal(statusCode, login.HttpStatus);
        Assert.DoesNotContain(server.Requests, request => request.Path == "/redirected");
        Assert.Equal(2, server.Requests.Count);
        AssertNoToken(status, token);
        AssertNoToken(login, token);
    }

    public static TheoryData<int, string, string, GateOutcome> CredentialErrors() => new()
    {
        { 401, """{"code":"unauthorized","message":"token 缺失或不匹配。"}""", "application/json", GateOutcome.TokenRejected },
        { 429, """{"code":"too_many_requests","message":"失败次数过多。"}""", "application/json", GateOutcome.TokenRejected },
        { 404, """{"code":"not_found","message":"接口不存在。"}""", "application/json", GateOutcome.GateDisabled },
        { 503, """{"code":"service_unavailable","message":"未就绪。"}""", "application/json", GateOutcome.NotReady },
        { 401, """{"code":"invalid_credentials","message":"账号或密码错误。"}""", "application/json", GateOutcome.Failed },
        { 400, """{"code":"invalid_request","message":"请求字段无效。","fieldErrors":{"loginId":"账号不能为空。"}}""", "application/json", GateOutcome.Failed },
        { 400, """{"code":"invalid_request","message":"请求字段无效。"}""", "application/json", GateOutcome.Failed },
        { 409, """{"code":"account_exists","message":"账号已存在。"}""", "application/json", GateOutcome.Failed },
        { 500, """{"code":"internal_error","message":"服务端内部错误详情。"}""", "application/json", GateOutcome.InvalidResponse },
        { 418, """{"code":"teapot","message":"其他。"}""", "application/json", GateOutcome.InvalidResponse },
        { 401, """{"code":"invalid_request","message":"码与状态不符。"}""", "application/json", GateOutcome.InvalidResponse },
        { 404, "<html>not found</html>", "text/html", GateOutcome.InvalidResponse },
        { 401, "Unauthorized", "text/plain", GateOutcome.InvalidResponse },
        { 503, "", "application/json", GateOutcome.InvalidResponse },
        { 400, """{"code":"invalid_request"}""", "application/json", GateOutcome.InvalidResponse },
    };

    [Theory]
    [MemberData(nameof(CredentialErrors))]
    public async Task Register_and_login_errors_are_classified_by_status_and_code_together(
        int statusCode,
        string body,
        string contentType,
        GateOutcome expected)
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Respond(statusCode, body, contentType));
        using var client = Create(server.BaseUri, token);

        var registered = await client.RegisterAsync(Login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);
        var loggedIn = await client.LoginAsync(Login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        foreach (var result in new[] { (object)registered, loggedIn })
        {
            var (outcome, error, httpStatus, message) = result switch
            {
                GateResult<RegisterResponse> r => (r.Outcome, r.Error, r.HttpStatus, r.Message),
                GateResult<LoginResponse> l => (l.Outcome, l.Error, l.HttpStatus, l.Message),
                _ => throw new InvalidOperationException(),
            };
            Assert.Equal(expected, outcome);
            Assert.Equal(statusCode, httpStatus);
            if (expected == GateOutcome.InvalidResponse)
            {
                Assert.Null(error);
                Assert.Equal(GateClientMessages.InvalidResponse, message);
            }
            else
            {
                var parsed = JsonSerializer.Deserialize<JsonElement>(body);
                Assert.NotNull(error);
                Assert.Equal(parsed.GetProperty("code").GetString(), error.Code);
                Assert.Equal(parsed.GetProperty("message").GetString(), error.Message);
            }
        }

        Assert.Null(registered.Value);
        Assert.Null(loggedIn.Value);
        AssertNoToken(registered, token);
        AssertNoToken(loggedIn, token);
    }

    [Fact]
    public async Task Invalid_request_field_errors_are_passed_through()
    {
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Respond(
            400,
            """{"code":"invalid_request","message":"请求字段无效。","fieldErrors":{"password":"密码不能为空。"}}"""));
        using var client = Create(server.BaseUri, TestTokens.Create());

        var result = await client.RegisterAsync(Login, new CredentialsRequest("player", string.Empty), CancellationToken.None);

        Assert.Equal(GateOutcome.Failed, result.Outcome);
        Assert.Equal("密码不能为空。", result.Error!.FieldErrors!["password"]);
    }

    [Theory]
    [InlineData(200, "register")]
    [InlineData(201, "login")]
    [InlineData(201, "malformed-register")]
    [InlineData(200, "malformed-login")]
    public async Task A_success_with_the_wrong_status_or_body_is_an_invalid_response(int statusCode, string operation)
    {
        var token = TestTokens.Create();
        var body = operation switch
        {
            "register" => """{"loginId":"player"}""",
            "login" => LoginJson(),
            _ => """{"unexpected":true}""",
        };
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Respond(statusCode, body));
        using var client = Create(server.BaseUri, token);

        var outcome = operation.EndsWith("register", StringComparison.Ordinal)
            ? (await client.RegisterAsync(Login, new CredentialsRequest("player", "secret-1"), CancellationToken.None)).Outcome
            : (await client.LoginAsync(Login, new CredentialsRequest("player", "secret-1"), CancellationToken.None)).Outcome;

        Assert.Equal(GateOutcome.InvalidResponse, outcome);
    }

    [Fact]
    public async Task A_refused_connection_is_unreachable()
    {
        var token = TestTokens.Create();
        using var client = Create(Ports.ClosedLoopback(), token);

        var status = await client.GetStatusAsync(CancellationToken.None);
        var login = await client.LoginAsync(Login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        Assert.Equal(GateOutcome.Unreachable, status.Outcome);
        Assert.Equal(GateClientMessages.NetworkError, status.Message);
        Assert.Null(status.HttpStatus);
        Assert.Equal(GateOutcome.Unreachable, login.Outcome);
        Assert.Equal(GateClientMessages.NetworkError, login.Message);
        AssertNoToken(status, token);
        AssertNoToken(login, token);
    }

    [Fact]
    public async Task A_hanging_server_times_out_as_unreachable()
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Hang());
        using var client = Create(server.BaseUri, token, TimeSpan.FromSeconds(1));

        var started = DateTime.UtcNow;
        var status = await client.GetStatusAsync(CancellationToken.None);
        var register = await client.RegisterAsync(Login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);
        server.SetHandler(ScriptedServer.HangInBody());
        var bodyHang = await client.GetStatusAsync(CancellationToken.None);

        Assert.Equal(GateOutcome.Unreachable, status.Outcome);
        Assert.Equal(GateClientMessages.Timeout, status.Message);
        Assert.Equal(GateOutcome.Unreachable, register.Outcome);
        Assert.Equal(GateClientMessages.Timeout, register.Message);
        Assert.Equal(GateOutcome.Unreachable, bodyHang.Outcome);
        Assert.Equal(GateClientMessages.Timeout, bodyHang.Message);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(9));
        AssertNoToken(status, token);
        AssertNoToken(register, token);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_a_timeout()
    {
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Hang());
        using var client = Create(server.BaseUri, TestTokens.Create(), TimeSpan.FromSeconds(30));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetStatusAsync(cancellation.Token));
    }

    [Theory]
    [InlineData("//evil.example.test/api/gate/v1")]
    [InlineData("/\\evil.example.test/api")]
    [InlineData("https://evil.example.test/api")]
    [InlineData("api/gate/v1")]
    [InlineData("/api/gate/v1?x=1")]
    [InlineData("/api/gate/v1#x")]
    public async Task A_login_prefix_that_could_leave_the_configured_server_is_refused_before_sending(string login)
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Respond(200, LoginJson()));
        using var client = Create(server.BaseUri, token);

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => client.LoginAsync(login, new CredentialsRequest("player", "secret-1"), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(
            () => client.RegisterAsync(login, new CredentialsRequest("player", "secret-1"), CancellationToken.None));

        Assert.Empty(server.Requests);
        Assert.DoesNotContain(token, exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Against_the_mock_server_status_register_and_login_succeed()
    {
        var token = TestTokens.Create();
        await using var server = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = token,
            PvfSha256 = new string('b', 64),
        });
        using var client = Create(server.BaseUri, token);

        var status = await client.GetStatusAsync(CancellationToken.None);
        var login = status.Value!.Login!;
        var registered = await client.RegisterAsync(login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);
        var again = await client.RegisterAsync(login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);
        var wrongPassword = await client.LoginAsync(login, new CredentialsRequest("player", "wrong"), CancellationToken.None);
        var loggedIn = await client.LoginAsync(login, new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        Assert.Equal(GateOutcome.Ok, status.Outcome);
        Assert.Equal(GateOutcome.Ok, registered.Outcome);
        Assert.Equal("player", registered.Value!.LoginId);
        Assert.Equal(GateOutcome.Failed, again.Outcome);
        Assert.Equal("account_exists", again.Error!.Code);
        Assert.Equal(GateOutcome.Failed, wrongPassword.Outcome);
        Assert.Equal("invalid_credentials", wrongPassword.Error!.Code);
        Assert.Equal(GateOutcome.Ok, loggedIn.Outcome);
        Assert.Equal(32, loggedIn.Value!.Ticket.Length);
        Assert.All(server.Requests, request => Assert.True(request.AuthorizationValid));
        AssertNoToken(status, token);
        AssertNoToken(loggedIn, token);
    }

    [Theory]
    [InlineData(MockGameServerMode.Unauthorized, GateOutcome.TokenRejected, GateOutcome.TokenRejected)]
    [InlineData(MockGameServerMode.RateLimited, GateOutcome.TokenRejected, GateOutcome.TokenRejected)]
    [InlineData(MockGameServerMode.GateDisabled, GateOutcome.GateDisabled, GateOutcome.GateDisabled)]
    [InlineData(MockGameServerMode.NotReady, GateOutcome.NotReady, GateOutcome.NotReady)]
    [InlineData(MockGameServerMode.Invalid, GateOutcome.InvalidResponse, GateOutcome.Ok)]
    [InlineData(MockGameServerMode.Down, GateOutcome.Unreachable, GateOutcome.Unreachable)]
    public async Task Against_the_mock_server_each_mode_maps_to_its_outcome(
        MockGameServerMode mode,
        GateOutcome statusOutcome,
        GateOutcome loginOutcome)
    {
        var token = TestTokens.Create();
        await using var server = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = token,
            PvfSha256 = new string('b', 64),
        });
        server.AddAccount("player", "secret-1");
        server.SetMode(mode);
        using var client = Create(server.BaseUri, token);

        var status = await client.GetStatusAsync(CancellationToken.None);
        var login = await client.LoginAsync(MockGameServer.LoginPrefix, new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        Assert.Equal(statusOutcome, status.Outcome);
        Assert.Equal(loginOutcome, login.Outcome);
        AssertNoToken(status, token);
        AssertNoToken(login, token);
    }

    [Fact]
    public async Task A_wrong_token_is_rejected_by_the_mock_server()
    {
        await using var server = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = TestTokens.Create(),
            PvfSha256 = new string('b', 64),
        });
        var wrong = TestTokens.Create();
        using var client = Create(server.BaseUri, wrong);

        var status = await client.GetStatusAsync(CancellationToken.None);
        var login = await client.LoginAsync(MockGameServer.LoginPrefix, new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        Assert.Equal(GateOutcome.TokenRejected, status.Outcome);
        Assert.Equal(GateOutcome.TokenRejected, login.Outcome);
        Assert.Equal("unauthorized", login.Error!.Code);
        AssertNoToken(login, wrong);
    }

    internal static IGateClient Create(Uri baseUrl, string token, TimeSpan? timeout = null) =>
        GateClientFactory.Create(new StandaloneConfiguration(baseUrl, token), timeout ?? TimeSpan.FromSeconds(5));

    internal static void AssertNoToken<T>(GateResult<T> result, string token)
        where T : class
    {
        Assert.DoesNotContain(token, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(token, result.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(token, result.Error?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    private static string LoginJson() =>
        JsonSerializer.Serialize(new
        {
            mId = "100001",
            ticket = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)),
            expiresAtUtc = "2030-01-01T00:00:00+00:00",
            channel = new { host = "127.0.0.1", port = 7001 },
        });

    private static void AssertCredentialsBody(string body)
    {
        using var json = JsonDocument.Parse(body);
        Assert.Equal("player", json.RootElement.GetProperty("loginId").GetString());
        Assert.Equal("secret-1", json.RootElement.GetProperty("password").GetString());
    }
}
