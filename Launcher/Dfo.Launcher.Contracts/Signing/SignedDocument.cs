using System.Text.Json;

namespace Dfo.Launcher.Contracts.Signing;

public enum SignedDocumentStatus
{
    Valid,

    /// <summary>签名缺失、无效，或 JSON 非法。</summary>
    InvalidSignature,

    /// <summary>签名有效，但内容不符合模型（字段缺失或类型不对）。</summary>
    InvalidContent,
}

public sealed record SignedDocumentResult<T>(SignedDocumentStatus Status, T? Value)
    where T : class
{
    public bool Succeeded => this.Status == SignedDocumentStatus.Valid && this.Value is not null;
}

public static class SignedDocument
{
    /// <summary>先校验签名，再按 <see cref="ContractJson.Options"/> 反序列化。</summary>
    public static SignedDocumentResult<T> Parse<T>(string? json, Ed25519Verifier verifier)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(verifier);
        if (json is null || !verifier.Verify(json))
        {
            return new SignedDocumentResult<T>(SignedDocumentStatus.InvalidSignature, null);
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(json, ContractJson.Options);
            return value is null
                ? new SignedDocumentResult<T>(SignedDocumentStatus.InvalidContent, null)
                : new SignedDocumentResult<T>(SignedDocumentStatus.Valid, value);
        }
        catch (JsonException)
        {
            return new SignedDocumentResult<T>(SignedDocumentStatus.InvalidContent, null);
        }
    }
}
