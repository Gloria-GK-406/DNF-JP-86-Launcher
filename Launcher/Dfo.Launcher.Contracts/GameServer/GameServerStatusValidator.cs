using System.Text.Json;

namespace Dfo.Launcher.Contracts.GameServer;

public sealed record GameServerStatusValidation(
    bool IsValid,
    IReadOnlyList<string> Errors,
    GameServerStatus? Status = null);

/// <summary>判定状态接口的返回是否符合约定；网关据此区分"健康"与"无效"。</summary>
public static class GameServerStatusValidator
{
    private const int Sha256HexLength = 64;

    /// <summary>
    /// 必填：<c>version</c>、<c>state</c>、<c>pvfSha256</c>（64 位十六进制）、<c>launch</c>、
    /// <c>channel</c>（host 非空、port 1–65535）、<c>login</c>（以 <c>/</c> 开头的路径）、<c>registration</c>。
    /// 可选字段出现时：<c>online</c> 不小于 0，<c>gamePorts</c> 每项 1–65535。
    /// </summary>
    public static GameServerStatusValidation Validate(GameServerStatus? status)
    {
        if (status is null)
        {
            return new GameServerStatusValidation(false, ["响应体为空。"]);
        }

        var errors = new List<string>();
        RequireText(status.Version, "version", errors);
        RequireText(status.State, "state", errors);
        if (string.IsNullOrEmpty(status.PvfSha256))
        {
            errors.Add("缺少 pvfSha256。");
        }
        else if (!IsSha256Hex(status.PvfSha256))
        {
            errors.Add("pvfSha256 不是 64 位十六进制。");
        }

        RequireText(status.Launch, "launch", errors);
        if (status.Channel is null)
        {
            errors.Add("缺少 channel。");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(status.Channel.Host))
            {
                errors.Add("channel.host 为空。");
            }

            if (!IsPort(status.Channel.Port))
            {
                errors.Add("channel.port 不在 1–65535。");
            }
        }

        if (string.IsNullOrEmpty(status.Login))
        {
            errors.Add("缺少 login。");
        }
        else if (!IsRelativePath(status.Login))
        {
            errors.Add("login 必须是以 / 开头的路径，不能以 // 开头，不能含 ?、#、\\。");
        }

        if (status.Registration is null)
        {
            errors.Add("缺少 registration。");
        }

        if (status.Online is < 0)
        {
            errors.Add("online 不能小于 0。");
        }

        if (status.GamePorts is { } ports && ports.Any(port => !IsPort(port)))
        {
            errors.Add("gamePorts 中有不在 1–65535 的端口。");
        }

        return new GameServerStatusValidation(errors.Count == 0, errors, status);
    }

    /// <summary>解析响应体并校验；JSON 非法或类型不对时返回不合法，不抛异常。</summary>
    public static GameServerStatusValidation Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new GameServerStatusValidation(false, ["响应体为空。"]);
        }

        GameServerStatus? status;
        try
        {
            status = JsonSerializer.Deserialize<GameServerStatus>(json, ContractJson.Options);
        }
        catch (JsonException exception)
        {
            return new GameServerStatusValidation(false, [$"响应体不是合法的状态 JSON：{exception.Message}"]);
        }

        return Validate(status);
    }

    private static void RequireText(string? value, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"缺少 {name}。");
        }
    }

    private static bool IsPort(int port) => port is >= 1 and <= 65535;

    // "//host/..." 是协议相对地址，会把转发目标换成别的主机。
    private static bool IsRelativePath(string value) =>
        value[0] == '/'
        && !value.StartsWith("//", StringComparison.Ordinal)
        && value.IndexOfAny(['?', '#', '\\']) < 0;

    private static bool IsSha256Hex(string value) =>
        value.Length == Sha256HexLength && value.All(char.IsAsciiHexDigit);
}
