namespace Dfo.Launcher.Contracts.Gateway;

/// <summary>
/// <see cref="GatewayRoutes.Downloads"/> 的请求体：为有效游戏版本中的对象申请下载链接。
/// 对象存储是私有桶时，启动器下载对象前先用它换取短时效的签名链接（LauncherV2-COS-Distribution 第 3 节）。
/// </summary>
/// <param name="Version">启动器正在更新到的版本号，必须等于网关当前的有效版本。</param>
/// <param name="Objects">对象的 sha256（64 位十六进制），最多 <see cref="DownloadLimits.MaxObjectsPerRequest"/> 个。</param>
public sealed record DownloadLinksRequest(string Version, IReadOnlyList<string> Objects);

/// <summary>一个对象的下载链接。</summary>
public sealed record DownloadLink(string Sha256, string Url);

/// <summary>
/// <see cref="GatewayRoutes.Downloads"/> 的响应体。链接在 <see cref="ExpiresAt"/> 之前开始的请求有效（已开始的下载不受影响），
/// 过期或被拒（403）后重新申请。
/// </summary>
public sealed record DownloadLinksResponse(DateTimeOffset ExpiresAt, IReadOnlyList<DownloadLink> Links);

public static class DownloadLimits
{
    /// <summary>一次最多申请的对象数。</summary>
    public const int MaxObjectsPerRequest = 500;
}
