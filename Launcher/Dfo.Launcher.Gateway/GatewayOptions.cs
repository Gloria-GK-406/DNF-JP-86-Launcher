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

    /// <summary>
    /// 反向代理的 IP（如本机的 Caddy 填 <c>127.0.0.1</c>）。非空时，只有从这些地址来的请求才读
    /// <c>X-Forwarded-For</c>（取最右一跳作为客户端 IP）与 <c>X-Forwarded-Proto</c>；为空时两个头一律忽略。
    /// 下载额度、后台登录限流与转发给服务端的客户端 IP 都依赖它，网关放到反向代理后面时必须配置。
    /// </summary>
    public List<string> TrustedProxies { get; set; } = [];

    /// <summary>运营后台账号（配置节 <c>Gateway:Admin</c>）。</summary>
    public AdminOptions Admin { get; set; } = new();

    /// <summary>对象存储（配置节 <c>Gateway:Cos</c>）：配置齐全时为私有桶签发下载链接。</summary>
    public CosOptions Cos { get; set; } = new();

    /// <summary>下载额度（配置节 <c>Gateway:Downloads</c>）。</summary>
    public DownloadQuotaOptions Downloads { get; set; } = new();
}

/// <summary>
/// 配置节 <c>Gateway:Cos</c>：腾讯云 COS（含轻量对象存储 Lighthouse 版）的签发设置。
/// 授权 key（存储桶、地域、子账号密钥）一般在后台"版本"页填写，保存在数据库里，后台保存过就以后台为准；
/// 这里的四项只在后台没有保存过时使用，四项都填才启用签发。密钥不要写进仓库里的配置文件，
/// 用环境变量 <c>Gateway__Cos__SecretId</c>、<c>Gateway__Cos__SecretKey</c> 提供。
/// 这把子账号只应有存储桶的"数据读取"权限。
/// </summary>
public sealed class CosOptions
{
    public string? SecretId { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>带 APPID 的存储桶名，如 <c>name-1250000000</c>。</summary>
    public string? Bucket { get; set; }

    /// <summary>地域，如 <c>ap-beijing</c>。</summary>
    public string? Region { get; set; }

    /// <summary>签名链接的有效期：只在请求开始时校验，已开始的下载不受影响。</summary>
    public int LinkLifetimeSeconds { get; set; } = 600;

    /// <summary>单连接限速（bit/s），签进链接里，用户删不掉。0 表示不限；否则须在 819200–838860800 之间（COS 的范围）。</summary>
    public long TrafficLimitBitsPerSecond { get; set; }

    public bool Enabled =>
        !string.IsNullOrWhiteSpace(this.SecretId) && !string.IsNullOrWhiteSpace(this.SecretKey)
        && !string.IsNullOrWhiteSpace(this.Bucket) && !string.IsNullOrWhiteSpace(this.Region);

    /// <summary>存储桶的默认访问域名。</summary>
    public string Host => $"{this.Bucket}.cos.{this.Region}.myqcloud.com";
}

/// <summary>
/// 配置节 <c>Gateway:Downloads</c>：按签发的字节数（对象有 <c>zsize</c> 时按 <c>zsize</c>）统计的额度，超过就拒绝签发。
/// "天"与"月"按北京时间（UTC+8）切分，与对象存储的账单周期一致。0 表示不限。
/// </summary>
public sealed class DownloadQuotaOptions
{
    /// <summary>每个 IP 每天：默认 20 GiB，约两个完整客户端。</summary>
    public long PerIpDailyBytes { get; set; } = 20L << 30;

    /// <summary>全局每月：默认 150 GiB。</summary>
    public long MonthlyBytes { get; set; } = 150L << 30;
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
