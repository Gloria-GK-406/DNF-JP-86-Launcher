using Dfo.Launcher.Gateway.Storage;
using Microsoft.Data.Sqlite;

namespace Dfo.Launcher.Gateway.Services;

/// <summary>操作记录的 <c>action</c> 取值。</summary>
public static class AuditActions
{
    public const string ServerBind = "server.bind";
    public const string MaintenanceOn = "maintenance.on";
    public const string MaintenanceOff = "maintenance.off";
    public const string NoticeAdd = "notice.add";
    public const string NoticeDelete = "notice.delete";
    public const string EventCreate = "event.create";
    public const string EventUpdate = "event.update";
    public const string EventDelete = "event.delete";
    public const string ContentAdd = "content.add";
    public const string LauncherAdd = "launcher.add";
    public const string CosAdd = "cos.add";
    public const string CosReplace = "cos.replace";
}

/// <summary>操作记录的一页，新的在前。</summary>
public sealed record AuditPage(IReadOnlyList<AuditEntry> Items, int Page, int PageSize, int Total);

/// <summary>操作记录：只追加、可查询，不提供修改与删除（RQ-015）。</summary>
public sealed class AuditService(AuditRepository repository, GatewayDatabase database, TimeProvider timeProvider)
{
    public const int MaxPageSize = 100;

    public AuditEntry Append(string action, string target) =>
        database.Write(transaction => this.Append(transaction, action, target));

    /// <summary>在调用方的事务里追加，使操作本身与记录同时提交或同时回滚。</summary>
    public AuditEntry Append(SqliteTransaction transaction, string action, string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(action);
        ArgumentNullException.ThrowIfNull(target);
        return repository.Append(transaction, timeProvider.GetUtcNow(), action, target);
    }

    public AuditPage List(int page = 1, int pageSize = 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaxPageSize);
        var (items, total) = repository.List((long)(page - 1) * pageSize, pageSize);
        return new AuditPage(items, page, pageSize, total);
    }
}
