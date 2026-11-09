using System.Text.Json;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Parameters;
using BcEd25519Signer = Org.BouncyCastle.Crypto.Signers.Ed25519Signer;

namespace Dfo.Launcher.Contracts.Signing;

/// <summary>用 32 字节 Ed25519 公钥校验 JSON 文档的顶层 <c>signature</c>。</summary>
public sealed class Ed25519Verifier
{
    public const int SignatureSize = 64;

    private readonly Ed25519PublicKeyParameters publicKey;

    /// <param name="publicKeyBase64">32 字节公钥的 base64。</param>
    public Ed25519Verifier(string publicKeyBase64)
    {
        this.publicKey = new Ed25519PublicKeyParameters(
            Ed25519KeyPair.DecodeKey(publicKeyBase64, nameof(publicKeyBase64)), 0);
    }

    /// <summary>签名有效返回 true；签名缺失、非 base64、长度不对或 JSON 非法时返回 false，不抛异常。</summary>
    public bool Verify(string? json)
    {
        if (json is null)
        {
            return false;
        }

        try
        {
            var document = ManifestCanonicalizer.ParseObject(json);
            if (document[ManifestCanonicalizer.SignatureProperty] is not JsonValue signatureNode
                || !signatureNode.TryGetValue<string>(out var signatureText))
            {
                return false;
            }

            var signature = new byte[SignatureSize];
            if (!Convert.TryFromBase64String(signatureText, signature, out var written)
                || written != SignatureSize)
            {
                return false;
            }

            var data = ManifestCanonicalizer.GetSigningBytes(document);
            var verifier = new BcEd25519Signer();
            verifier.Init(false, this.publicKey);
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(signature);
        }
        catch (Exception exception) when (
            exception is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
