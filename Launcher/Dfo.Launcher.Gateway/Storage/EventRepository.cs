using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary>活动的可编辑字段。起止时间均可为空。</summary>
public sealed record EventInput(
    string Name,
    string Summary,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    bool Carousel);

/// <summary>一条活动记录（含后台需要的创建与修改时间）。</summary>
public sealed record EventRecord
{
    public required long Id { get; init; }

    public required string Name { get; init; }

    public required string Summary { get; init; }

    public DateTimeOffset? StartsAt { get; init; }

    public DateTimeOffset? EndsAt { get; init; }

    public required bool Carousel { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary><c>events</c>：增删改查。</summary>
public sealed class EventRepository(GatewayDatabase database)
{
    private const string Columns = "id, name, summary, starts_at, ends_at, carousel, created_at, updated_at";

    // 起止时间升序（空的开始时间排最前），同一时间按创建顺序。
    private const string Order = " ORDER BY starts_at ASC, id ASC";

    public EventRecord Insert(SqliteTransaction transaction, EventInput input, DateTimeOffset now)
    {
        using var command = GatewayDatabase.Command(transaction, """
            INSERT INTO events (name, summary, starts_at, ends_at, carousel, created_at, updated_at)
            VALUES ($name, $summary, $startsAt, $endsAt, $carousel, $now, $now)
            RETURNING
            """ + " " + Columns);
        Bind(command, input, now);
        using var reader = command.ExecuteReader();
        reader.Read();
        return Read(reader);
    }

    /// <summary>修改并返回新值；不存在时返回 null。</summary>
    public EventRecord? Update(SqliteTransaction transaction, long id, EventInput input, DateTimeOffset now)
    {
        using var command = GatewayDatabase.Command(transaction, """
            UPDATE events SET name = $name, summary = $summary, starts_at = $startsAt, ends_at = $endsAt,
                carousel = $carousel, updated_at = $now
            WHERE id = $id
            RETURNING
            """ + " " + Columns);
        Bind(command, input, now);
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public EventRecord? Delete(SqliteTransaction transaction, long id)
    {
        using var command = GatewayDatabase.Command(transaction, "DELETE FROM events WHERE id = $id RETURNING " + Columns);
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public EventRecord? Get(long id)
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT " + Columns + " FROM events WHERE id = $id");
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public IReadOnlyList<EventRecord> List()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT " + Columns + " FROM events" + Order);
        return ReadAll(command);
    }

    /// <summary>进行中：<c>(starts_at 为空或 ≤ now) 且 (ends_at 为空或 &gt; now)</c>。</summary>
    public IReadOnlyList<EventRecord> ListActive(DateTimeOffset now)
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(
            connection,
            "SELECT " + Columns + " FROM events WHERE (starts_at IS NULL OR starts_at <= $now) AND (ends_at IS NULL OR ends_at > $now)" + Order);
        command.Parameters.AddWithValue("$now", GatewayDatabase.ToDb(now));
        return ReadAll(command);
    }

    /// <summary>勾选轮播且尚未结束的活动数，可排除一个 id（修改时排除自身）。</summary>
    public int CountCarouselNotEnded(SqliteTransaction transaction, DateTimeOffset now, long? excludeId)
    {
        using var command = GatewayDatabase.Command(
            transaction,
            "SELECT COUNT(*) FROM events WHERE carousel = 1 AND (ends_at IS NULL OR ends_at > $now) AND id <> $exclude");
        command.Parameters.AddWithValue("$now", GatewayDatabase.ToDb(now));
        command.Parameters.AddWithValue("$exclude", excludeId ?? -1);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Bind(SqliteCommand command, EventInput input, DateTimeOffset now)
    {
        command.Parameters.AddWithValue("$name", input.Name);
        command.Parameters.AddWithValue("$summary", input.Summary);
        command.Parameters.AddWithValue("$startsAt", (object?)GatewayDatabase.ToDb(input.StartsAt) ?? DBNull.Value);
        command.Parameters.AddWithValue("$endsAt", (object?)GatewayDatabase.ToDb(input.EndsAt) ?? DBNull.Value);
        command.Parameters.AddWithValue("$carousel", input.Carousel ? 1 : 0);
        command.Parameters.AddWithValue("$now", GatewayDatabase.ToDb(now));
    }

    private static List<EventRecord> ReadAll(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var items = new List<EventRecord>();
        while (reader.Read())
        {
            items.Add(Read(reader));
        }

        return items;
    }

    private static EventRecord Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Name = reader.GetString(1),
        Summary = reader.GetString(2),
        StartsAt = reader.IsDBNull(3) ? null : GatewayDatabase.FromDb(reader.GetInt64(3)),
        EndsAt = reader.IsDBNull(4) ? null : GatewayDatabase.FromDb(reader.GetInt64(4)),
        Carousel = reader.GetInt64(5) != 0,
        CreatedAt = GatewayDatabase.FromDb(reader.GetInt64(6)),
        UpdatedAt = GatewayDatabase.FromDb(reader.GetInt64(7)),
    };
}
