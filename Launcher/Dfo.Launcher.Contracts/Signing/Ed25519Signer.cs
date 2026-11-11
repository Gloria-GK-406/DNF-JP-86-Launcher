using System.Text.Encodings.Web;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using BcEd25519Signer = Org.BouncyCastle.Crypto.Signers.Ed25519Signer;

namespace Dfo.Launcher.Contracts.Signing;

/// <summary>用 32 字节 Ed25519 私钥签名 JSON 文档。</summary>
public sealed class Ed25519Signer
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Ed25519PrivateKeyParameters privateKey;

    /// <param name="privateKeyBase64">32 字节私钥的 base64。</param>
    public Ed25519Signer(string privateKeyBase64)
    {
        this.privateKey = new Ed25519PrivateKeyParameters(
            Ed25519KeyPair.DecodeKey(privateKeyBase64, nameof(privateKeyBase64)), 0);
        this.PublicKey = Convert.ToBase64String(this.privateKey.GeneratePublicKey().GetEncoded());
    }

    /// <summary>对应公钥的 base64。</summary>
    public string PublicKey { get; }

    /// <summary>
    /// 签名并返回填入顶层 <c>signature</c> 的新 JSON 文本（缩进输出，签名输入与缩进无关）。
    /// 原有的 <c>signature</c> 被替换。JSON 非法或顶层不是对象时抛出 <see cref="JsonException"/>。
    /// </summary>
    public string Sign(string json)
    {
        var document = ManifestCanonicalizer.ParseObject(json);
        var signature = this.SignBytes(ManifestCanonicalizer.GetSigningBytes(document));
        document.Remove(ManifestCanonicalizer.SignatureProperty);
        document[ManifestCanonicalizer.SignatureProperty] = Convert.ToBase64String(signature);
        return document.ToJsonString(OutputOptions);
    }

    private byte[] SignBytes(byte[] data)
    {
        var signer = new BcEd25519Signer();
        signer.Init(true, this.privateKey);
        signer.BlockUpdate(data, 0, data.Length);
        return signer.GenerateSignature();
    }
}
