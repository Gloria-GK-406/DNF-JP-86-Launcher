using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway;
using Dfo.Launcher.Tests.Shell;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Tests.Gateway;

public sealed class GatewayConnectionTests
{
    [Fact]
    public async Task Calls_before_configure_read_Launcher_ini_once_and_reuse_the_client()
    {
        var configuration = new FakeConfigurationSource();
        var created = new List<(Uri BaseUrl, FakeGateway Client)>();
        using var connection = new GatewayConnection(configuration, url =>
        {
            var client = new FakeGateway();
            created.Add((url, client));
            return client;
        });

        await connection.GetStatusAsync(CancellationToken.None);
        connection.Configure(FakeConfigurationSource.BaseUrl);
        await connection.GetStatusAsync(CancellationToken.None);

        var (baseUrl, client) = Assert.Single(created);
        Assert.Equal(FakeConfigurationSource.BaseUrl, baseUrl);
        Assert.Equal(2, client.StatusCalls);
    }

    [Fact]
    public async Task Invalid_Launcher_ini_fails_every_call_without_throwing_until_configured()
    {
        var configuration = new FakeConfigurationSource { Error = "无效" };
        var clients = new List<FakeGateway>();
        using var connection = new GatewayConnection(configuration, _ =>
        {
            var client = new FakeGateway();
            clients.Add(client);
            return client;
        });

        var status = await connection.GetStatusAsync(CancellationToken.None);
        var login = await connection.LoginAsync("player", "secret", CancellationToken.None);

        Assert.Equal(GatewayConnection.NotConfiguredCode, status.ErrorCode);
        Assert.Equal(GatewayConnection.NotConfiguredCode, login.ErrorCode);
        Assert.Empty(clients);

        connection.Configure(new Uri("https://fixed.example.test/"));
        Assert.True((await connection.GetStatusAsync(CancellationToken.None)).Succeeded);
    }

    [Fact]
    public async Task A_new_base_url_switches_clients_and_old_ones_are_disposed_with_the_connection()
    {
        var created = new List<DisposalTracker>();
        var connection = new GatewayConnection(new FakeConfigurationSource(), url =>
        {
            var client = new DisposalTracker(url);
            created.Add(client);
            return client;
        });

        connection.Configure(new Uri("https://one.example.test/"));
        connection.Configure(new Uri("https://one.example.test/"));
        connection.Configure(new Uri("https://two.example.test/"));
        var status = await connection.GetStatusAsync(CancellationToken.None);

        Assert.Equal(2, created.Count);
        Assert.Equal("https://two.example.test/", status.Message);
        Assert.All(created, client => Assert.False(client.Disposed));

        connection.Dispose();

        Assert.All(created, client => Assert.True(client.Disposed));
        Assert.Equal(GatewayConnection.NotConfiguredCode, (await connection.GetStatusAsync(CancellationToken.None)).ErrorCode);
    }

    /// <summary>Echoes its base URL as the status message and records disposal.</summary>
    private sealed class DisposalTracker(Uri baseUrl) : IGatewayClient
    {
        public bool Disposed { get; private set; }

        public Task<GatewayResult<GatewayStatus>> GetStatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new GatewayResult<GatewayStatus>(null, "echo", baseUrl.AbsoluteUri));

        public Task<GatewayResult<IReadOnlyList<NoticeItem>>> GetNoticesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<IReadOnlyList<EventItem>>> GetEventsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<ChangelogPage>> GetChangelogAsync(int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<string>> GetContentManifestJsonAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<string>> GetLauncherManifestJsonAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<PasswordChanged>> ChangePasswordAsync(PasswordChangeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<RegisterResponse>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<LoginResponse>> LoginAsync(string loginId, string password, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<DownloadLinksResponse>> RequestDownloadLinksAsync(DownloadLinksRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<LauncherDownloadResponse>> RequestLauncherDownloadAsync(LauncherDownloadRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Dispose() => this.Disposed = true;
    }
}
