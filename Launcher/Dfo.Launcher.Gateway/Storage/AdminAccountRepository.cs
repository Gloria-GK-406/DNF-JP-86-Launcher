using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary>后台唯一账号的密码哈希（PBKDF2，BD-005）。哈希与盐为 base64。</summary>
public sealed record AdminAccount(string PasswordHash, string Salt, int Iterations);

/// <summary><c>admin_account</c> 单行表。</summary>
public sealed class AdminAccountRepository(GatewayDatabase database)
{
    private const string SelectSql = "SELECT password_hash, salt, iterations FROM admin_account WHERE id = 1";

    public AdminAccount? Get()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, SelectSql);
        return Read(command);
    }

    public AdminAccount? Get(SqliteTransaction transaction)
    {
        using var command = GatewayDatabase.Command(transaction, SelectSql);
        return Read(command);
    }

    /// <summary>创建或覆盖账号。</summary>
    public void Save(SqliteTransaction transaction, AdminAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        using var command = GatewayDatabase.Command(transaction, """
            INSERT INTO admin_account (id, password_hash, salt, iterations) VALUES (1, $hash, $salt, $iterations)
            ON CONFLICT (id) DO UPDATE SET password_hash = excluded.password_hash, salt = excluded.salt,
                iterations = excluded.iterations
            """);
        command.Parameters.AddWithValue("$hash", account.PasswordHash);
        command.Parameters.AddWithValue("$salt", account.Salt);
        command.Parameters.AddWithValue("$iterations", account.Iterations);
        command.ExecuteNonQuery();
    }

    private static AdminAccount? Read(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        return reader.Read() ? new AdminAccount(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)) : null;
    }
}
