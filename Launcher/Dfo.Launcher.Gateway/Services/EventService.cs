using System.Globalization;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Services;

/// <summary>活动：创建、编辑、删除与查询（RQ-015、设计稿第 8 节）。</summary>
public sealed class EventService(
    EventRepository repository,
    GatewayDatabase database,
    AuditService audit,
    TimeProvider timeProvider)
{
    /// <summary>名称上限，与定稿原型一致。</summary>
    public const int MaxNameLength = 40;

    /// <summary>简介上限，与定稿原型一致。</summary>
    public const int MaxSummaryLength = 80;

    /// <summary>勾选轮播且尚未结束的活动最多几个。</summary>
    public const int MaxCarousel = 5;

    public EventRecord Create(EventInput input)
    {
        Validate(input);
        return database.Write(transaction =>
        {
            var now = timeProvider.GetUtcNow();
            EnsureCarouselRoom(transaction, input, now, excludeId: null);
            var created = repository.Insert(transaction, input, now);
            audit.Append(transaction, AuditActions.EventCreate, Describe(created));
            return created;
        });
    }

    /// <summary>修改活动；不存在时返回 null。</summary>
    public EventRecord? Update(long id, EventInput input)
    {
        Validate(input);
        if (repository.Get(id) is null)
        {
            return null;
        }

        return database.Write(transaction =>
        {
            var now = timeProvider.GetUtcNow();
            EnsureCarouselRoom(transaction, input, now, excludeId: id);
            var updated = repository.Update(transaction, id, input, now);
            if (updated is not null)
            {
                audit.Append(transaction, AuditActions.EventUpdate, Describe(updated));
            }

            return updated;
        });
    }

    /// <summary>删除活动；不存在时返回 false。</summary>
    public bool Delete(long id) =>
        database.Write(transaction =>
        {
            var deleted = repository.Delete(transaction, id);
            if (deleted is not null)
            {
                audit.Append(transaction, AuditActions.EventDelete, Describe(deleted));
            }

            return deleted is not null;
        });

    public EventRecord? Get(long id) => repository.Get(id);

    /// <summary>全部活动（后台看板）。</summary>
    public IReadOnlyList<EventRecord> List() => repository.List();

    /// <summary>当前进行中的活动（公开 API），按开始时间排序。</summary>
    public IReadOnlyList<EventItem> Active() =>
        [.. repository.ListActive(timeProvider.GetUtcNow()).Select(record => new EventItem
        {
            Id = record.Id,
            Name = record.Name,
            Summary = record.Summary,
            StartsAt = record.StartsAt,
            EndsAt = record.EndsAt,
            Carousel = record.Carousel,
        })];

    private static void Validate(EventInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        TextRules.Require(input.Name, "name", "名称", MaxNameLength, errors);
        if (input.Summary is null)
        {
            errors["summary"] = "简介不能为 null。";
        }
        else
        {
            TextRules.Limit(input.Summary, "summary", "简介", MaxSummaryLength, errors);
        }

        if (input.StartsAt is { } starts && input.EndsAt is { } ends && ends <= starts)
        {
            errors["endsAt"] = "结束时间必须晚于开始时间。";
        }

        TextRules.ThrowIfAny(errors);
    }

    // 已结束的活动不再显示，不占轮播名额；即将开始与进行中的都占。
    private void EnsureCarouselRoom(Microsoft.Data.Sqlite.SqliteTransaction transaction, EventInput input, DateTimeOffset now, long? excludeId)
    {
        var ended = input.EndsAt is { } ends && ends <= now;
        if (!input.Carousel || ended)
        {
            return;
        }

        if (repository.CountCarouselNotEnded(transaction, now, excludeId) >= MaxCarousel)
        {
            throw new GatewayValidationException("carousel", $"首页轮播最多 {MaxCarousel} 个活动（已结束的不计）。");
        }
    }

    private static string Describe(EventRecord record) =>
        string.Create(CultureInfo.InvariantCulture, $"#{record.Id} {record.Name}");
}
