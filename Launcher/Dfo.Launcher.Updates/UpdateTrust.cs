using System.Reflection;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.Launcher.Updates;

/// <summary>
/// 版本文件与启动器配置的签名信任根（RQ-040、BD-002）。公钥在构建时固定进程序集元数据，
/// 不从本地配置读取或覆盖。未配置时 <see cref="IsConfigured"/> 为 false，检查与修复一律拒绝（失败即关闭）。
/// </summary>
public sealed class UpdateTrust
{
    /// <summary>程序集元数据 <c>[AssemblyMetadata("LauncherSigningPublicKey", ...)]</c> 的键。</summary>
    public const string MetadataKey = "LauncherSigningPublicKey";

    private UpdateTrust(Ed25519Verifier? verifier, string? publicKey)
    {
        this.Verifier = verifier;
        this.PublicKey = publicKey;
    }

    /// <summary>未配置信任根。</summary>
    public static UpdateTrust NotConfigured { get; } = new(null, null);

    /// <summary>是否配置了可用的公钥。</summary>
    public bool IsConfigured => this.Verifier is not null;

    /// <summary>公钥（32 字节原始值的 base64）；未配置时为 null。</summary>
    public string? PublicKey { get; }

    /// <summary>未配置时为 null。</summary>
    public Ed25519Verifier? Verifier { get; }

    /// <summary>
    /// 读取程序集元数据中的 <see cref="MetadataKey"/>。值不存在、为空或不是合法的 32 字节 base64 公钥时，
    /// 返回 <see cref="NotConfigured"/>：错误的构建也只会拒绝更新，不会放行。
    /// </summary>
    public static UpdateTrust FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var value = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .LastOrDefault(attribute => string.Equals(attribute.Key, MetadataKey, StringComparison.Ordinal))
            ?.Value;
        if (string.IsNullOrWhiteSpace(value))
        {
            return NotConfigured;
        }

        try
        {
            return FromPublicKey(value);
        }
        catch (ArgumentException)
        {
            return NotConfigured;
        }
    }

    /// <summary>本库构建时嵌入的信任根（<c>-p:LauncherSigningPublicKey=...</c>）。</summary>
    public static UpdateTrust FromBuild() => FromAssembly(typeof(UpdateTrust).Assembly);

    /// <summary>直接用公钥构造（测试用）。公钥不合法时抛 <see cref="ArgumentException"/>。</summary>
    public static UpdateTrust FromPublicKey(string publicKeyBase64)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyBase64);
        var trimmed = publicKeyBase64.Trim();
        return new UpdateTrust(new Ed25519Verifier(trimmed), trimmed);
    }
}
