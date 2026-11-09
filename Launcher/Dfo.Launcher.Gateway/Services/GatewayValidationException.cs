using System.Globalization;
using Dfo.Launcher.Contracts.Gateway;

namespace Dfo.Launcher.Gateway.Services;

/// <summary>
/// 服务层的输入校验失败。管理 API 把它映射为 400 <c>{code,message,fieldErrors?}</c>（BD-008）。
/// 消息直接展示给运营人员，一律中文。
/// </summary>
public sealed class GatewayValidationException : Exception
{
    public GatewayValidationException(string message, IReadOnlyDictionary<string, string>? fieldErrors = null)
        : base(message)
    {
        this.FieldErrors = fieldErrors;
    }

    public GatewayValidationException(string field, string message)
        : this(message, new Dictionary<string, string>(StringComparer.Ordinal) { [field] = message })
    {
    }

    public IReadOnlyDictionary<string, string>? FieldErrors { get; }

    public ApiError ToApiError() => new(ApiErrorCodes.InvalidRequest, this.Message, this.FieldErrors);
}

/// <summary>文本字段的公共校验。</summary>
internal static class TextRules
{
    /// <summary>按用户感知的"字"（文本元素）计数，组合字符与 emoji 各算一个。</summary>
    public static int Length(string text) => new StringInfo(text).LengthInTextElements;

    public static void Require(string? value, string field, string label, int? maxLength, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors[field] = $"{label}不能为空。";
        }
        else if (maxLength is { } max && Length(value) > max)
        {
            errors[field] = $"{label}不能超过 {max} 字。";
        }
    }

    public static void Limit(string? value, string field, string label, int maxLength, Dictionary<string, string> errors)
    {
        if (value is not null && Length(value) > maxLength)
        {
            errors[field] = $"{label}不能超过 {maxLength} 字。";
        }
    }

    public static void ThrowIfAny(Dictionary<string, string> errors)
    {
        if (errors.Count > 0)
        {
            throw new GatewayValidationException(string.Join(" ", errors.Values), errors);
        }
    }
}
