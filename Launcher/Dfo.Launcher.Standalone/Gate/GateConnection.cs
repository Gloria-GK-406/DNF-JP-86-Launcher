using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Standalone.Configuration;

namespace Dfo.Launcher.Standalone.Gate;

/// <summary>按当前 <c>Launcher.ini</c> 指向服务端的 gate 客户端；配置修好后重试即可换到新地址或新 token。</summary>
public interface IGateConnection : IGateClient
{
    /// <summary>是否已经 <see cref="Configure"/> 过。未配置时调用接口会抛出 <see cref="InvalidOperationException"/>。</summary>
    bool IsConfigured { get; }

    /// <summary>指向新的配置；<c>(BaseUrl, Token)</c> 与当前相同时什么也不做。</summary>
    void Configure(StandaloneConfiguration configuration);
}

/// <summary>
/// <see cref="IGateConnection"/> 的实现：<c>(BaseUrl, Token)</c> 整体比较，只改 token 也换用新客户端。
/// 旧客户端不立即释放（可能还有请求在途），统一在 <see cref="Dispose"/> 时释放。
/// </summary>
public sealed class GateConnection : IGateConnection
{
    private readonly Func<StandaloneConfiguration, IGateClient> createClient;
    private readonly object gate = new();
    private readonly List<IGateClient> retired = [];
    private (StandaloneConfiguration Configuration, IGateClient Client)? current;
    private bool disposed;

    /// <summary>生产构造：客户端经 <see cref="GateClientFactory.Create"/> 创建。</summary>
    public GateConnection()
        : this(configuration => GateClientFactory.Create(configuration))
    {
    }

    public GateConnection(Func<StandaloneConfiguration, IGateClient> createClient)
    {
        ArgumentNullException.ThrowIfNull(createClient);
        this.createClient = createClient;
    }

    public bool IsConfigured
    {
        get
        {
            lock (this.gate)
            {
                return this.current is not null;
            }
        }
    }

    public void Configure(StandaloneConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            if (this.current is { } existing)
            {
                if (existing.Configuration.BaseUrl == configuration.BaseUrl
                    && string.Equals(existing.Configuration.Token, configuration.Token, StringComparison.Ordinal))
                {
                    return;
                }

                this.retired.Add(existing.Client);
            }

            this.current = (configuration, this.createClient(configuration));
        }
    }

    public Task<GateResult<GameServerStatus>> GetStatusAsync(CancellationToken cancellationToken) =>
        this.GetClient().GetStatusAsync(cancellationToken);

    public Task<GateResult<PasswordChanged>> ChangePasswordAsync(string login, PasswordChangeRequest request, CancellationToken cancellationToken) =>
        this.GetClient().ChangePasswordAsync(login, request, cancellationToken);

    public Task<GateResult<RegisterResponse>> RegisterAsync(string login, CredentialsRequest request, CancellationToken cancellationToken) =>
        this.GetClient().RegisterAsync(login, request, cancellationToken);

    public Task<GateResult<LoginResponse>> LoginAsync(string login, CredentialsRequest request, CancellationToken cancellationToken) =>
        this.GetClient().LoginAsync(login, request, cancellationToken);

    public void Dispose()
    {
        List<IGateClient> clients;
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            clients = [.. this.retired];
            if (this.current is { } existing)
            {
                clients.Add(existing.Client);
            }

            this.retired.Clear();
            this.current = null;
        }

        foreach (var client in clients)
        {
            client.Dispose();
        }
    }

    private IGateClient GetClient()
    {
        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            return this.current?.Client
                ?? throw new InvalidOperationException("尚未读取 Launcher.ini，不能调用 gate 接口。");
        }
    }
}
