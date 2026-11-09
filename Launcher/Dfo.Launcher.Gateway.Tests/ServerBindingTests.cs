using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>AC-012：绑定与轮询。</summary>
public sealed class ServerBindingTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    private ServerBindingService Binding => this.host.Get<ServerBindingService>();

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task ProbeHealthyServerIsOk()
    {
        var result = await this.Binding.ProbeAsync(this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.Ok, result.Outcome);
        Assert.Equal(TestData.Pvf, result.Status!.PvfSha256);
        Assert.Null(this.Binding.GetBinding());
    }

    [Fact]
    public async Task BindHealthyServerSavesBindingAndHealthySnapshot()
    {
        var result = await this.Binding.BindAsync(" 测试服 ", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.Ok, result.Outcome);
        var binding = this.Binding.GetBinding()!;
        Assert.Equal("测试服", binding.Name);
        Assert.Equal(this.host.Server.BaseUri.AbsoluteUri, binding.Address);
        Assert.Equal(this.host.Clock.GetUtcNow(), binding.BoundAt);
        var snapshot = this.Binding.GetSnapshot()!;
        Assert.Equal(ServerHealth.Healthy, snapshot.Health);
        Assert.Equal(result.Json, snapshot.LastSuccessJson);
        Assert.Equal(this.host.Clock.GetUtcNow(), snapshot.LastSuccessAt);
        var audit = Assert.Single(this.host.Get<AuditService>().List().Items);
        Assert.Equal(AuditActions.ServerBind, audit.Action);
        Assert.DoesNotContain(GatewayTestHost.Token, audit.Target, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongTokenIsTokenRejectedAndNotSaved()
    {
        var result = await this.Binding.BindAsync("测试服", this.host.Server.BaseUri.ToString(), "wrong-token-0000");

        Assert.Equal(ServerProbeOutcome.TokenRejected, result.Outcome);
        this.AssertNothingSaved();
    }

    [Fact]
    public async Task ServerReturning401IsTokenRejected()
    {
        this.host.Server.SetMode(MockGameServerMode.Unauthorized);

        var result = await this.Binding.BindAsync("测试服", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.TokenRejected, result.Outcome);
        this.AssertNothingSaved();
    }

    [Theory]
    [InlineData(MockGameServerMode.RateLimited, ServerProbeOutcome.TokenRejected, ServerProbeResult.TokenRateLimitedDetail)]
    [InlineData(MockGameServerMode.NotReady, ServerProbeOutcome.NotReady, ServerProbeResult.NotReadyDetail)]
    [InlineData(MockGameServerMode.GateDisabled, ServerProbeOutcome.NotAServer, ServerProbeResult.GateDisabledDetail)]
    public async Task GateRefusalsAreClassified(MockGameServerMode mode, ServerProbeOutcome outcome, string detail)
    {
        this.host.Server.SetMode(mode);

        var result = await this.Binding.BindAsync("测试服", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(detail, result.Detail);
        this.AssertNothingSaved();
    }

    [Theory]
    [InlineData(MockGameServerMode.RateLimited, ServerProbeResult.TokenRateLimitedDetail)]
    [InlineData(MockGameServerMode.NotReady, ServerProbeResult.NotReadyDetail)]
    [InlineData(MockGameServerMode.GateDisabled, ServerProbeResult.GateDisabledDetail)]
    public async Task PollingGateRefusalsAreInvalidWithTheirReason(MockGameServerMode mode, string detail)
    {
        await this.host.BindAsync();
        var successJson = this.Binding.GetSnapshot()!.LastSuccessJson;

        this.host.Server.SetMode(mode);
        var snapshot = (await this.host.RefreshAsync())!;

        Assert.Equal(ServerHealth.Invalid, snapshot.Health);
        Assert.Equal(detail, snapshot.HealthDetail);
        Assert.Equal(successJson, snapshot.LastSuccessJson);
    }

    [Fact]
    public async Task InvalidContentIsNotAServer()
    {
        this.host.Server.SetMode(MockGameServerMode.Invalid);

        var result = await this.Binding.BindAsync("测试服", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.NotAServer, result.Outcome);
        Assert.Contains("pvfSha256", result.Detail, StringComparison.Ordinal);
        this.AssertNothingSaved();
    }

    [Fact]
    public async Task OtherHttpServiceIsNotAServer()
    {
        // mock CDN 不认识状态接口路径，返回 404。
        var empty = Directory.CreateTempSubdirectory("dfo-gateway-cdn-");
        ServerProbeResult result;
        await using (var cdn = await MockCdn.StartAsync(empty.FullName))
        {
            result = await this.Binding.BindAsync("测试服", cdn.BaseUri.ToString(), GatewayTestHost.Token);
        }

        empty.Delete(recursive: true);

        Assert.Equal(ServerProbeOutcome.NotAServer, result.Outcome);
        Assert.Equal(ServerProbeResult.GateDisabledDetail, result.Detail);
        this.AssertNothingSaved();
    }

    [Fact]
    public async Task DownServerIsUnreachable()
    {
        this.host.Server.SetMode(MockGameServerMode.Down);

        var result = await this.Binding.BindAsync("测试服", this.host.Server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.Unreachable, result.Outcome);
        this.AssertNothingSaved();
    }

    [Fact]
    public async Task EmptyPortIsUnreachable()
    {
        var result = await this.Binding.BindAsync("测试服", $"127.0.0.1:{GatewayTestHost.FreePort()}", GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.Unreachable, result.Outcome);
        this.AssertNothingSaved();
    }

    [Fact]
    public async Task FailedRebindKeepsExistingBinding()
    {
        await this.host.BindAsync();
        var before = this.Binding.GetBinding();

        var result = await this.Binding.BindAsync("另一台", $"127.0.0.1:{GatewayTestHost.FreePort()}", GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.Unreachable, result.Outcome);
        Assert.Equal(before, this.Binding.GetBinding());
    }

    [Fact]
    public async Task RebindReplacesBindingAndSnapshot()
    {
        await this.host.BindAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);
        await this.host.RefreshAsync();
        await using var other = await MockGameServer.StartAsync(new MockGameServerOptions
        {
            Token = "other-token-abcdefgh",
            PvfSha256 = TestData.OtherPvf,
        });
        this.host.Clock.Advance(TimeSpan.FromMinutes(5));

        var result = await this.Binding.BindAsync("新服", other.BaseUri.ToString(), "other-token-abcdefgh");

        Assert.Equal(ServerProbeOutcome.Ok, result.Outcome);
        var binding = this.Binding.GetBinding()!;
        Assert.Equal("新服", binding.Name);
        Assert.Equal(other.BaseUri.AbsoluteUri, binding.Address);
        Assert.Equal("••••efgh", binding.TokenMask);
        var snapshot = this.Binding.GetSnapshot()!;
        Assert.Equal(ServerHealth.Healthy, snapshot.Health);
        Assert.Equal(TestData.OtherPvf, snapshot.LastSuccess!.PvfSha256);

        await this.host.RefreshAsync();
        Assert.Equal(ServerHealth.Healthy, this.Binding.GetSnapshot()!.Health);
        Assert.Equal(2, this.host.Get<AuditService>().List().Items.Count(entry => entry.Action == AuditActions.ServerBind));
    }

    [Fact]
    public async Task GetBindingDoesNotExposeToken()
    {
        await this.host.BindAsync();

        var binding = this.Binding.GetBinding()!;

        Assert.Equal("••••6789", binding.TokenMask);
        Assert.DoesNotContain(GatewayTestHost.Token, binding.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(
            GatewayTestHost.Token,
            System.Text.Json.JsonSerializer.Serialize(binding),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidAddressOrTokenIsAValidationError()
    {
        await Assert.ThrowsAsync<GatewayValidationException>(() => this.Binding.ProbeAsync("http://a/b", GatewayTestHost.Token));
        await Assert.ThrowsAsync<GatewayValidationException>(() => this.Binding.ProbeAsync("127.0.0.1:1", "has space"));
        await Assert.ThrowsAsync<GatewayValidationException>(() => this.Binding.BindAsync(" ", "127.0.0.1:1", GatewayTestHost.Token));
        Assert.Equal(0, this.host.Server.StatusRequestCount);
    }

    [Fact]
    public async Task PollingFollowsMockMode()
    {
        await this.host.BindAsync();
        var successJson = this.Binding.GetSnapshot()!.LastSuccessJson;
        var successAt = this.Binding.GetSnapshot()!.LastSuccessAt;

        this.host.Clock.Advance(TimeSpan.FromSeconds(10));
        this.host.Server.SetMode(MockGameServerMode.Unauthorized);
        var unauthorized = (await this.host.RefreshAsync())!;
        Assert.Equal(ServerHealth.Invalid, unauthorized.Health);
        Assert.Equal("token 被拒（401）", unauthorized.HealthDetail);
        Assert.Equal(this.host.Clock.GetUtcNow(), unauthorized.LastPolledAt);

        this.host.Server.SetMode(MockGameServerMode.Invalid);
        var invalid = (await this.host.RefreshAsync())!;
        Assert.Equal(ServerHealth.Invalid, invalid.Health);
        Assert.Contains("pvfSha256", invalid.HealthDetail, StringComparison.Ordinal);

        this.host.Server.SetMode(MockGameServerMode.Down);
        var down = (await this.host.RefreshAsync())!;
        Assert.Equal(ServerHealth.Unreachable, down.Health);
        Assert.False(string.IsNullOrEmpty(down.HealthDetail));

        // 不健康期间保留最后一次成功的内容与时间。
        foreach (var snapshot in new[] { unauthorized, invalid, down })
        {
            Assert.Equal(successJson, snapshot.LastSuccessJson);
            Assert.Equal(successAt, snapshot.LastSuccessAt);
            Assert.NotNull(snapshot.LastSuccess);
        }

        this.host.Clock.Advance(TimeSpan.FromSeconds(10));
        this.host.Server.SetMode(MockGameServerMode.Healthy);
        var healthy = (await this.host.RefreshAsync())!;
        Assert.Equal(ServerHealth.Healthy, healthy.Health);
        Assert.Null(healthy.HealthDetail);
        Assert.Equal(this.host.Clock.GetUtcNow(), healthy.LastSuccessAt);
    }

    [Fact]
    public async Task PollingStoresNewSuccessContent()
    {
        await this.host.BindAsync();
        this.host.Server.SetPvf(TestData.OtherPvf);

        var snapshot = (await this.host.RefreshAsync())!;

        Assert.Equal(TestData.OtherPvf, snapshot.LastSuccess!.PvfSha256);
        Assert.Contains(TestData.OtherPvf, snapshot.LastSuccessJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefreshWhenUnboundDoesNothing()
    {
        Assert.Null(await this.host.RefreshAsync());
        Assert.Equal(0, this.host.Server.StatusRequestCount);
    }

    [Fact]
    public async Task PollerCallsStatusEndpointWithBearerToken()
    {
        await this.host.BindAsync();
        var before = this.host.Server.StatusRequestCount;

        var snapshot = await this.host.RefreshAsync();

        Assert.Equal(before + 1, this.host.Server.StatusRequestCount);
        Assert.Equal(ServerHealth.Healthy, snapshot!.Health);
    }

    private void AssertNothingSaved()
    {
        Assert.Null(this.Binding.GetBinding());
        Assert.Null(this.Binding.GetSnapshot());
        Assert.Empty(this.host.Get<AuditService>().List().Items);
    }
}
