using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dfo.Launcher.Contracts;

/// <summary>
/// 所有契约 JSON 的统一序列化选项：camelCase（Web 默认），反序列化忽略未知字段，
/// 写出时省略 null；缺少构造参数、非可空引用收到 null 时反序列化失败。
/// </summary>
public static class ContractJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
