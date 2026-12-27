using System.Net;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>网关 v2 客户端：路径、状态一致性、<c>no_version</c>、错误映射与 v1 一致的登录注册请求形状。</summary>
public sealed class GatewayClientTests
{
    [Theory]
    [InlineData("""{"status":"ready","server":{"launch":"a21","channel":{"host":"203.0.113.7","port":7001},"registration":true}}""")]
    [InlineData("""{"status":"maintenance"}""")]
    [InlineData("""{"status":"unavailable","reason":"server"}""")]
    [InlineData("""{"status":"unavailable","reason":"pvf"}""")]
    public async Task ConsistentStatusIsReturned(string body)
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(HttpStatusCode.OK, body));
        using var client = handler.CreateClient();

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.Equal(200, result.HttpStatus);
        Assert.Equal("/root/api/launcher/v2/status", Assert.Single(handler.Requests).PathAndQuery);
        if (result.Value!.Status == GatewayStates.Ready)
        {
            Assert.Equal("a21", result.Value.Server!.Launch);
            Assert.Equal(new ChannelEndpoint("203.0.113.7", 7001), result.Value.Server.Channel);
            Assert.True(result.Value.Server.Registration);
        }
    }

    [Theory]
    [InlineData("""{"status":"ready"}""")]
    [InlineData("""{"status":"ready","server":null}""")]
    [InlineData("""{"status":"ready","server":{"launch":"a21","channel":{"host":"","port":7001},"registration":true}}""")]
    [InlineData("""{"status":"ready","server":{"launch":"a21","channel":{"host":"h","port":0},"registration":true}}""")]
    [InlineData("""{"status":"ready","server":{"launch":"","channel":{"host":"h","port":7001},"registration":true}}""")]
    [InlineData("""{"status":"unavailable"}""")]
    [InlineData("""{"status":"unavailable","reason":"disk"}""")]
    [InlineData("""{"status":"sleeping"}""")]
    [InlineData("""{"status":"READY","server":{"launch":"a21","channel":{"host":"h","port":7001},"registration":true}}""")]
    [InlineData("""{"reason":"server"}""")]
    [InlineData("{")]
    public async Task InconsistentStatusIsInvalidResponse(string body)
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(HttpStatusCode.OK, body));
        using var client = handler.CreateClient();

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Null(result.Value);
        Assert.Equal("invalid_response", result.ErrorCode);
        Assert.Equal("服务器返回了无法识别的响应。", result.Message);
    }

    [Fact]
    public async Task ManifestsAreReturnedVerbatim()
    {
        const string content = "{\n  \"version\": \"1.0\",\n  \"signature\": \"x\"\n}";
        const string launcher = "{ \"version\" : \"2.0\" }";
        var handler = new StubGatewayHandler(request => StubGatewayHandler.Json(
            HttpStatusCode.OK,
            request.RequestUri!.AbsolutePath.EndsWith("/content", StringComparison.Ordinal) ? content : launcher));
        using var client = handler.CreateClient();

        var contentResult = await client.GetContentManifestJsonAsync(CancellationToken.None);
        var launcherResult = await client.GetLauncherManifestJsonAsync(CancellationToken.None);

        Assert.Equal(content, contentResult.Value);
        Assert.Equal(launcher, launcherResult.Value);
        Assert.Equal(
            ["/root/api/launcher/v2/content", "/root/api/launcher/v2/launcher"],
            handler.Requests.Select(request => request.PathAndQuery));
    }

    [Fact]
    public async Task NoVersionIsAnErrorCodeNotAnException()
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.NoVersion());
        using var client = handler.CreateClient();

        var content = await client.GetContentManifestJsonAsync(CancellationToken.None);
        var launcher = await client.GetLauncherManifestJsonAsync(CancellationToken.None);

        foreach (var result in new[] { content, launcher })
        {
            Assert.False(result.Succeeded);
            Assert.Null(result.Value);
            Assert.Equal(ApiErrorCodes.NoVersion, result.ErrorCode);
            Assert.Equal("还没有有效的游戏版本。", result.Message);
            Assert.Equal(404, result.HttpStatus);
        }
    }

    [Fact]
    public async Task EmptyManifestBodyIsInvalidResponse()
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(HttpStatusCode.OK, "  "));
        using var client = handler.CreateClient();

        var result = await client.GetContentManifestJsonAsync(CancellationToken.None);

        Assert.Equal("invalid_response", result.ErrorCode);
    }

    [Fact]
    public async Task NetworkErrorAndTimeoutAreMappedLikeV1AndRetryable()
    {
        var calls = 0;
        var handler = new StubGatewayHandler(_ => ++calls switch
        {
            1 => throw new HttpRequestException("network"),
            2 => throw new TaskCanceledException("timeout"),
            _ => StubGatewayHandler.Json(HttpStatusCode.OK, """{"status":"maintenance"}"""),
        });
        using var client = handler.CreateClient();

        var network = await client.GetStatusAsync(CancellationToken.None);
        var timeout = await client.GetStatusAsync(CancellationToken.None);
        var recovered = await client.GetStatusAsync(CancellationToken.None);

        Assert.Equal("network_error", network.ErrorCode);
        Assert.Equal("无法连接服务器，请检查网络后重试。", network.Message);
        Assert.Null(network.HttpStatus);
        Assert.Equal("request_timeout", timeout.ErrorCode);
        Assert.Equal("连接服务器超时，请重试。", timeout.Message);
        Assert.True(recovered.Succeeded);
    }

    [Fact]
    public async Task OperationTimeoutCoversStalledBody()
    {
        var handler = new StubGatewayHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledStream()),
        });
        using var client = handler.CreateClient(TimeSpan.FromMilliseconds(150));
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var result = await client.GetContentManifestJsonAsync(watchdog.Token);

        Assert.False(watchdog.IsCancellationRequested);
        Assert.Equal("request_timeout", result.ErrorCode);
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(HttpStatusCode.OK, """{"status":"maintenance"}"""));
        using var client = handler.CreateClient();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetStatusAsync(cancellation.Token));
    }

    [Fact]
    public async Task RedirectIsNotFollowed()
    {
        var handler = new StubGatewayHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
            response.Headers.Location = new Uri("https://elsewhere.example/capture");
            return response;
        });
        using var client = handler.CreateClient();

        var result = await client.LoginAsync("player", "secret", CancellationToken.None);

        Assert.Equal("redirect_not_allowed", result.ErrorCode);
        Assert.Equal(307, result.HttpStatus);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task MalformedErrorBodyIsSafeRequestFailed()
    {
        var handler = new StubGatewayHandler(_ =>
            StubGatewayHandler.Json(HttpStatusCode.BadGateway, "<html>secret internals</html>", "text/html"));
        using var client = handler.CreateClient();

        var result = await client.GetNoticesAsync(CancellationToken.None);

        Assert.Equal("request_failed", result.ErrorCode);
        Assert.Equal(502, result.HttpStatus);
        Assert.DoesNotContain("secret", result.Message!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, true)]
    [InlineData(HttpStatusCode.OK, false)]
    public async Task ChangePasswordRequiresNoContent(HttpStatusCode status, bool success)
    {
        var handler = new StubGatewayHandler(_ => new HttpResponseMessage(status));
        using var client = handler.CreateClient();
        var change = new PasswordChangeRequest("player", "secret-1", "secret-2");

        var result = await client.ChangePasswordAsync(change, CancellationToken.None);

        Assert.Equal(success, result.Succeeded);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/root/api/launcher/v2/password", request.PathAndQuery);
        Assert.Equal(change, JsonSerializer.Deserialize<PasswordChangeRequest>(request.Body!, ContractJson.Options));
    }

    [Fact]
    public async Task LoginAndRegisterPostOnlyCredentialsLikeV1()
    {
        var handler = new StubGatewayHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/login", StringComparison.Ordinal)
            ? StubGatewayHandler.Json(
                HttpStatusCode.OK,
                """{"mId":"123456","ticket":"0123456789ABCDEF","expiresAtUtc":"2026-09-10T12:34:56Z","channel":{"host":"203.0.113.10","port":7001}}""")
            : StubGatewayHandler.Json(HttpStatusCode.Created, """{"loginId":"player"}"""));
        using var client = handler.CreateClient();

        var login = await client.LoginAsync("player", "pw-sentinel", CancellationToken.None);
        var register = await client.RegisterAsync("player", "pw-sentinel", CancellationToken.None);

        Assert.Equal("123456", login.Value!.MId);
        Assert.Equal("0123456789ABCDEF", login.Value.Ticket);
        Assert.Equal(DateTimeOffset.Parse("2026-09-10T12:34:56Z", System.Globalization.CultureInfo.InvariantCulture), login.Value.ExpiresAtUtc);
        Assert.Equal(new ChannelEndpoint("203.0.113.10", 7001), login.Value.Channel);
        Assert.Equal("player", register.Value!.LoginId);
        Assert.Equal(201, register.HttpStatus);
        Assert.Equal(
            ["/root/api/launcher/v2/login", "/root/api/launcher/v2/register"],
            handler.Requests.Select(request => request.PathAndQuery));
        foreach (var request in handler.Requests)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            using var body = JsonDocument.Parse(request.Body!);
            Assert.Equal(
                ["loginId", "password"],
                body.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal("player", body.RootElement.GetProperty("loginId").GetString());
            Assert.Equal("pw-sentinel", body.RootElement.GetProperty("password").GetString());
        }
    }

    [Fact]
    public async Task ForwardedErrorKeepsCodeMessageAndFieldErrors()
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(
            HttpStatusCode.BadRequest,
            """{"code":"invalid_request","message":"invalid","fieldErrors":{"loginId":"bad login"}}"""));
        using var client = handler.CreateClient();

        var result = await client.RegisterAsync("bad", "pw", CancellationToken.None);

        Assert.Null(result.Value);
        Assert.Equal("invalid_request", result.ErrorCode);
        Assert.Equal("invalid", result.Message);
        Assert.Equal("bad login", result.FieldErrors!["loginId"]);
        Assert.Equal(400, result.HttpStatus);
    }

    [Fact]
    public async Task MaintenanceRejectionIsAnErrorCode()
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(
            HttpStatusCode.ServiceUnavailable,
            """{"code":"maintenance","message":"服务器维护中"}"""));
        using var client = handler.CreateClient();

        var result = await client.LoginAsync("player", "pw", CancellationToken.None);

        Assert.Equal(ApiErrorCodes.Maintenance, result.ErrorCode);
        Assert.Equal(503, result.HttpStatus);
    }

    [Fact]
    public async Task NoticesEventsAndChangelogUseV2Paths()
    {
        var handler = new StubGatewayHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/notices", StringComparison.Ordinal) => StubGatewayHandler.Json(
                HttpStatusCode.OK,
                """[{"id":1,"title":"t","body":"b","publishedAt":"2026-11-01T00:00:00Z"}]"""),
            var path when path.EndsWith("/events", StringComparison.Ordinal) => StubGatewayHandler.Json(
                HttpStatusCode.OK,
                """[{"id":2,"name":"n","summary":"s","carousel":true}]"""),
            _ => StubGatewayHandler.Json(
                HttpStatusCode.OK,
                """{"items":[{"kind":"content","version":"1.0","addedAt":"2026-11-01T00:00:00Z","notes":"x"}],"page":2,"pageSize":5,"total":6}"""),
        });
        using var client = handler.CreateClient();

        var notices = await client.GetNoticesAsync(CancellationToken.None);
        var events = await client.GetEventsAsync(CancellationToken.None);
        var changelog = await client.GetChangelogAsync(2, 5, CancellationToken.None);

        Assert.Equal("t", Assert.Single(notices.Value!).Title);
        Assert.True(Assert.Single(events.Value!).Carousel);
        Assert.Equal(6, changelog.Value!.Total);
        Assert.Equal(
            ["/root/api/launcher/v2/notices", "/root/api/launcher/v2/events", "/root/api/launcher/v2/changelog?page=2&pageSize=5"],
            handler.Requests.Select(request => request.PathAndQuery));
    }

    [Theory]
    [InlineData("[null]")]
    [InlineData("""[{"id":1,"title":"t"}]""")]
    [InlineData("{}")]
    public async Task MalformedListIsInvalidResponse(string body)
    {
        var handler = new StubGatewayHandler(_ => StubGatewayHandler.Json(HttpStatusCode.OK, body));
        using var client = handler.CreateClient();

        var result = await client.GetNoticesAsync(CancellationToken.None);

        Assert.Equal("invalid_response", result.ErrorCode);
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
