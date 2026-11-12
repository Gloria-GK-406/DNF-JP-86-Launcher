using System.Net;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.SelfUpdate;
using Dfo.Launcher.Updates.Tests.Updates;

namespace Dfo.Launcher.Updates.Tests.SelfUpdate;

/// <summary>
/// 私有存储桶上的安装包：自更新先向网关申请签名链接（<see cref="GatewayRoutes.LauncherDownload"/>），
/// 403 时重新申请；网关没有启用签发或没有这个接口时改用启动器配置里的直链。
/// </summary>
public sealed class SelfUpdateSignedLinkTests
{
    [Fact]
    public async Task PrivateBucketPackageIsDownloadedThroughSignedLink()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var files = SelfUpdateScenario.LauncherFiles("1.1.0", "bootstrapper 2");
        scenario.Publish("1.1.0", files);
        scenario.SignLinks();
        scenario.Handler.RequireQuery = true;
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var ready = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Equal(SelfUpdateScenario.Expected(files), SelfUpdateScenario.Files(scenario.AppDirectory("1.1.0")));
        Assert.Equal(["1.1.0"], scenario.LinkRequests.Select(request => request.Version));
        var requests = scenario.PackageRequests();
        Assert.NotEmpty(requests);
        Assert.All(requests, request => Assert.Equal("?sign=1", request.Query));
        Assert.All(requests, request => Assert.Equal(200, request.StatusCode));
    }

    [Fact]
    public async Task ForbiddenLinkIsRequestedAgain()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        scenario.SignLinks();
        scenario.Handler.RequireQuery = true;
        scenario.Handler.ForbidNext(1);
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var ready = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Equal(2, scenario.LinkRequests.Count);
        Assert.All(scenario.PackageRequests(), request => Assert.Equal("?sign=2", request.Query));
    }

    [Fact]
    public async Task LinkCloseToExpiryIsRequestedAgainBeforeResuming()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        var published = scenario.Publish("1.1.0");
        // 有效期短于提前量：每次请求前都重新申请。
        scenario.SignLinks(TimeSpan.FromSeconds(5));
        scenario.Handler.RequireQuery = true;
        scenario.Handler.BreakNextBodies(1, published.Manifest.Size / 2);
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var ready = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        var requests = scenario.PackageRequests();
        Assert.Equal(2, requests.Count);
        Assert.Equal("?sign=1", requests[0].Query);
        Assert.Null(requests[0].Range);
        Assert.Equal("?sign=2", requests[1].Query);
        Assert.NotNull(requests[1].Range);
    }

    [Theory]
    [InlineData(404, "download_signing_disabled")]
    [InlineData(409, "download_signing_disabled")]
    [InlineData(404, "not_found")]
    public async Task WithoutSigningTheConfiguredUrlIsUsed(int status, string code)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        scenario.LauncherLinks = (_, _) =>
            StubGatewayHandler.Json((HttpStatusCode)status, $$"""{"code":"{{code}}","message":"x"}""");
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var ready = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Single(scenario.LinkRequests);
        Assert.All(scenario.PackageRequests(), request => Assert.Equal(string.Empty, request.Query));
    }

    [Fact]
    public async Task OldGatewayWithoutTheRouteFallsBackToTheConfiguredUrl()
    {
        // 场景默认：签发接口回 404 not_found，与 1.0.1 之前的网关相同。
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var ready = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Contains(scenario.Gateway.Requests, request => request.PathAndQuery.EndsWith("/" + GatewayRoutes.LauncherDownload, StringComparison.Ordinal));
        Assert.All(scenario.PackageRequests(), request => Assert.Equal(string.Empty, request.Query));
    }

    [Fact]
    public async Task QuotaExceededFailsWithoutDownloading()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        scenario.LauncherLinks = (_, _) => StubGatewayHandler.Json(
            HttpStatusCode.TooManyRequests,
            """{"code":"download_quota_exceeded","message":"今天的下载额度已用完。"}""");
        var before = scenario.PointerBytes();
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var failed = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.Failed, failed.State);
        Assert.Equal(DownloadErrors.QuotaExceeded, failed.ErrorCode);
        Assert.Equal("今天的下载额度已用完。", failed.Message);
        Assert.True(failed.BlocksLogin);
        Assert.Single(scenario.LinkRequests);
        Assert.Empty(scenario.PackageRequests());
        Assert.Equal(before, scenario.PointerBytes());
    }

    [Fact]
    public async Task VersionChangedDropsTheTargetUntilTheNextCheck()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        scenario.LauncherLinks = (_, _) => StubGatewayHandler.Json(
            HttpStatusCode.Conflict,
            """{"code":"version_mismatch","message":"启动器版本已更新，请重新检查更新。"}""");
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var result = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.GatewayError, result.State);
        Assert.Equal(LauncherSelfUpdateErrors.VersionChanged, result.ErrorCode);
        Assert.False(result.BlocksLogin);
        Assert.Empty(scenario.PackageRequests());
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(null, CancellationToken.None));

        // 下次检查拿到新版本后照常准备。
        scenario.Publish("1.2.0");
        scenario.SignLinks();
        Assert.Equal(LauncherSelfUpdateState.UpdateRequired, (await updater.CheckAsync(CancellationToken.None)).State);
        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, (await updater.PrepareAsync(null, CancellationToken.None)).State);
        Assert.Equal("1.2.0", scenario.Pointer()!.Current);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"code":"internal_error","message":"网关内部错误。"}""")]
    [InlineData(HttpStatusCode.OK, """{"version":"1.1.0","url":"http://cdn.example.com/x.zip?sign=1","expiresAt":"2099-01-01T00:00:00Z"}""")]
    [InlineData(HttpStatusCode.OK, """{"version":"1.0.9","url":"https://cdn.example.com/x.zip?sign=1","expiresAt":"2099-01-01T00:00:00Z"}""")]
    public async Task UnusableLinkResponsesAreRetriedAndThenFail(HttpStatusCode status, string body)
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        scenario.LauncherLinks = (_, _) => StubGatewayHandler.Json(status, body);
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var failed = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.Failed, failed.State);
        Assert.Equal(LauncherSelfUpdateErrors.DownloadFailed, failed.ErrorCode);
        Assert.Equal(SelfUpdateScenario.NoDelays.Count + 1, scenario.LinkRequests.Count);
        Assert.Empty(scenario.PackageRequests());
    }

    [Fact]
    public async Task TransientLinkFailureIsRetried()
    {
        await using var scenario = await SelfUpdateScenario.StartAsync();
        scenario.Publish("1.1.0");
        var calls = 0;
        scenario.SignLinks();
        var sign = scenario.LauncherLinks!;
        scenario.LauncherLinks = (request, manifest) => Interlocked.Increment(ref calls) == 1
            ? StubGatewayHandler.Json(HttpStatusCode.ServiceUnavailable, """{"code":"http_503","message":"x"}""")
            : sign(request, manifest);
        scenario.Handler.RequireQuery = true;
        var updater = scenario.CreateUpdater();

        await updater.CheckAsync(CancellationToken.None);
        var ready = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, ready.State);
        Assert.Equal(2, scenario.LinkRequests.Count);
    }
}
