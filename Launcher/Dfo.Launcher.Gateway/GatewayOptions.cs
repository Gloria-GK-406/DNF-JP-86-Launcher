namespace Dfo.Launcher.Gateway;

/// <summary>配置节 <c>Gateway</c>。</summary>
public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    /// <summary>SQLite 数据库文件；相对路径以内容根为基准，也可以是内容根之外的绝对路径。</summary>
    public string DatabasePath { get; set; } = "data/gateway.db";

    /// <summary>
    /// 校验版本文件与启动器配置签名用的 Ed25519 公钥（base64）。为空时预检与添加版本一律失败
    /// （<c>signing_key_not_configured</c>）。
    /// </summary>
    public string SigningPublicKey { get; set; } = string.Empty;

    /// <summary>轮询服务端状态接口的间隔。</summary>
    public int PollIntervalSeconds { get; set; } = 10;

    /// <summary>调用服务端（状态接口、注册、登录转发）的超时。</summary>
    public int ServerTimeoutSeconds { get; set; } = 5;

    /// <summary>添加游戏版本时抽查 CDN 对象，每个请求的超时。</summary>
    public int CdnTimeoutSeconds { get; set; } = 10;

    /// <summary>添加启动器版本时下载安装包校验 sha256 的超时（整个下载）。</summary>
    public int LauncherDownloadTimeoutSeconds { get; set; } = 300;

    /// <summary>运营后台账号（配置节 <c>Gateway:Admin</c>）。</summary>
    public AdminOptions Admin { get; set; } = new();
}

/// <summary>配置节 <c>Gateway:Admin</c>。</summary>
public sealed class AdminOptions
{
    /// <summary>
    /// 还没有后台账号时，网关启动时用它创建账号；已有账号时忽略。不要写进仓库里的配置文件，
    /// 用环境变量 <c>Gateway__Admin__InitialPassword</c> 或部署机上的配置提供。
    /// </summary>
    public string? InitialPassword { get; set; }
}
