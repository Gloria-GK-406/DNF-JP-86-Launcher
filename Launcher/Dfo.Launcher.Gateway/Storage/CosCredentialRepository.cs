using Dfo.Launcher.Gateway.Downloads;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary>后台保存的授权 key，连同保存时间与验证时用的版本。</summary>
public sealed record SavedCosCredentials(CosCredentials Credentials, DateTimeOffset SavedAt, string? VerifiedVersion);

/// <summary>
/// <c>cos_credentials</c> 单行表：后台填写并验证通过的授权 key。SecretKey 按原文保存：
/// 网关签名时必须拿到原文，主机被攻破时任何加密都挡不住，止损靠禁用子账号密钥。
/// </summary>
public sealed class CosCredentialRepository(GatewayDatabase database)
{
    public SavedCosCredentials? Load()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(
            connection,
            "SELECT bucket, region, secret_id, secret_key, saved_at, verified_version FROM cos_credentials WHERE id = 1");
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new SavedCosCredentials(
            new CosCredentials(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)),
            GatewayDatabase.FromDb(reader.GetInt64(4)),
            reader.IsDBNull(5) ? null : reader.GetString(5));
    }

    public void Save(SqliteTransaction transaction, SavedCosCredentials saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        using var command = GatewayDatabase.Command(transaction, """
            INSERT INTO cos_credentials (id, bucket, region, secret_id, secret_key, saved_at, verified_version)
            VALUES (1, $bucket, $region, $secretId, $secretKey, $savedAt, $verifiedVersion)
            ON CONFLICT (id) DO UPDATE SET bucket = excluded.bucket, region = excluded.region,
                secret_id = excluded.secret_id, secret_key = excluded.secret_key,
                saved_at = excluded.saved_at, verified_version = excluded.verified_version
            """);
        command.Parameters.AddWithValue("$bucket", saved.Credentials.Bucket);
        command.Parameters.AddWithValue("$region", saved.Credentials.Region);
        command.Parameters.AddWithValue("$secretId", saved.Credentials.SecretId);
        command.Parameters.AddWithValue("$secretKey", saved.Credentials.SecretKey);
        command.Parameters.AddWithValue("$savedAt", GatewayDatabase.ToDb(saved.SavedAt));
        command.Parameters.AddWithValue("$verifiedVersion", (object?)saved.VerifiedVersion ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
