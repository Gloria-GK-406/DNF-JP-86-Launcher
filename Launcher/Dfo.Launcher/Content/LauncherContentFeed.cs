using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Content;

/// <summary>资讯区的两个标签（设计稿第 9 节"公告 / 活动"）。</summary>
public enum NewsKind
{
    Notice,
    Event,
}

/// <summary>
/// 资讯区的一条。<see cref="Summary"/> 是公告正文或活动简介，纯文本。<see cref="Featured"/> 只用于活动：进行中且勾选了首页轮播。
/// 活动可以不填起止时间，此时 <see cref="Date"/> 为空。
/// </summary>
public sealed record NewsItem(NewsKind Kind, string Title, string? Summary, DateOnly? Date, bool Featured = false)
{
    /// <summary>活动开始时间（本地时间），详情浮层用；公告与未填开始时间的活动为空。</summary>
    public DateTime? StartsAt { get; init; }

    /// <summary>活动结束时间（本地时间），详情浮层用；公告与未填结束时间的活动为空。</summary>
    public DateTime? EndsAt { get; init; }
}

/// <summary>更新日志条目的来源：游戏版本或启动器版本。</summary>
public enum ChangelogKind
{
    Content,
    Launcher,
}

/// <summary>一个版本的更新内容；<see cref="Notes"/> 是运营填写的纯文本，原样显示（保留换行与空行）。</summary>
public sealed record ChangelogItem(ChangelogKind Kind, string Version, DateOnly Date, string Notes);

/// <summary>公告、活动与更新日志（设计稿第 4.2、8 节）。失败（网关不可达等）时返回 null，界面显示可重试的提示。</summary>
public interface ILauncherContentFeed
{
    /// <summary>公告（网关给出的顺序，新的在前）在前，活动在后。</summary>
    Task<IReadOnlyList<NewsItem>?> GetNewsAsync(CancellationToken cancellationToken);

    /// <summary>游戏与启动器的更新日志，新的在前。</summary>
    Task<IReadOnlyList<ChangelogItem>?> GetChangelogAsync(CancellationToken cancellationToken);
}

/// <summary>经网关读取资讯区与更新日志。</summary>
public sealed class GatewayContentFeed(IGatewayClient gateway) : ILauncherContentFeed
{
    /// <summary>更新日志只取第一页；网关单页上限为 100。</summary>
    public const int ChangelogPageSize = 50;

    public async Task<IReadOnlyList<NewsItem>?> GetNewsAsync(CancellationToken cancellationToken)
    {
        var notices = gateway.GetNoticesAsync(cancellationToken);
        var events = gateway.GetEventsAsync(cancellationToken);
        var (noticeResult, eventResult) = (await notices.ConfigureAwait(false), await events.ConfigureAwait(false));
        if (!noticeResult.Succeeded || !eventResult.Succeeded)
        {
            return null;
        }

        return
        [
            .. noticeResult.Value!.Select(notice => new NewsItem(
                NewsKind.Notice, notice.Title, notice.Body, LocalDate(notice.PublishedAt))),
            .. eventResult.Value!.Select(item => new NewsItem(
                NewsKind.Event,
                item.Name,
                string.IsNullOrEmpty(item.Summary) ? null : item.Summary,
                item.StartsAt is { } starts ? LocalDate(starts) : null,
                item.Carousel)
            {
                StartsAt = item.StartsAt?.ToLocalTime().DateTime,
                EndsAt = item.EndsAt?.ToLocalTime().DateTime,
            }),
        ];
    }

    public async Task<IReadOnlyList<ChangelogItem>?> GetChangelogAsync(CancellationToken cancellationToken)
    {
        var page = await gateway.GetChangelogAsync(1, ChangelogPageSize, cancellationToken).ConfigureAwait(false);
        if (!page.Succeeded)
        {
            return null;
        }

        return
        [
            .. page.Value!.Items.Select(entry => new ChangelogItem(
                entry.Kind == ChangelogKinds.Launcher ? ChangelogKind.Launcher : ChangelogKind.Content,
                entry.Version,
                LocalDate(entry.AddedAt),
                entry.Notes)),
        ];
    }

    private static DateOnly LocalDate(DateTimeOffset value) => DateOnly.FromDateTime(value.ToLocalTime().DateTime);
}
