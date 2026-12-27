using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;

namespace Dfo.Launcher.Standalone.Gate;

/// <summary>服务端 gate API 的客户端：所有接口都带 Bearer token。调用者取消时抛出 <see cref="OperationCanceledException"/>。</summary>
public interface IGateClient : IDisposable
{
    /// <summary><c>GET {BaseUrl}api/gate/v1/status</c>。</summary>
    Task<GateResult<GameServerStatus>> GetStatusAsync(CancellationToken cancellationToken);

    /// <summary><c>POST {BaseUrl}{login}/register</c>，<paramref name="login"/> 为 status 返回的路径前缀。</summary>
    Task<GateResult<RegisterResponse>> RegisterAsync(string login, CredentialsRequest request, CancellationToken cancellationToken);

    Task<GateResult<PasswordChanged>> ChangePasswordAsync(string login, PasswordChangeRequest request, CancellationToken cancellationToken);

    /// <summary><c>POST {BaseUrl}{login}/login</c>，<paramref name="login"/> 为 status 返回的路径前缀。</summary>
    Task<GateResult<LoginResponse>> LoginAsync(string login, CredentialsRequest request, CancellationToken cancellationToken);
}
