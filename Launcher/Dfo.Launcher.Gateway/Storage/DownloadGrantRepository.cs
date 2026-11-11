using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary>
/// <c>download_grants</c>：每次签发下载链接记一行（IP、版本、对象数、按 <c>zsize ?? size</c> 计的字节数），
/// 用来按 IP 每天、全局每月统计签发量。记的是签发量，不是实际下载量。
/// </summary>
public sealed class DownloadGrantRepository(GatewayDatabase database)
{
    public void Insert(SqliteTransaction transaction, DateTimeOffset at, string ip, string version, int objects, long bytes)
    {
        using var command = GatewayDatabase.Command(
            transaction,
            "INSERT INTO download_grants (at, ip, version, objects, bytes) VALUES ($at, $ip, $version, $objects, $bytes)");
        command.Parameters.AddWithValue("$at", GatewayDatabase.ToDb(at));
        command.Parameters.AddWithValue("$ip", ip);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$objects", objects);
        command.Parameters.AddWithValue("$bytes", bytes);
        command.ExecuteNonQuery();
    }

    /// <summary><paramref name="since"/> 之后签发的字节数；<paramref name="ip"/> 为 null 时统计全部。</summary>
    public long SumSince(SqliteTransaction transaction, DateTimeOffset since, string? ip)
    {
        using var command = GatewayDatabase.Command(
            transaction,
            ip is null
                ? "SELECT COALESCE(SUM(bytes), 0) FROM download_grants WHERE at >= $since"
                : "SELECT COALESCE(SUM(bytes), 0) FROM download_grants WHERE ip = $ip AND at >= $since");
        command.Parameters.AddWithValue("$since", GatewayDatabase.ToDb(since));
        if (ip is not null)
        {
            command.Parameters.AddWithValue("$ip", ip);
        }

        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>后台用：<paramref name="since"/> 之后的签发总量。</summary>
    public long SumSince(DateTimeOffset since)
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT COALESCE(SUM(bytes), 0) FROM download_grants WHERE at >= $since");
        command.Parameters.AddWithValue("$since", GatewayDatabase.ToDb(since));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
