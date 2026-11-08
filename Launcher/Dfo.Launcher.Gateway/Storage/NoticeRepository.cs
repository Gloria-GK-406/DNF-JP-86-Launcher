using Dfo.Launcher.Contracts.Gateway;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary><c>notices</c>：只增删（RQ-015）。</summary>
public sealed class NoticeRepository(GatewayDatabase database)
{
    private const string Columns = "id, title, body, published_at";

    public NoticeItem Insert(SqliteTransaction transaction, string title, string body, DateTimeOffset publishedAt)
    {
        using var command = GatewayDatabase.Command(
            transaction,
            "INSERT INTO notices (title, body, published_at) VALUES ($title, $body, $at) RETURNING " + Columns);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$body", body);
        command.Parameters.AddWithValue("$at", GatewayDatabase.ToDb(publishedAt));
        using var reader = command.ExecuteReader();
        reader.Read();
        return Read(reader);
    }

    /// <summary>删除并返回被删的公告；不存在时返回 null。</summary>
    public NoticeItem? Delete(SqliteTransaction transaction, long id)
    {
        using var command = GatewayDatabase.Command(transaction, "DELETE FROM notices WHERE id = $id RETURNING " + Columns);
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>新的在前；<paramref name="limit"/> 为 null 时返回全部。</summary>
    public IReadOnlyList<NoticeItem> List(int? limit = null)
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(
            connection,
            "SELECT " + Columns + " FROM notices ORDER BY published_at DESC, id DESC LIMIT $limit");
        command.Parameters.AddWithValue("$limit", limit ?? -1);
        using var reader = command.ExecuteReader();
        var items = new List<NoticeItem>();
        while (reader.Read())
        {
            items.Add(Read(reader));
        }

        return items;
    }

    private static NoticeItem Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Title = reader.GetString(1),
        Body = reader.GetString(2),
        PublishedAt = GatewayDatabase.FromDb(reader.GetInt64(3)),
    };
}
