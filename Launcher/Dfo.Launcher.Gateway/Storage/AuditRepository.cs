using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary>一条操作记录。</summary>
public sealed record AuditEntry(long Id, DateTimeOffset At, string Action, string Target);

/// <summary><c>audit_log</c>：只追加（表上有禁止修改与删除的触发器）。</summary>
public sealed class AuditRepository(GatewayDatabase database)
{
    public AuditEntry Append(SqliteTransaction transaction, DateTimeOffset at, string action, string target)
    {
        using var command = GatewayDatabase.Command(
            transaction,
            "INSERT INTO audit_log (at, action, target) VALUES ($at, $action, $target) RETURNING id");
        command.Parameters.AddWithValue("$at", GatewayDatabase.ToDb(at));
        command.Parameters.AddWithValue("$action", action);
        command.Parameters.AddWithValue("$target", target);
        var id = (long)command.ExecuteScalar()!;
        return new AuditEntry(id, at, action, target);
    }

    /// <summary>新的在前。</summary>
    public (IReadOnlyList<AuditEntry> Items, int Total) List(long offset, int limit)
    {
        using var connection = database.Open();
        int total;
        using (var count = GatewayDatabase.Command(connection, "SELECT COUNT(*) FROM audit_log"))
        {
            total = Convert.ToInt32(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        using var command = GatewayDatabase.Command(
            connection,
            "SELECT id, at, action, target FROM audit_log ORDER BY at DESC, id DESC LIMIT $limit OFFSET $offset");
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        var items = new List<AuditEntry>();
        while (reader.Read())
        {
            items.Add(new AuditEntry(
                reader.GetInt64(0),
                GatewayDatabase.FromDb(reader.GetInt64(1)),
                reader.GetString(2),
                reader.GetString(3)));
        }

        return (items, total);
    }
}
