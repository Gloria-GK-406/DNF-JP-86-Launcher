using Dfo.Launcher.Content;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Tests.Shell;

namespace Dfo.Launcher.Tests.Content;

public sealed class GatewayContentFeedTests
{
    private static readonly TimeSpan Offset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 10));

    [Fact]
    public async Task Notices_and_events_keep_gateway_order_and_only_carousel_events_are_featured()
    {
        var gateway = new FakeGateway
        {
            Notices = new(
            [
                new NoticeItem { Id = 2, Title = "新公告", Body = "正文", PublishedAt = new(2026, 11, 10, 12, 0, 0, Offset) },
                new NoticeItem { Id = 1, Title = "旧公告", Body = "正文", PublishedAt = new(2026, 11, 1, 12, 0, 0, Offset) },
            ]),
            Events = new(
            [
                new EventItem
                {
                    Id = 5, Name = "轮播活动", Summary = "简介", Carousel = true,
                    StartsAt = new(2026, 11, 8, 12, 0, 0, Offset), EndsAt = new(2026, 11, 10, 18, 30, 0, Offset),
                },
                new EventItem { Id = 6, Name = "不限时活动", Summary = "", Carousel = false },
            ]),
        };

        var news = await new GatewayContentFeed(gateway).GetNewsAsync(CancellationToken.None);

        Assert.Equal(
        [
            new NewsItem(NewsKind.Notice, "新公告", "正文", new DateOnly(2026, 11, 10)),
            new NewsItem(NewsKind.Notice, "旧公告", "正文", new DateOnly(2026, 11, 1)),
            new NewsItem(NewsKind.Event, "轮播活动", "简介", new DateOnly(2026, 11, 8), Featured: true)
            {
                StartsAt = new DateTime(2026, 11, 8, 12, 0, 0),
                EndsAt = new DateTime(2026, 11, 10, 18, 30, 0),
            },
            new NewsItem(NewsKind.Event, "不限时活动", null, null),
        ], news);
    }

    [Fact]
    public async Task Any_failed_news_request_reports_a_failure()
    {
        var gateway = new FakeGateway { Events = FakeGateway.Unreachable<IReadOnlyList<EventItem>>() };

        Assert.Null(await new GatewayContentFeed(gateway).GetNewsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Changelog_reads_the_first_page_and_keeps_notes_verbatim()
    {
        const string notes = "新增\r\n- 第一行\n\n  缩进行";
        var gateway = new FakeGateway
        {
            Changelog = new(new ChangelogPage
            {
                Items =
                [
                    new ChangelogEntry { Kind = ChangelogKinds.Launcher, Version = "1.4.0", AddedAt = new(2026, 11, 10, 12, 0, 0, Offset), Notes = notes },
                    new ChangelogEntry { Kind = ChangelogKinds.Content, Version = "0.2.13", AddedAt = new(2026, 11, 9, 12, 0, 0, Offset), Notes = "x" },
                ],
                Page = 1,
                PageSize = GatewayContentFeed.ChangelogPageSize,
                Total = 2,
            }),
        };

        var changelog = await new GatewayContentFeed(gateway).GetChangelogAsync(CancellationToken.None);

        Assert.Equal([(1, GatewayContentFeed.ChangelogPageSize)], gateway.ChangelogRequests);
        Assert.Equal(
        [
            new ChangelogItem(ChangelogKind.Launcher, "1.4.0", new DateOnly(2026, 11, 10), notes),
            new ChangelogItem(ChangelogKind.Content, "0.2.13", new DateOnly(2026, 11, 9), "x"),
        ], changelog);

        gateway.Changelog = FakeGateway.Unreachable<ChangelogPage>();
        Assert.Null(await new GatewayContentFeed(gateway).GetChangelogAsync(CancellationToken.None));
    }
}
