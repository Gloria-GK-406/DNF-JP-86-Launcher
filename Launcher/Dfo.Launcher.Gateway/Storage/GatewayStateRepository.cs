using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary><c>gateway_state</c> 单行表：维护开关。</summary>
public sealed class GatewayStateRepository(GatewayDatabase database)
{
    public bool GetMaintenance()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT maintenance FROM gateway_state WHERE id = 1");
        return command.ExecuteScalar() is long value && value != 0;
    }

    public void SetMaintenance(SqliteTransaction transaction, bool maintenance)
    {
        using var command = GatewayDatabase.Command(transaction, "UPDATE gateway_state SET maintenance = $value WHERE id = 1");
        command.Parameters.AddWithValue("$value", maintenance ? 1 : 0);
        command.ExecuteNonQuery();
    }
}
