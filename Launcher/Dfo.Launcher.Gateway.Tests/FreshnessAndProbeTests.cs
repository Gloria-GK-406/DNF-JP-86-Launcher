using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>
/// TASK-04 评审带来的三项收紧：快照新鲜度（启动后首次轮询前、轮询卡住）、状态接口只接受 200、
/// 能连上但回的不是 HTTP 判为无效。
/// </summary>
public sealed class FreshnessAndProbeTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private GatewayTestHost host = null!;

    private ServerBindingService Binding => this.host.Get<ServerBindingService>();

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    // ---- 1. 快照新鲜度：纯函数 ----

    [Fact]
    public void NotPolledSinceStartIsUnreachableButKeepsLastSuccess()
    {
        var state = HealthyState(Now);

        var effective = ServerFreshness.Apply(state, polledSinceStart: false, Now, Interval);

        Assert.Equal(ServerHealth.Unreachable, effective.Snapshot!.Health);
        Assert.Equal(ServerFreshness.NotPolledDetail, effective.Snapshot.HealthDetail);
        Assert.Equal(state.Snapshot!.LastSuccess, effective.Snapshot.LastSuccess);
        Assert.Equal(state.Snapshot.LastPolledAt, effective.Snapshot.LastPolledAt);
        Assert.Equal(state.Binding, effective.Binding);
    }

    [Fact]
    public void ExactlyThreeIntervalsIsStillFresh()
    {
        var state = HealthyState(Now - (Interval * 3));

        Assert.Same(state, ServerFreshness.Apply(state, polledSinceStart: true, Now, Interval));
    }

    [Fact]
    public void MoreThanThreeIntervalsIsStalledPolling()
    {
        var state = HealthyState(Now - (Interval * 3) - TimeSpan.FromMilliseconds(1));

        var effective = ServerFreshness.Apply(state, polledSinceStart: true, Now, Interval);

        Assert.Equal(ServerHealth.Unreachable, effective.Snapshot!.Health);
        Assert.Contains("轮询卡住", effective.Snapshot.HealthDetail, StringComparison.Ordinal);
        Assert.Equal(state.Snapshot!.LastSuccessJson, effective.Snapshot.LastSuccessJson);
    }

    [Fact]
    public void UnboundStateIsUnchanged()
    {
        Assert.Same(ServerState.Unbound, ServerFreshness.Apply(ServerState.Unbound, polledSinceStart: false, Now, Interval));
    }

    [Fact]
    public void StaleUnhealthySnapshotBecomesUnreachable()
    {
        var healthy = HealthyState(Now - TimeSpan.FromHours(1));
        var state = healthy with { Snapshot = healthy.Snapshot! with { Health = ServerHealth.Invalid, HealthDetail = "token" } };

        var effective = ServerFreshness.Apply(state, polledSinceStart: true, Now, Interval);

        Assert.Equal(ServerHealth.Unreachable, effective.Snapshot!.Health);
    }

    // ---- 1. 快照新鲜度：端到端 ----

    [Fact]
    public async Task StatusIsNotReadyBeforeFirstPollAfterRestart()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Status(200));
        this.AddContent(TestData.Pvf);
        Assert.Equal(ServerProbeOutcome.Ok, (await this.Binding.BindAsync("脚本服", server.BaseUri.ToString(), GatewayTestHost.Token)).Outcome);
        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);

        // 重启后启动时的那次轮询卡在服务端，库里的快照仍是"健康"。
        server.SetHandler(async context =>
        {
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await ScriptedServer.Status(200)(context);
        });
        await this.host.RestartAsync();

        Assert.False(this.host.Get<ServerMonitor>().HasPolledSinceStart);
        Assert.Equal(ServerHealth.Healthy, this.Binding.GetSnapshot()!.Health);
        Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Server), await TestData.GetStatusAsync(this.host.Client));
        await this.host.LoginAsync();
        var view = await TestData.ReadJsonAsync(await this.host.Client.GetAsync("/admin/api/server"));
        Assert.Equal("unreachable", (string)view["health"]!);
        Assert.Equal(ServerFreshness.NotPolledDetail, (string)view["healthDetail"]!);
        Assert.Equal(TestData.Pvf, (string)view["lastSuccess"]!["pvfSha256"]!);

        release.SetResult();
        await this.host.RefreshAsync();

        Assert.True(this.host.Get<ServerMonitor>().HasPolledSinceStart);
        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    [Fact]
    public async Task StalledPollingMakesStatusUnavailableUntilNextPoll()
    {
        // 测试网关的轮询间隔是 3600 秒。
        this.AddContent(TestData.Pvf);
        await this.host.BindAsync();

        this.host.Clock.Advance(TimeSpan.FromSeconds(3 * 3600));
        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);

        this.host.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Server), await TestData.GetStatusAsync(this.host.Client));
        using (var forward = await this.host.Client.PostAsync(GatewayRoutes.Login, TestData.JsonContent(new { account = "a", password = "b" })))
        {
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, forward.StatusCode);
            Assert.Equal(ApiErrorCodes.ServerUnavailable, (await TestData.ReadErrorAsync(forward)).Code);
        }

        await this.host.LoginAsync();
        var view = await TestData.ReadJsonAsync(await this.host.Client.GetAsync("/admin/api/server"));
        Assert.Equal("unreachable", (string)view["health"]!);
        Assert.Contains("轮询卡住", (string)view["healthDetail"]!, StringComparison.Ordinal);

        await this.host.RefreshAsync();

        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    // ---- 2. 状态接口只接受 200 ----

    [Theory]
    [InlineData(201)]
    [InlineData(202)]
    [InlineData(203)]
    [InlineData(204)]
    public async Task Non200SuccessStatusIsNotAServer(int statusCode)
    {
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Status(statusCode));

        var result = await this.Binding.BindAsync("脚本服", server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.NotAServer, result.Outcome);
        Assert.Equal($"http {statusCode}", result.Detail);
        Assert.Null(this.Binding.GetBinding());
    }

    [Theory]
    [InlineData(201)]
    [InlineData(203)]
    public async Task PollingNon200SuccessStatusIsInvalid(int statusCode)
    {
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Status(200));
        this.AddContent(TestData.Pvf);
        Assert.Equal(ServerProbeOutcome.Ok, (await this.Binding.BindAsync("脚本服", server.BaseUri.ToString(), GatewayTestHost.Token)).Outcome);

        server.SetHandler(ScriptedServer.Status(statusCode));
        var snapshot = (await this.host.RefreshAsync())!;

        Assert.Equal(ServerHealth.Invalid, snapshot.Health);
        Assert.Equal($"http {statusCode}", snapshot.HealthDetail);
        Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Server), await TestData.GetStatusAsync(this.host.Client));
    }

    // ---- 3. 能连上但不是 HTTP → 无效；连不上 → 失联 ----

    [Fact]
    public async Task NonHttpResponseIsNotAServer()
    {
        await using var server = NonHttpServer.Start();

        var result = await this.Binding.ProbeAsync(server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.NotAServer, result.Outcome);
        Assert.Contains("不是 HTTP", result.Detail, StringComparison.Ordinal);
        Assert.Equal(ServerHealth.Invalid, ServerPoller.Classify(result, previous: null, Now).Health);
    }

    [Fact]
    public async Task ConnectionRefusedIsStillUnreachable()
    {
        var result = await this.Binding.ProbeAsync($"127.0.0.1:{GatewayTestHost.FreePort()}", GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.Unreachable, result.Outcome);
        Assert.Equal(ServerHealth.Unreachable, ServerPoller.Classify(result, previous: null, Now).Health);
    }

    [Fact]
    public async Task StatusTimeoutIsUnreachable()
    {
        // 测试宿主把 Gateway:ServerTimeoutSeconds 设为 3。
        await using var server = await ScriptedServer.StartAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));

        var result = await this.Binding.ProbeAsync(server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.Unreachable, result.Outcome);
        Assert.Equal("超时（3 秒）。", result.Detail);
        Assert.Equal(ServerHealth.Unreachable, ServerPoller.Classify(result, previous: null, Now).Health);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    public async Task OtherServerErrorsAreNotAServer(int statusCode)
    {
        await using var server = await ScriptedServer.StartAsync(ScriptedServer.Status(statusCode));

        var result = await this.Binding.ProbeAsync(server.BaseUri.ToString(), GatewayTestHost.Token);

        Assert.Equal(ServerProbeOutcome.NotAServer, result.Outcome);
        Assert.Equal($"http {statusCode}", result.Detail);
    }

    [Theory]
    [InlineData(HttpRequestError.InvalidResponse, true)]
    [InlineData(HttpRequestError.HttpProtocolError, true)]
    [InlineData(HttpRequestError.SecureConnectionError, true)]
    [InlineData(HttpRequestError.ConnectionError, false)]
    [InlineData(HttpRequestError.NameResolutionError, false)]
    [InlineData(HttpRequestError.ResponseEnded, false)]
    [InlineData(HttpRequestError.Unknown, false)]
    public void ConnectedButNotHttpClassification(HttpRequestError error, bool invalid)
    {
        Assert.Equal(invalid, GameServerClient.IsConnectedButNotHttp(error));
    }

    private void AddContent(string pvfSha256) =>
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", pvfSha256), "更新");

    private static ServerState HealthyState(DateTimeOffset polledAt)
    {
        var json = ScriptedServer.StatusJson(TestData.Pvf);
        return new ServerState(
            new ServerBinding("服", new Uri("http://127.0.0.1:1/"), GatewayTestHost.Token, polledAt),
            new ServerSnapshot
            {
                Health = ServerHealth.Healthy,
                LastPolledAt = polledAt,
                LastSuccessAt = polledAt,
                LastSuccessJson = json,
                LastSuccess = GameServerStatusValidator.Parse(json).Status,
            });
    }
}
