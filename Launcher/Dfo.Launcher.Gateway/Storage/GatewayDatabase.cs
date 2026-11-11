using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Storage;

/// <summary>
/// 网关的 SQLite 数据库：第一次打开连接时建表并记录 <c>schema_version</c>。
/// 时间一律存 UTC Unix 毫秒（INTEGER），排序与区间比较不依赖文本格式。
/// </summary>
public sealed class GatewayDatabase
{
    /// <summary>
    /// 2：新增 <c>download_grants</c>（下载链接签发记录）；3：新增 <c>cos_credentials</c>（后台填写的授权 key）。
    /// 旧库打开时自动建表并升级。
    /// </summary>
    public const int SchemaVersion = 3;

    // 单行表用 CHECK (id = 1) 固定行号；版本与操作记录用触发器禁止修改和删除（RQ-014、RQ-015）。
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS schema_version (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            version INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS gateway_state (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            maintenance INTEGER NOT NULL CHECK (maintenance IN (0, 1))
        );
        INSERT OR IGNORE INTO gateway_state (id, maintenance) VALUES (1, 0);
        CREATE TABLE IF NOT EXISTS server_binding (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            name TEXT NOT NULL,
            address TEXT NOT NULL,
            token TEXT NOT NULL,
            bound_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS server_snapshot (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            health TEXT NOT NULL,
            health_detail TEXT,
            last_polled_at INTEGER NOT NULL,
            last_success_at INTEGER,
            last_success_json TEXT
        );
        CREATE TABLE IF NOT EXISTS notices (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            title TEXT NOT NULL,
            body TEXT NOT NULL,
            published_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            summary TEXT NOT NULL,
            starts_at INTEGER,
            ends_at INTEGER,
            carousel INTEGER NOT NULL CHECK (carousel IN (0, 1)),
            created_at INTEGER NOT NULL,
            updated_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS content_versions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            version TEXT NOT NULL,
            manifest_json TEXT NOT NULL,
            pvf_sha256 TEXT,
            notes TEXT NOT NULL,
            added_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS launcher_versions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            version TEXT NOT NULL,
            manifest_json TEXT NOT NULL,
            notes TEXT NOT NULL,
            added_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS audit_log (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            at INTEGER NOT NULL,
            action TEXT NOT NULL,
            target TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS admin_account (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            password_hash TEXT NOT NULL,
            salt TEXT NOT NULL,
            iterations INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS download_grants (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            at INTEGER NOT NULL,
            ip TEXT NOT NULL,
            version TEXT NOT NULL,
            objects INTEGER NOT NULL,
            bytes INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS cos_credentials (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            bucket TEXT NOT NULL,
            region TEXT NOT NULL,
            secret_id TEXT NOT NULL,
            secret_key TEXT NOT NULL,
            saved_at INTEGER NOT NULL,
            verified_version TEXT
        );
        CREATE INDEX IF NOT EXISTS download_grants_at ON download_grants (at);
        CREATE INDEX IF NOT EXISTS download_grants_ip_at ON download_grants (ip, at);
        CREATE TRIGGER IF NOT EXISTS content_versions_no_update BEFORE UPDATE ON content_versions
            BEGIN SELECT RAISE(ABORT, 'content_versions is append-only'); END;
        CREATE TRIGGER IF NOT EXISTS content_versions_no_delete BEFORE DELETE ON content_versions
            BEGIN SELECT RAISE(ABORT, 'content_versions is append-only'); END;
        CREATE TRIGGER IF NOT EXISTS launcher_versions_no_update BEFORE UPDATE ON launcher_versions
            BEGIN SELECT RAISE(ABORT, 'launcher_versions is append-only'); END;
        CREATE TRIGGER IF NOT EXISTS launcher_versions_no_delete BEFORE DELETE ON launcher_versions
            BEGIN SELECT RAISE(ABORT, 'launcher_versions is append-only'); END;
        CREATE TRIGGER IF NOT EXISTS audit_log_no_update BEFORE UPDATE ON audit_log
            BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;
        CREATE TRIGGER IF NOT EXISTS audit_log_no_delete BEFORE DELETE ON audit_log
            BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;
        """;

    private readonly string connectionString;
    private readonly Lock initializeGate = new();
    private volatile bool initialized;

    public GatewayDatabase(IOptions<GatewayOptions> options, IHostEnvironment environment)
        : this(ResolvePath(options.Value.DatabasePath, environment.ContentRootPath))
    {
    }

    /// <param name="filePath">数据库文件的绝对路径。</param>
    public GatewayDatabase(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.FilePath = Path.GetFullPath(filePath);
        this.connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = this.FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    public string FilePath { get; }

    public static string ResolvePath(string databasePath, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new InvalidOperationException($"配置项 {GatewayOptions.SectionName}:DatabasePath 不能为空。");
        }

        return Path.GetFullPath(databasePath, contentRoot);
    }

    public static long ToDb(DateTimeOffset value) => value.ToUnixTimeMilliseconds();

    public static long? ToDb(DateTimeOffset? value) => value?.ToUnixTimeMilliseconds();

    public static DateTimeOffset FromDb(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value);

    /// <summary>打开一个连接；第一次调用时建库建表。</summary>
    public SqliteConnection Open()
    {
        this.EnsureInitialized();
        var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>在一个立即加写锁的事务里执行 <paramref name="action"/> 并提交。</summary>
    public T Write<T>(Func<SqliteTransaction, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var connection = this.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var result = action(transaction);
        transaction.Commit();
        return result;
    }

    public void Write(Action<SqliteTransaction> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        this.Write(transaction =>
        {
            action(transaction);
            return true;
        });
    }

    public static SqliteCommand Command(SqliteTransaction transaction, string sql)
    {
        var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    public static SqliteCommand Command(SqliteConnection connection, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private void EnsureInitialized()
    {
        if (this.initialized)
        {
            return;
        }

        lock (this.initializeGate)
        {
            if (this.initialized)
            {
                return;
            }

            if (Path.GetDirectoryName(this.FilePath) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            using var connection = new SqliteConnection(this.connectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText = SchemaSql;
                create.ExecuteNonQuery();
            }

            using (var read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT version FROM schema_version WHERE id = 1";
                var existing = read.ExecuteScalar();
                if (existing is null)
                {
                    using var insert = connection.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = "INSERT INTO schema_version (id, version) VALUES (1, $version)";
                    insert.Parameters.AddWithValue("$version", SchemaVersion);
                    insert.ExecuteNonQuery();
                }
                else if (Convert.ToInt64(existing, System.Globalization.CultureInfo.InvariantCulture) > SchemaVersion)
                {
                    throw new InvalidOperationException(
                        $"数据库 {this.FilePath} 的结构版本为 {existing}，高于本网关支持的 {SchemaVersion}。");
                }
                else if (Convert.ToInt64(existing, System.Globalization.CultureInfo.InvariantCulture) < SchemaVersion)
                {
                    // 新表都是 CREATE ... IF NOT EXISTS，上面已经建好；这里只记下新的结构版本。
                    using var update = connection.CreateCommand();
                    update.Transaction = transaction;
                    update.CommandText = "UPDATE schema_version SET version = $version WHERE id = 1";
                    update.Parameters.AddWithValue("$version", SchemaVersion);
                    update.ExecuteNonQuery();
                }
            }

            transaction.Commit();
            this.initialized = true;
        }
    }
}
