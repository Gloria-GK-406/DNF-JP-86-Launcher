using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Dfo.Launcher.Gateway.Tests.Infrastructure;
using Dfo.Launcher.Mocks;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>RQ-018 / AC-015（持久化部分）：重建网关（同一个数据库文件）后数据仍在。</summary>
public sealed class PersistenceTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task AllDataSurvivesRestart()
    {
        var content = TestData.ContentManifest("1.0", TestData.Pvf);
        var launcher = TestData.LauncherManifest("1.4.0");
        this.host.Get<ContentVersionService>().Add(content, "游戏更新");
        this.host.Get<LauncherVersionService>().Add(launcher, "启动器更新");
        var notice = this.host.Get<NoticeService>().Add("公告", "内容");
        var created = this.host.Get<EventService>().Create(new EventInput("活动", "简介", null, null, true));
        await this.host.BindAsync();
        this.host.Server.SetMode(MockGameServerMode.Down);
        var snapshot = (await this.host.RefreshAsync())!;
        await this.host.Get<MaintenanceService>().SetAsync(true);
        var binding = this.host.Get<ServerBindingService>().GetBinding();
        var audit = this.host.Get<AuditService>().List().Items;
        var admin = new AdminAccount("aGFzaA==", "c2FsdA==", 600000);
        this.host.Get<GatewayDatabase>().Write(transaction => this.host.Get<AdminAccountRepository>().Save(transaction, admin));

        await this.host.RestartAsync();

        Assert.True(this.host.Get<MaintenanceService>().Get());
        Assert.Equal(binding, this.host.Get<ServerBindingService>().GetBinding());
        var restored = this.host.Get<ServerBindingService>().GetSnapshot()!;
        Assert.Equal(ServerHealth.Unreachable, restored.Health);
        // 重启后后台会立即再轮询一次（mock 仍失联），连接错误文本可能不同，只要求有原因。
        Assert.False(string.IsNullOrEmpty(restored.HealthDetail));
        Assert.Equal(snapshot.LastPolledAt, restored.LastPolledAt);
        Assert.Equal(snapshot.LastSuccessAt, restored.LastSuccessAt);
        Assert.Equal(snapshot.LastSuccessJson, restored.LastSuccessJson);
        Assert.Equal(TestData.Pvf, restored.LastSuccess!.PvfSha256);
        Assert.Equal(content, this.host.Get<ContentVersionService>().GetEffective()!.ManifestJson);
        Assert.Equal(TestData.Pvf, this.host.Get<ContentVersionService>().GetEffective()!.PvfSha256);
        Assert.Equal(launcher, this.host.Get<LauncherVersionService>().GetEffective()!.ManifestJson);
        Assert.Equal([notice], this.host.Get<NoticeService>().List());
        Assert.Equal([created], this.host.Get<EventService>().List());
        Assert.Equal(audit, this.host.Get<AuditService>().List().Items);
        Assert.Equal(admin, this.host.Get<AdminAccountRepository>().Get());
        Assert.Equal(GatewayStatus.Maintenance(), await TestData.GetStatusAsync(this.host.Client));
        Assert.Equal(content, await this.host.Client.GetStringAsync(GatewayRoutes.Content));
    }

    [Fact]
    public async Task HealthyBindingIsReadyAfterRestart()
    {
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.Pvf), "");
        await this.host.BindAsync();

        await this.host.RestartAsync();
        await this.host.RefreshAsync();

        Assert.Equal(GatewayStates.Ready, (await TestData.GetStatusAsync(this.host.Client)).Status);
    }

    [Fact]
    public void SchemaVersionIsRecorded()
    {
        using var connection = this.host.Get<GatewayDatabase>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version FROM schema_version";

        Assert.Equal((long)GatewayDatabase.SchemaVersion, command.ExecuteScalar());
    }

    [Theory]
    [InlineData("UPDATE content_versions SET notes = 'x'")]
    [InlineData("DELETE FROM content_versions")]
    [InlineData("UPDATE launcher_versions SET notes = 'x'")]
    [InlineData("DELETE FROM launcher_versions")]
    [InlineData("UPDATE audit_log SET target = 'x'")]
    [InlineData("DELETE FROM audit_log")]
    public void VersionsAndAuditAreAppendOnly(string sql)
    {
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.Pvf), "");
        this.host.Get<LauncherVersionService>().Add(TestData.LauncherManifest("1.0"), "");
        using var connection = this.host.Get<GatewayDatabase>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public void DatabaseOutsideContentRootWorks()
    {
        var path = this.host.Get<GatewayDatabase>().FilePath;

        Assert.Equal(this.host.DatabasePath, path);
        Assert.True(File.Exists(path));
        Assert.False(path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RelativeDatabasePathIsUnderContentRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "content-root");

        Assert.Equal(Path.Combine(root, "data", "gateway.db"), GatewayDatabase.ResolvePath("data/gateway.db", root));
        Assert.Equal(this.host.DatabasePath, GatewayDatabase.ResolvePath(this.host.DatabasePath, root));
    }
}
