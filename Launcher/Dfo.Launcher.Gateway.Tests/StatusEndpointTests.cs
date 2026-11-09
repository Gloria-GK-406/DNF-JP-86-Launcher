using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>AC-010 的端到端组合：真实存储、真实轮询、mock 服务端。</summary>
public sealed class StatusEndpointTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task UnboundIsUnavailableServer()
    {
        var status = await TestData.GetStatusAsync(this.host.Client);

        Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Server), status);
    }

    [Fact]
    public async Task HealthyWithMatchingPvfIsReady()
    {
        this.AddContent("1.0", TestData.Pvf);
        await this.host.BindAsync();

        var json = await TestData.GetStatusJsonAsync(this.host.Client);

        Assert.Equal(["status", "server"], json.Select(pair => pair.Key));
        Assert.Equal("ready", (string)json["status"]!);
        Assert.Equal("a21", (string)json["server"]!["launch"]!);
        Assert.Equal("203.0.113.7", (string)json["server"]!["channel"]!["host"]!);
        Assert.Equal(7101, (int)json["server"]!["channel"]!["port"]!);
        Assert.True((bool)json["server"]!["registration"]!);
    }

    [Fact]
    public async Task MaintenanceReturnsOnlyStatusEvenWhenServerIsHealthy()
    {
        this.AddContent("1.0", TestData.Pvf);
        await this.host.BindAsync();
        await this.host.Get<MaintenanceService>().SetAsync(true);

        var json = await TestData.GetStatusJsonAsync(this.host.Client);

        Assert.Equal(["status"], json.Select(pair => pair.Key));
        Assert.Equal("maintenance", (string)json["status"]!);
    }

    [Fact]
    public async Task MaintenanceWinsWhenUnbound()
    {
        await this.host.Get<MaintenanceService>().SetAsync(true);

        Assert.Equal(GatewayStatus.Maintenance(), await TestData.GetStatusAsync(this.host.Client));
    }

    [Theory]
    [InlineData(MockGameServerMode.Down)]
    [InlineData(MockGameServerMode.Unauthorized)]
    [InlineData(MockGameServerMode.Invalid)]
    public async Task MaintenanceWinsWhenServerIsUnhealthyAndPvfDiffers(MockGameServerMode mode)
    {
        this.AddContent("1.0", TestData.OtherPvf);
        await this.host.BindAsync();
        this.host.Server.SetMode(mode);
        await this.host.RefreshAsync();
        await this.host.Get<MaintenanceService>().SetAsync(true);

        Assert.Equal(GatewayStatus.Maintenance(), await TestData.GetStatusAsync(this.host.Client));
    }

    [Theory]
    [InlineData(MockGameServerMode.Down)]
    [InlineData(MockGameServerMode.Unauthorized)]
    [InlineData(MockGameServerMode.Invalid)]
    public async Task UnhealthyServerIsUnavailableServerBeforePvfCheck(MockGameServerMode mode)
    {
        this.AddContent("1.0", TestData.OtherPvf);
        await this.host.BindAsync();
        this.host.Server.SetMode(mode);
        await this.host.RefreshAsync();

        Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Server), await TestData.GetStatusAsync(this.host.Client));
    }

    [Fact]
    public async Task PvfMismatchIsUnavailablePvf()
    {
        this.AddContent("1.0", TestData.OtherPvf);
        await this.host.BindAsync();

        var json = await TestData.GetStatusJsonAsync(this.host.Client);

        Assert.Equal(["status", "reason"], json.Select(pair => pair.Key));
        Assert.Equal("unavailable", (string)json["status"]!);
        Assert.Equal("pvf", (string)json["reason"]!);
    }

    [Fact]
    public async Task PvfChangeOnServerIsPickedUpByPolling()
    {
        this.AddContent("1.0", TestData.Pvf);
        await this.host.BindAsync();
        this.host.Server.SetPvf(TestData.OtherPvf);
        await this.host.RefreshAsync();

        Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Pvf), await TestData.GetStatusAsync(this.host.Client));
    }

    [Fact]
    public async Task PvfComparisonIgnoresCase()
    {
        this.AddContent("1.0", TestData.Pvf);
        this.host.Server.SetPvf(TestData.Pvf.ToUpperInvariant());
        await this.host.BindAsync();

        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    [Fact]
    public async Task VersionWithoutScriptPvfSkipsComparison()
    {
        this.AddContent("1.0", pvfSha256: null);
        this.host.Server.SetPvf(TestData.OtherPvf);
        await this.host.BindAsync();

        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    [Fact]
    public async Task NoEffectiveVersionSkipsComparison()
    {
        await this.host.BindAsync();

        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    [Fact]
    public async Task NewestVersionDecidesPvf()
    {
        this.AddContent("1.0", TestData.OtherPvf);
        await this.host.BindAsync();
        Assert.Equal(UnavailableReasons.Pvf, (await TestData.GetStatusAsync(this.host.Client)).Reason);

        this.AddContent("1.1", TestData.Pvf);

        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    [Fact]
    public async Task ServerRecoveryMakesGatewayReadyAgain()
    {
        await this.host.BindAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);
        await this.host.RefreshAsync();
        Assert.Equal(UnavailableReasons.Server, (await TestData.GetStatusAsync(this.host.Client)).Reason);

        this.host.Server.SetMode(MockGameServerMode.Healthy);
        await this.host.RefreshAsync();

        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    [Fact]
    public async Task SwitchingMaintenanceDoesNotContactServer()
    {
        await this.host.BindAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);
        var maintenance = this.host.Get<MaintenanceService>();
        var before = this.host.Server.StatusRequestCount;

        await maintenance.SetAsync(true);
        await maintenance.SetAsync(false);

        Assert.Equal(before, this.host.Server.StatusRequestCount);
        Assert.False(maintenance.Get());
    }

    [Fact]
    public async Task UnhealthyServerDoesNotTurnOnMaintenance()
    {
        await this.host.BindAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);
        await this.host.RefreshAsync();

        Assert.False(this.host.Get<MaintenanceService>().Get());
        Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Server), await TestData.GetStatusAsync(this.host.Client));
    }

    [Fact]
    public async Task MaintenanceSwitchesAreAudited()
    {
        var maintenance = this.host.Get<MaintenanceService>();

        await maintenance.SetAsync(true);
        await maintenance.SetAsync(true);
        await maintenance.SetAsync(false);

        var actions = this.host.Get<AuditService>().List().Items.Select(entry => entry.Action);
        Assert.Equal([AuditActions.MaintenanceOff, AuditActions.MaintenanceOn], actions);
    }

    private void AddContent(string version, string? pvfSha256) =>
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest(version, pvfSha256), $"更新 {version}");
}
