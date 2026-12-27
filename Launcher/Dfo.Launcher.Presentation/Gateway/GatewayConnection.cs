using Dfo.Launcher.Configuration;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Gateway;

/// <summary>
/// 启动器唯一的网关入口（RQ-030）：内容更新、自更新、资讯区和账号操作共用它。
/// <see cref="Configure"/> 指向 <c>Launcher.ini</c> 的 <c>BaseUrl</c>；配置修好后重试即可换到新地址，不必重建依赖它的服务。
/// </summary>
public interface ILauncherGateway : IGatewayClient
{
    /// <summary>指向新的网关根地址；与当前地址相同时什么也不做。</summary>
    void Configure(Uri baseUrl);
}

/// <summary>
/// <see cref="ILauncherGateway"/> 的实现。还没调用过 <see cref="Configure"/> 时（例如资讯区先于状态检查加载），
/// 自己读一次 <c>Launcher.ini</c>；读不了就返回 <see cref="NotConfiguredCode"/> 失败，不抛异常。
/// 换地址时旧客户端不立即释放（可能还有请求在途），统一在 <see cref="Dispose"/> 时释放；释放后的调用同样返回失败。
/// </summary>
public sealed class GatewayConnection(ILauncherConfigurationSource configuration, Func<Uri, IGatewayClient> createClient)
    : ILauncherGateway
{
    /// <summary><c>Launcher.ini</c> 无效，还不知道网关地址。</summary>
    public const string NotConfiguredCode = "launcher_configuration_invalid";

    private const string NotConfiguredMessage = "启动器配置有误";

    private readonly object gate = new();
    private readonly List<IGatewayClient> retired = [];
    private (Uri BaseUrl, IGatewayClient Client)? current;
    private bool disposed;

    public void Configure(Uri baseUrl)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            if (this.current is { } existing)
            {
                if (existing.BaseUrl == baseUrl)
                {
                    return;
                }

                this.retired.Add(existing.Client);
            }

            this.current = (baseUrl, createClient(baseUrl));
        }
    }

    public Task<GatewayResult<GatewayStatus>> GetStatusAsync(CancellationToken cancellationToken) =>
        this.CallAsync(client => client.GetStatusAsync(cancellationToken));

    public Task<GatewayResult<IReadOnlyList<NoticeItem>>> GetNoticesAsync(CancellationToken cancellationToken) =>
        this.CallAsync(client => client.GetNoticesAsync(cancellationToken));

    public Task<GatewayResult<IReadOnlyList<EventItem>>> GetEventsAsync(CancellationToken cancellationToken) =>
        this.CallAsync(client => client.GetEventsAsync(cancellationToken));

    public Task<GatewayResult<ChangelogPage>> GetChangelogAsync(int page, int pageSize, CancellationToken cancellationToken) =>
        this.CallAsync(client => client.GetChangelogAsync(page, pageSize, cancellationToken));

    public Task<GatewayResult<string>> GetContentManifestJsonAsync(CancellationToken cancellationToken) =>
        this.CallAsync(client => client.GetContentManifestJsonAsync(cancellationToken));

    public Task<GatewayResult<string>> GetLauncherManifestJsonAsync(CancellationToken cancellationToken) =>
        this.CallAsync(client => client.GetLauncherManifestJsonAsync(cancellationToken));

    public Task<GatewayResult<PasswordChanged>> ChangePasswordAsync(PasswordChangeRequest request, CancellationToken cancellationToken) =>
        this.CallAsync(client => client.ChangePasswordAsync(request, cancellationToken));

    public Task<GatewayResult<RegisterResponse>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken) =>
        this.CallAsync(client => client.RegisterAsync(loginId, password, cancellationToken));

    public Task<GatewayResult<LoginResponse>> LoginAsync(string loginId, string password, CancellationToken cancellationToken) =>
        this.CallAsync(client => client.LoginAsync(loginId, password, cancellationToken));

    public Task<GatewayResult<DownloadLinksResponse>> RequestDownloadLinksAsync(DownloadLinksRequest request, CancellationToken cancellationToken) =>
        this.CallAsync(client => client.RequestDownloadLinksAsync(request, cancellationToken));

    public Task<GatewayResult<LauncherDownloadResponse>> RequestLauncherDownloadAsync(LauncherDownloadRequest request, CancellationToken cancellationToken) =>
        this.CallAsync(client => client.RequestLauncherDownloadAsync(request, cancellationToken));

    public void Dispose()
    {
        List<IGatewayClient> clients;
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

    private Task<GatewayResult<T>> CallAsync<T>(Func<IGatewayClient, Task<GatewayResult<T>>> call)
        where T : class =>
        this.GetClient() is { } client
            ? call(client)
            : Task.FromResult(new GatewayResult<T>(null, NotConfiguredCode, NotConfiguredMessage));

    private IGatewayClient? GetClient()
    {
        lock (this.gate)
        {
            if (this.disposed)
            {
                return null;
            }

            if (this.current is { } existing)
            {
                return existing.Client;
            }
        }

        LauncherConfiguration settings;
        try
        {
            settings = configuration.Read();
        }
        catch (LauncherConfigurationException)
        {
            return null;
        }

        this.Configure(settings.BaseUrl);
        lock (this.gate)
        {
            return this.current?.Client;
        }
    }
}
