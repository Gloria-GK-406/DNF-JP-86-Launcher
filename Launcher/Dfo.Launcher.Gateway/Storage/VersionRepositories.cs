using Dfo.Launcher.Contracts.Gateway;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary>一条游戏或启动器版本记录。<see cref="ManifestJson"/> 是添加时的版本文件原文。</summary>
public sealed record VersionRecord
{
    public required long Id { get; init; }

    public required string Version { get; init; }

    public required string ManifestJson { get; init; }

    /// <summary>版本文件中 <c>Script.pvf</c> 的 sha256（小写）；启动器版本或不含该条目时为 null。</summary>
    public string? PvfSha256 { get; init; }

    public required string Notes { get; init; }

    public required DateTimeOffset AddedAt { get; init; }
}

/// <summary><c>content_versions</c>：只插入与查询（表上有禁止修改与删除的触发器）。</summary>
public sealed class ContentVersionRepository(GatewayDatabase database)
{
    private const string Columns = "id, version, manifest_json, pvf_sha256, notes, added_at";

    /// <summary>有效版本：最后添加的一条。</summary>
    public VersionRecord? GetLatest()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT " + Columns + " FROM content_versions ORDER BY id DESC LIMIT 1");
        return ReadSingle(command);
    }

    public VersionRecord? GetLatest(SqliteTransaction transaction)
    {
        using var command = GatewayDatabase.Command(transaction, "SELECT " + Columns + " FROM content_versions ORDER BY id DESC LIMIT 1");
        return ReadSingle(command);
    }

    /// <summary>全部版本，新的在前（后台版本列表）。</summary>
    public IReadOnlyList<VersionRecord> List()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT " + Columns + " FROM content_versions ORDER BY id DESC");
        return ReadAll(command);
    }

    public VersionRecord Insert(SqliteTransaction transaction, string version, string manifestJson, string? pvfSha256, string notes, DateTimeOffset addedAt)
    {
        using var command = GatewayDatabase.Command(transaction, """
            INSERT INTO content_versions (version, manifest_json, pvf_sha256, notes, added_at)
            VALUES ($version, $manifest, $pvf, $notes, $at)
            RETURNING
            """ + " " + Columns);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$manifest", manifestJson);
        command.Parameters.AddWithValue("$pvf", (object?)pvfSha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("$notes", notes);
        command.Parameters.AddWithValue("$at", GatewayDatabase.ToDb(addedAt));
        return ReadSingle(command)!;
    }

    private static VersionRecord? ReadSingle(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static List<VersionRecord> ReadAll(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var items = new List<VersionRecord>();
        while (reader.Read())
        {
            items.Add(Read(reader));
        }

        return items;
    }

    private static VersionRecord Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Version = reader.GetString(1),
        ManifestJson = reader.GetString(2),
        PvfSha256 = reader.IsDBNull(3) ? null : reader.GetString(3),
        Notes = reader.GetString(4),
        AddedAt = GatewayDatabase.FromDb(reader.GetInt64(5)),
    };
}

/// <summary><c>launcher_versions</c>：只插入与查询（表上有禁止修改与删除的触发器）。</summary>
public sealed class LauncherVersionRepository(GatewayDatabase database)
{
    private const string Columns = "id, version, manifest_json, notes, added_at";

    /// <summary>有效版本：最后添加的一条。</summary>
    public VersionRecord? GetLatest()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT " + Columns + " FROM launcher_versions ORDER BY id DESC LIMIT 1");
        return ReadSingle(command);
    }

    public VersionRecord? GetLatest(SqliteTransaction transaction)
    {
        using var command = GatewayDatabase.Command(transaction, "SELECT " + Columns + " FROM launcher_versions ORDER BY id DESC LIMIT 1");
        return ReadSingle(command);
    }

    /// <summary>全部版本，新的在前（后台版本列表）。</summary>
    public IReadOnlyList<VersionRecord> List()
    {
        using var connection = database.Open();
        using var command = GatewayDatabase.Command(connection, "SELECT " + Columns + " FROM launcher_versions ORDER BY id DESC");
        return ReadAll(command);
    }

    public VersionRecord Insert(SqliteTransaction transaction, string version, string manifestJson, string notes, DateTimeOffset addedAt)
    {
        using var command = GatewayDatabase.Command(transaction, """
            INSERT INTO launcher_versions (version, manifest_json, notes, added_at)
            VALUES ($version, $manifest, $notes, $at)
            RETURNING
            """ + " " + Columns);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$manifest", manifestJson);
        command.Parameters.AddWithValue("$notes", notes);
        command.Parameters.AddWithValue("$at", GatewayDatabase.ToDb(addedAt));
        return ReadSingle(command)!;
    }

    private static VersionRecord? ReadSingle(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static List<VersionRecord> ReadAll(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var items = new List<VersionRecord>();
        while (reader.Read())
        {
            items.Add(Read(reader));
        }

        return items;
    }

    private static VersionRecord Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Version = reader.GetString(1),
        ManifestJson = reader.GetString(2),
        Notes = reader.GetString(3),
        AddedAt = GatewayDatabase.FromDb(reader.GetInt64(4)),
    };
}

/// <summary>更新日志：游戏与启动器版本记录合并，按添加时间倒序。</summary>
public sealed class ChangelogRepository(GatewayDatabase database)
{
    public (IReadOnlyList<ChangelogEntry> Items, int Total) Page(long offset, int limit)
    {
        using var connection = database.Open();
        int total;
        using (var count = GatewayDatabase.Command(
            connection,
            "SELECT (SELECT COUNT(*) FROM content_versions) + (SELECT COUNT(*) FROM launcher_versions)"))
        {
            total = Convert.ToInt32(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        // 同一毫秒添加的两条按 kind、id 倒序，保证分页稳定。
        using var command = GatewayDatabase.Command(connection, """
            SELECT kind, version, added_at, notes FROM (
                SELECT 'content' AS kind, id, version, added_at, notes FROM content_versions
                UNION ALL
                SELECT 'launcher' AS kind, id, version, added_at, notes FROM launcher_versions
            )
            ORDER BY added_at DESC, kind DESC, id DESC
            LIMIT $limit OFFSET $offset
            """);
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        var items = new List<ChangelogEntry>();
        while (reader.Read())
        {
            items.Add(new ChangelogEntry
            {
                Kind = reader.GetString(0) == "content" ? ChangelogKinds.Content : ChangelogKinds.Launcher,
                Version = reader.GetString(1),
                AddedAt = GatewayDatabase.FromDb(reader.GetInt64(2)),
                Notes = reader.GetString(3),
            });
        }

        return (items, total);
    }
}
