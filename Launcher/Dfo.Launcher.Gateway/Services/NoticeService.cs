using System.Globalization;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Services;

/// <summary>公告：只能添加和删除，不能修改（RQ-015、设计稿第 8 节）。</summary>
public sealed class NoticeService(
    NoticeRepository repository,
    GatewayDatabase database,
    AuditService audit,
    TimeProvider timeProvider)
{
    public const int MaxTitleLength = 40;
    public const int MaxBodyLength = 200;

    /// <summary>启动器只显示最新的几条。</summary>
    public const int PublicCount = 5;

    /// <summary>添加公告，发布时间为当前时间。标题 ≤40 字、内容 ≤200 字，均不能为空；文本原样保存。</summary>
    public NoticeItem Add(string title, string body)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        TextRules.Require(title, "title", "标题", MaxTitleLength, errors);
        TextRules.Require(body, "body", "内容", MaxBodyLength, errors);
        TextRules.ThrowIfAny(errors);

        return database.Write(transaction =>
        {
            var notice = repository.Insert(transaction, title, body, timeProvider.GetUtcNow());
            audit.Append(transaction, AuditActions.NoticeAdd, Describe(notice));
            return notice;
        });
    }

    /// <summary>删除公告；不存在时返回 false。</summary>
    public bool Delete(long id) =>
        database.Write(transaction =>
        {
            var deleted = repository.Delete(transaction, id);
            if (deleted is not null)
            {
                audit.Append(transaction, AuditActions.NoticeDelete, Describe(deleted));
            }

            return deleted is not null;
        });

    /// <summary>全部公告，新的在前（后台）。</summary>
    public IReadOnlyList<NoticeItem> List() => repository.List();

    /// <summary>最新 <see cref="PublicCount"/> 条，新的在前（公开 API）。</summary>
    public IReadOnlyList<NoticeItem> Latest() => repository.List(PublicCount);

    private static string Describe(NoticeItem notice) =>
        string.Create(CultureInfo.InvariantCulture, $"#{notice.Id} {notice.Title}");
}
