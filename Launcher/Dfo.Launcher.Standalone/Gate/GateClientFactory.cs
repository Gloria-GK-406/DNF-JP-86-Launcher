using System.Net.Http;
using Dfo.Launcher.Standalone.Configuration;

namespace Dfo.Launcher.Standalone.Gate;

/// <summary>生产环境构造 gate 客户端的唯一入口。</summary>
public static class GateClientFactory
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 不走任何代理（系统代理、<c>HTTP_PROXY</c> 与 <see cref="HttpClient.DefaultProxy"/> 都不生效），
    /// 不跟随 3xx：token 与密码只发给 <c>Launcher.ini</c> 中的地址。
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        UseProxy = false,
        AllowAutoRedirect = false,
    };

    /// <param name="timeout">整个操作（含读响应体）的超时；为 null 时取 <see cref="DefaultTimeout"/>。</param>
    public static IGateClient Create(StandaloneConfiguration configuration, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var httpClient = new HttpClient(CreateHandler(), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        return new GateClient(httpClient, configuration.BaseUrl, configuration.Token, timeout ?? DefaultTimeout);
    }
}
