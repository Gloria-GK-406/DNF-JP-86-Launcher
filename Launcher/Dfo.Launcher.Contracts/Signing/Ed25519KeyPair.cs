using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Dfo.Launcher.Contracts.Signing;

/// <summary>Ed25519 密钥对，私钥与公钥都是 32 字节原始值的 base64。</summary>
public sealed record Ed25519KeyPair(string PrivateKey, string PublicKey)
{
    public const int KeySize = 32;

    public static Ed25519KeyPair Generate()
    {
        var privateKey = new Ed25519PrivateKeyParameters(new SecureRandom());
        return new Ed25519KeyPair(
            Convert.ToBase64String(privateKey.GetEncoded()),
            Convert.ToBase64String(privateKey.GeneratePublicKey().GetEncoded()));
    }

    internal static byte[] DecodeKey(string base64, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(base64, parameterName);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64.Trim());
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("密钥不是合法的 base64。", parameterName, exception);
        }

        return bytes.Length == KeySize
            ? bytes
            : throw new ArgumentException($"密钥长度必须是 {KeySize} 字节。", parameterName);
    }
}
