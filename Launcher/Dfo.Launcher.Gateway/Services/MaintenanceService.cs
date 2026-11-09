using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Services;

/// <summary>
/// 维护开关（设计稿第 4.4 节）：只有开放与维护两态，由运营手动切换。
/// 与服务端健康没有任何关联：切换时不检查服务端，服务端失联也不会自动进入维护。
/// </summary>
public sealed class MaintenanceService
{
    private readonly GatewayDatabase database;
    private readonly GatewayStateRepository repository;
    private readonly AuditService audit;
    private readonly Lock gate = new();
    private volatile bool maintenance;

    public MaintenanceService(GatewayDatabase database, GatewayStateRepository repository, AuditService audit)
    {
        this.database = database;
        this.repository = repository;
        this.audit = audit;
        this.maintenance = repository.GetMaintenance();
    }

    /// <summary>是否处于维护中。</summary>
    public bool Get() => this.maintenance;

    /// <summary>切换维护开关；值有变化时持久化并写操作记录。</summary>
    public Task SetAsync(bool value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (this.gate)
        {
            if (this.maintenance == value)
            {
                return Task.CompletedTask;
            }

            this.database.Write(transaction =>
            {
                this.repository.SetMaintenance(transaction, value);
                this.audit.Append(transaction, value ? AuditActions.MaintenanceOn : AuditActions.MaintenanceOff, "gateway");
            });
            this.maintenance = value;
        }

        return Task.CompletedTask;
    }
}
