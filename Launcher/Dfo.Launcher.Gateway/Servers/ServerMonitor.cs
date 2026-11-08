using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Servers;

/// <summary>
/// 绑定与快照的内存副本，启动时从数据库读出，修改时先写库再换内存。
/// 轮询与绑定的写入经同一把异步锁串行：一次轮询从读绑定到写快照是一个整体，
/// 更换绑定不会被正在进行的旧绑定轮询结果覆盖。
/// </summary>
public sealed class ServerMonitor
{
    private readonly GatewayDatabase database;
    private readonly ServerRepository repository;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile ServerState state;

    public ServerMonitor(GatewayDatabase database, ServerRepository repository)
    {
        this.database = database;
        this.repository = repository;
        this.state = repository.Load();
    }

    /// <summary>当前绑定与快照的一致视图。</summary>
    public ServerState Current => this.state;

    internal async Task<T> ExclusiveAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await this.gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>只能在 <see cref="ExclusiveAsync"/> 内调用。<paramref name="audit"/> 在同一事务里写操作记录。</summary>
    internal void ReplaceBinding(ServerBinding binding, ServerSnapshot snapshot, Action<Microsoft.Data.Sqlite.SqliteTransaction> audit)
    {
        this.database.Write(transaction =>
        {
            this.repository.SaveBinding(transaction, binding, snapshot);
            audit(transaction);
        });
        this.state = new ServerState(binding, snapshot);
    }

    /// <summary>只能在 <see cref="ExclusiveAsync"/> 内调用。</summary>
    internal void UpdateSnapshot(ServerBinding binding, ServerSnapshot snapshot)
    {
        this.database.Write(transaction => this.repository.SaveSnapshot(transaction, snapshot));
        this.state = new ServerState(binding, snapshot);
    }
}
