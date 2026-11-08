using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dfo.Launcher.Contracts.Signing;

/// <summary>
/// 签名输入（BD-001）：解析为 JSON 节点，删除顶层 <c>signature</c>，按原属性顺序紧凑序列化为 UTF-8。
/// 数字保留原文；字符串按值重新编码，所以转义写法与空白、缩进都不影响结果。
/// 重复属性名、注释、尾随逗号一律视为非法。
/// </summary>
public static class ManifestCanonicalizer
{
    public const string SignatureProperty = "signature";

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = false };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    private static readonly JsonSerializerOptions CompactOptions = new() { WriteIndented = false };

    /// <summary>计算签名输入。JSON 非法或顶层不是对象时抛出 <see cref="JsonException"/>。</summary>
    public static byte[] GetSigningBytes(string json) => GetSigningBytes(ParseObject(json));

    internal static JsonObject ParseObject(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var node = JsonNode.Parse(json, NodeOptions, DocumentOptions);
        return node as JsonObject ?? throw new JsonException("签名文档的顶层必须是 JSON 对象。");
    }

    /// <summary>从已解析的对象计算签名输入，不修改传入对象。</summary>
    internal static byte[] GetSigningBytes(JsonObject document)
    {
        var copy = (JsonObject)document.DeepClone();
        copy.Remove(SignatureProperty);
        return Encoding.UTF8.GetBytes(copy.ToJsonString(CompactOptions));
    }
}
