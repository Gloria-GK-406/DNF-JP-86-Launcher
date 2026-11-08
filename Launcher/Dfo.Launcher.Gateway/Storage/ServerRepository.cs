using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Gateway.Servers;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary><c>server_binding</c> 与 <c>server_snapshot</c> 两张单行表。</summary>
public sealed class ServerRepository(GatewayDatabase database)
{
    public ServerState Load()
    {
        using var connection = database.Open();
        ServerBinding? binding = null;
        using (var command = GatewayDatabase.Command(connection, "SELECT name, address, token, bound_at FROM server_binding WHERE id = 1"))
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                binding = new ServerBinding(
                    reader.GetString(0),
                    new Uri(reader.GetString(1), UriKind.Absolute),
                    reader.GetString(2),
                    GatewayDatabase.FromDb(reader.GetInt64(3)));
            }
        }

        if (binding is null)
        {
            return ServerState.Unbound;
        }

        ServerSnapshot? snapshot = null;
        using (var command = GatewayDatabase.Command(
            connection,
            "SELECT health, health_detail, last_polled_at, last_success_at, last_success_json FROM server_snapshot WHERE id = 1"))
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                var json = reader.IsDBNull(4) ? null : reader.GetString(4);
                snapshot = new ServerSnapshot
                {
                    Health = ParseHealth(reader.GetString(0)),
                    HealthDetail = reader.IsDBNull(1) ? null : reader.GetString(1),
                    LastPolledAt = GatewayDatabase.FromDb(reader.GetInt64(2)),
                    LastSuccessAt = reader.IsDBNull(3) ? null : GatewayDatabase.FromDb(reader.GetInt64(3)),
                    LastSuccessJson = json,
                    LastSuccess = GameServerStatusValidator.Parse(json) is { IsValid: true } parsed ? parsed.Status : null,
                };
            }
        }

        return new ServerState(binding, snapshot);
    }

    /// <summary>覆盖绑定，并用 <paramref name="snapshot"/> 替换快照。</summary>
    public void SaveBinding(SqliteTransaction transaction, ServerBinding binding, ServerSnapshot snapshot)
    {
        using (var command = GatewayDatabase.Command(transaction, """
            INSERT INTO server_binding (id, name, address, token, bound_at) VALUES (1, $name, $address, $token, $boundAt)
            ON CONFLICT (id) DO UPDATE SET name = excluded.name, address = excluded.address,
                token = excluded.token, bound_at = excluded.bound_at
            """))
        {
            command.Parameters.AddWithValue("$name", binding.Name);
            command.Parameters.AddWithValue("$address", binding.Address.AbsoluteUri);
            command.Parameters.AddWithValue("$token", binding.Token);
            command.Parameters.AddWithValue("$boundAt", GatewayDatabase.ToDb(binding.BoundAt));
            command.ExecuteNonQuery();
        }

        this.SaveSnapshot(transaction, snapshot);
    }

    public void SaveSnapshot(SqliteTransaction transaction, ServerSnapshot snapshot)
    {
        using var command = GatewayDatabase.Command(transaction, """
            INSERT INTO server_snapshot (id, health, health_detail, last_polled_at, last_success_at, last_success_json)
            VALUES (1, $health, $detail, $polledAt, $successAt, $successJson)
            ON CONFLICT (id) DO UPDATE SET health = excluded.health, health_detail = excluded.health_detail,
                last_polled_at = excluded.last_polled_at, last_success_at = excluded.last_success_at,
                last_success_json = excluded.last_success_json
            """);
        command.Parameters.AddWithValue("$health", FormatHealth(snapshot.Health));
        command.Parameters.AddWithValue("$detail", (object?)snapshot.HealthDetail ?? DBNull.Value);
        command.Parameters.AddWithValue("$polledAt", GatewayDatabase.ToDb(snapshot.LastPolledAt));
        command.Parameters.AddWithValue("$successAt", (object?)GatewayDatabase.ToDb(snapshot.LastSuccessAt) ?? DBNull.Value);
        command.Parameters.AddWithValue("$successJson", (object?)snapshot.LastSuccessJson ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public static string FormatHealth(ServerHealth health) => health switch
    {
        ServerHealth.Healthy => "healthy",
        ServerHealth.Invalid => "invalid",
        ServerHealth.Unreachable => "unreachable",
        _ => throw new ArgumentOutOfRangeException(nameof(health), health, null),
    };

    private static ServerHealth ParseHealth(string text) => text switch
    {
        "healthy" => ServerHealth.Healthy,
        "invalid" => ServerHealth.Invalid,
        "unreachable" => ServerHealth.Unreachable,
        _ => throw new InvalidDataException($"server_snapshot.health 取值未知：{text}"),
    };
}
