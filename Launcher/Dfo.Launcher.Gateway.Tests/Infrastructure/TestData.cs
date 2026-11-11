using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;

namespace Dfo.Launcher.Gateway.Tests.Infrastructure;

internal static class TestData
{
    public const string Pvf = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    public const string OtherPvf = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
    public const string FileSha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    /// <summary>
    /// 游戏版本文件原文（带缩进与换行，用来确认网关原样保存与返回）。
    /// <paramref name="pvfSha256"/> 为 null 时版本文件不含 <c>Script.pvf</c> 条目。
    /// </summary>
    public static string ContentManifest(string version, string? pvfSha256)
    {
        var pvfEntry = pvfSha256 is null
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $$"""
                    { "path": "Script.pvf", "size": 100, "sha256": "{{pvfSha256}}" },

                """);
        return string.Create(CultureInfo.InvariantCulture, $$"""
            {
              "schema": 1,
              "version": "{{version}}",
              "createdAt": "2026-11-01T00:00:00Z",
              "objectBase": "https://cdn.example.com/objects/",
              "files": [
            {{pvfEntry}}    { "path": "ImagePacks2/a.NPK", "size": 10, "sha256": "{{FileSha}}" }
              ],
              "protect": ["Launcher.ini"],
              "signature": "c2lnbmF0dXJl"
            }
            """);
    }

    public static string LauncherManifest(string version) =>
        string.Create(CultureInfo.InvariantCulture, $$"""
            {
              "version": "{{version}}",
              "url": "https://cdn.example.com/launcher/{{version}}.zip",
              "sha256": "{{FileSha}}",
              "size": 1234,
              "signature": "c2lnbmF0dXJl"
            }
            """);

    public static async Task<GatewayStatus> GetStatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync(GatewayRoutes.Status);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GatewayStatus>(ContractJson.Options))!;
    }

    public static async Task<JsonObject> GetStatusJsonAsync(HttpClient client)
    {
        using var response = await client.GetAsync(GatewayRoutes.Status);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    /// <summary>按契约选项序列化的 JSON 请求体（<c>application/json; charset=utf-8</c>）。</summary>
    public static StringContent JsonContent<T>(T value) =>
        new(System.Text.Json.JsonSerializer.Serialize(value, ContractJson.Options), System.Text.Encoding.UTF8, "application/json");

    public static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    public static async Task<ApiError> ReadErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiError>(ContractJson.Options))!;
}
