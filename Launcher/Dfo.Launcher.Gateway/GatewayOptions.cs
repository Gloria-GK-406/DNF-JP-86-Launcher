namespace Dfo.Launcher.Gateway;

/// <summary>配置节 <c>Gateway</c>。</summary>
public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    /// <summary>SQLite 数据库文件；相对路径以内容根为基准，也可以是内容根之外的绝对路径。</summary>
    public string DatabasePath { get; set; } = "data/gateway.db";

    /// <summary>
    /// 校验版本文件签名用的 Ed25519 公钥（base64）。为空时添加版本一律失败；校验由后续单元接入。
    /// </summary>
    public string SigningPublicKey { get; set; } = string.Empty;

    /// <summary>轮询服务端状态接口的间隔。</summary>
    public int PollIntervalSeconds { get; set; } = 10;

    /// <summary>调用服务端（状态接口、注册、登录转发）的超时。</summary>
    public int ServerTimeoutSeconds { get; set; } = 5;
}
