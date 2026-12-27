using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;

namespace Dfo.Launcher.Standalone.Tests.Gate;

public sealed class GateConnectionTests
{
    private static readonly Uri BaseUrl = new("http://127.0.0.1:8080/");

    [Fact]
    public async Task Calls_before_configure_are_refused_without_creating_a_client()
    {
        var created = new List<FakeGateClient>();
        using var connection = new GateConnection(_ =>
        {
            var client = new FakeGateClient();
            created.Add(client);
            return client;
        });

        Assert.False(connection.IsConfigured);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.GetStatusAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => connection.LoginAsync("/api/gate/v1", new CredentialsRequest("player", "secret-1"), CancellationToken.None));
        Assert.Empty(created);
    }

    [Fact]
    public async Task The_same_address_and_token_keep_the_client_and_a_new_token_alone_switches_it()
    {
        var first = TestTokens.Create();
        var second = TestTokens.Create();
        var created = new List<(StandaloneConfiguration Configuration, FakeGateClient Client)>();
        var connection = new GateConnection(configuration =>
        {
            var client = new FakeGateClient();
            created.Add((configuration, client));
            return client;
        });

        connection.Configure(new StandaloneConfiguration(BaseUrl, first));
        connection.Configure(new StandaloneConfiguration(new Uri("http://127.0.0.1:8080/"), first));
        Assert.True(connection.IsConfigured);
        await connection.GetStatusAsync(CancellationToken.None);
        Assert.Single(created);

        connection.Configure(new StandaloneConfiguration(BaseUrl, second));
        await connection.GetStatusAsync(CancellationToken.None);
        connection.Configure(new StandaloneConfiguration(new Uri("http://localhost:8080/"), second));
        await connection.RegisterAsync("/api/gate/v1", new CredentialsRequest("player", "secret-1"), CancellationToken.None);

        Assert.Equal(3, created.Count);
        Assert.Equal(first, created[0].Configuration.Token);
        Assert.Equal(second, created[1].Configuration.Token);
        Assert.Equal(new Uri("http://localhost:8080/"), created[2].Configuration.BaseUrl);
        Assert.Equal([1, 1, 0], created.Select(entry => entry.Client.StatusCalls));
        Assert.Equal(1, created[2].Client.RegisterCalls);
        Assert.All(created, entry => Assert.False(entry.Client.Disposed));

        connection.Dispose();

        Assert.All(created, entry => Assert.True(entry.Client.Disposed));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.GetStatusAsync(CancellationToken.None));
    }

    private sealed class FakeGateClient : IGateClient
    {
        public int StatusCalls { get; private set; }

        public int RegisterCalls { get; private set; }

        public bool Disposed { get; private set; }

        public Task<GateResult<GameServerStatus>> GetStatusAsync(CancellationToken cancellationToken)
        {
            this.StatusCalls++;
            return Task.FromResult(new GateResult<GameServerStatus>(GateOutcome.Ok, new GameServerStatus()));
        }

        public Task<GateResult<PasswordChanged>> ChangePasswordAsync(string login, PasswordChangeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GateResult<RegisterResponse>> RegisterAsync(string login, CredentialsRequest request, CancellationToken cancellationToken)
        {
            this.RegisterCalls++;
            return Task.FromResult(new GateResult<RegisterResponse>(GateOutcome.Ok, new RegisterResponse(request.LoginId)));
        }

        public Task<GateResult<LoginResponse>> LoginAsync(string login, CredentialsRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose() => this.Disposed = true;
    }
}
