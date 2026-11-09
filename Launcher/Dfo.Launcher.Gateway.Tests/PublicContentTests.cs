using System.Net;
using System.Net.Http.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;
using Dfo.Launcher.Gateway.Tests.Infrastructure;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>公告、活动、版本、更新日志的公开端点与服务层约束。</summary>
public sealed class PublicContentTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task NoticesReturnsLatestFiveNewestFirst()
    {
        var notices = this.host.Get<NoticeService>();
        for (var i = 1; i <= 7; i++)
        {
            notices.Add($"公告{i}", $"内容{i}");
            this.host.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var items = await this.GetAsync<List<NoticeItem>>(GatewayRoutes.Notices);

        Assert.Equal(["公告7", "公告6", "公告5", "公告4", "公告3"], items.Select(item => item.Title));
        Assert.Equal(7, notices.List().Count);
    }

    [Fact]
    public async Task DeletedNoticeDisappears()
    {
        var notices = this.host.Get<NoticeService>();
        var first = notices.Add("公告1", "内容1");
        notices.Add("公告2", "内容2");

        Assert.True(notices.Delete(first.Id));
        Assert.False(notices.Delete(first.Id));

        var items = await this.GetAsync<List<NoticeItem>>(GatewayRoutes.Notices);
        Assert.Equal(["公告2"], items.Select(item => item.Title));
        Assert.Equal(
            [AuditActions.NoticeDelete, AuditActions.NoticeAdd, AuditActions.NoticeAdd],
            this.host.Get<AuditService>().List().Items.Select(entry => entry.Action));
    }

    [Fact]
    public void NoticeLengthLimits()
    {
        var notices = this.host.Get<NoticeService>();
        notices.Add(new string('标', 40), new string('文', 200));

        var title = Assert.Throws<GatewayValidationException>(() => notices.Add(new string('标', 41), "内容"));
        Assert.Contains("title", title.FieldErrors!.Keys);
        var body = Assert.Throws<GatewayValidationException>(() => notices.Add("标题", new string('文', 201)));
        Assert.Contains("body", body.FieldErrors!.Keys);
        Assert.Throws<GatewayValidationException>(() => notices.Add(" ", "内容"));
        Assert.Throws<GatewayValidationException>(() => notices.Add("标题", ""));
        Assert.Single(notices.List());
    }

    [Fact]
    public void NoticeTextIsStoredAsIs()
    {
        var body = "第一行\n\n  <b>不是 HTML</b>\n";

        var notice = this.host.Get<NoticeService>().Add("标题", body);

        Assert.Equal(body, this.host.Get<NoticeService>().List().Single(item => item.Id == notice.Id).Body);
    }

    [Fact]
    public async Task EventsReturnsOnlyOngoingWithCarouselFlag()
    {
        var now = this.host.Clock.GetUtcNow();
        var events = this.host.Get<EventService>();
        events.Create(new EventInput("未开始", "", now.AddHours(1), null, false));
        events.Create(new EventInput("已结束", "", now.AddDays(-2), now.AddDays(-1), true));
        events.Create(new EventInput("刚好结束", "", now.AddDays(-1), now, false));
        events.Create(new EventInput("刚好开始", "s", now, now.AddDays(1), true));
        events.Create(new EventInput("不限时", "", null, null, false));
        events.Create(new EventInput("只有结束", "", null, now.AddDays(1), true));
        events.Create(new EventInput("只有开始", "", now.AddDays(-3), null, false));

        var items = await this.GetAsync<List<EventItem>>(GatewayRoutes.Events);

        Assert.Equal(
            ["不限时", "只有结束", "只有开始", "刚好开始"],
            items.Select(item => item.Name));
        Assert.Equal([false, true, false, true], items.Select(item => item.Carousel));
        var started = items.Single(item => item.Name == "刚好开始");
        Assert.Equal(now, started.StartsAt);
        Assert.Equal(now.AddDays(1), started.EndsAt);
        Assert.Equal("s", started.Summary);
    }

    [Fact]
    public async Task EventsFollowTheClock()
    {
        var now = this.host.Clock.GetUtcNow();
        this.host.Get<EventService>().Create(new EventInput("周末", "", now.AddHours(1), now.AddHours(2), false));

        Assert.Empty(await this.GetAsync<List<EventItem>>(GatewayRoutes.Events));
        this.host.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Single(await this.GetAsync<List<EventItem>>(GatewayRoutes.Events));
        this.host.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await this.GetAsync<List<EventItem>>(GatewayRoutes.Events));
    }

    [Fact]
    public void CarouselAllowsAtMostFiveNotEndedEvents()
    {
        var now = this.host.Clock.GetUtcNow();
        var events = this.host.Get<EventService>();
        events.Create(new EventInput("已结束", "", now.AddDays(-2), now.AddDays(-1), true));
        var created = Enumerable.Range(1, 5)
            .Select(i => events.Create(new EventInput($"轮播{i}", "", i % 2 == 0 ? now.AddDays(1) : null, null, true)))
            .ToList();

        var error = Assert.Throws<GatewayValidationException>(
            () => events.Create(new EventInput("第六个", "", null, null, true)));
        Assert.Contains("carousel", error.FieldErrors!.Keys);

        // 已结束的活动不占名额；不轮播的不受限；修改自身不算新增。
        events.Create(new EventInput("已结束2", "", now.AddDays(-2), now.AddDays(-1), true));
        events.Create(new EventInput("不轮播", "", null, null, false));
        Assert.NotNull(events.Update(created[0].Id, new EventInput("轮播1改", "新简介", null, null, true)));
        Assert.Throws<GatewayValidationException>(
            () => events.Update(events.List().Single(item => item.Name == "不轮播").Id, new EventInput("不轮播", "", null, null, true)));

        Assert.True(events.Delete(created[1].Id));
        events.Create(new EventInput("第六个", "", null, null, true));
    }

    [Fact]
    public void EventValidationAndEditing()
    {
        var now = this.host.Clock.GetUtcNow();
        var events = this.host.Get<EventService>();
        Assert.Throws<GatewayValidationException>(() => events.Create(new EventInput("", "", null, null, false)));
        Assert.Throws<GatewayValidationException>(() => events.Create(new EventInput(new string('名', 41), "", null, null, false)));
        Assert.Throws<GatewayValidationException>(() => events.Create(new EventInput("名", new string('简', 81), null, null, false)));
        Assert.Throws<GatewayValidationException>(() => events.Create(new EventInput("名", "", now, now, false)));

        var created = events.Create(new EventInput(new string('名', 40), new string('简', 80), now, now.AddDays(1), false));
        this.host.Clock.Advance(TimeSpan.FromMinutes(1));
        var updated = events.Update(created.Id, new EventInput("新名字", "新简介", null, null, true))!;

        Assert.Equal("新名字", updated.Name);
        Assert.Null(updated.StartsAt);
        Assert.True(updated.Carousel);
        Assert.Equal(created.CreatedAt, updated.CreatedAt);
        Assert.Equal(this.host.Clock.GetUtcNow(), updated.UpdatedAt);
        Assert.Null(events.Update(9999, new EventInput("x", "", null, null, false)));
        Assert.True(events.Delete(created.Id));
        Assert.False(events.Delete(created.Id));
        Assert.Empty(events.List());
        Assert.Equal(
            [AuditActions.EventDelete, AuditActions.EventUpdate, AuditActions.EventCreate],
            this.host.Get<AuditService>().List().Items.Select(entry => entry.Action));
    }

    [Theory]
    [InlineData(GatewayRoutes.Content)]
    [InlineData(GatewayRoutes.Launcher)]
    public async Task NoVersionIs404NoVersion(string route)
    {
        using var response = await this.host.Client.GetAsync(route);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ApiErrorCodes.NoVersion, (await TestData.ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task ContentReturnsEffectiveManifestVerbatim()
    {
        var versions = this.host.Get<ContentVersionService>();
        versions.Add(TestData.ContentManifest("0.2.14", TestData.Pvf), "旧");
        var latest = TestData.ContentManifest("0.2.15", TestData.Pvf);
        versions.Add(latest, "新");

        using var response = await this.host.Client.GetAsync(GatewayRoutes.Content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(latest, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LauncherReturnsEffectiveManifestVerbatim()
    {
        var manifest = TestData.LauncherManifest("1.4.0");
        this.host.Get<LauncherVersionService>().Add(manifest, "启动器更新");

        using var response = await this.host.Client.GetAsync(GatewayRoutes.Launcher);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(manifest, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ContentLauncherAndNoticesAreServedDuringMaintenance()
    {
        var content = TestData.ContentManifest("1.0", TestData.Pvf);
        var launcher = TestData.LauncherManifest("1.0");
        this.host.Get<ContentVersionService>().Add(content, "");
        this.host.Get<LauncherVersionService>().Add(launcher, "");
        this.host.Get<NoticeService>().Add("维护公告", "11/12 例行维护");
        this.host.Get<EventService>().Create(new EventInput("活动", "", null, null, true));
        await this.host.Get<MaintenanceService>().SetAsync(true);

        Assert.Equal(GatewayStates.Maintenance, (await TestData.GetStatusAsync(this.host.Client)).Status);
        Assert.Equal(content, await this.host.Client.GetStringAsync(GatewayRoutes.Content));
        Assert.Equal(launcher, await this.host.Client.GetStringAsync(GatewayRoutes.Launcher));
        Assert.Equal("维护公告", Assert.Single(await this.GetAsync<List<NoticeItem>>(GatewayRoutes.Notices)).Title);
        Assert.Single(await this.GetAsync<List<EventItem>>(GatewayRoutes.Events));
        Assert.Equal(2, (await this.GetAsync<ChangelogPage>(GatewayRoutes.Changelog)).Total);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.0.0")]
    [InlineData("0.9.99")]
    public void ContentVersionMustIncrease(string next)
    {
        var versions = this.host.Get<ContentVersionService>();
        versions.Add(TestData.ContentManifest("1.0", TestData.Pvf), "");

        var error = Assert.Throws<GatewayValidationException>(() => versions.Add(TestData.ContentManifest(next, TestData.Pvf), ""));

        Assert.Contains("version", error.FieldErrors!.Keys);
        Assert.Equal("1.0", versions.GetEffective()!.Version);
    }

    [Theory]
    [InlineData("1.4.0")]
    [InlineData("1.4")]
    [InlineData("1.3.9")]
    public void LauncherVersionMustIncrease(string next)
    {
        var versions = this.host.Get<LauncherVersionService>();
        versions.Add(TestData.LauncherManifest("1.4.0"), "");

        Assert.Throws<GatewayValidationException>(() => versions.Add(TestData.LauncherManifest(next), ""));
        Assert.Equal("1.4.0", versions.GetEffective()!.Version);
    }

    [Fact]
    public void ContentVersionExtractsScriptPvf()
    {
        var versions = this.host.Get<ContentVersionService>();

        var withPvf = versions.Add(TestData.ContentManifest("1.0", TestData.Pvf.ToUpperInvariant()), "a");
        var withoutPvf = versions.Add(TestData.ContentManifest("1.1", null), "b");

        Assert.Equal(TestData.Pvf, withPvf.PvfSha256);
        Assert.Null(withoutPvf.PvfSha256);
        Assert.Equal(withoutPvf, versions.GetEffective());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"version\":\"1.0\"}")]
    [InlineData("{\"schema\":1,\"version\":\"v1\",\"createdAt\":\"2026-11-01T00:00:00Z\",\"objectBase\":\"https://x/\",\"files\":[]}")]
    public void MalformedContentManifestIsRejected(string json)
    {
        Assert.Throws<GatewayValidationException>(() => this.host.Get<ContentVersionService>().Add(json, ""));
        Assert.Null(this.host.Get<ContentVersionService>().GetEffective());
    }

    [Fact]
    public async Task ChangelogMergesKindsNewestFirstAndPages()
    {
        var content = this.host.Get<ContentVersionService>();
        var launcher = this.host.Get<LauncherVersionService>();
        content.Add(TestData.ContentManifest("1.0", TestData.Pvf), "游戏 1.0\n\n第二段");
        this.host.Clock.Advance(TimeSpan.FromMinutes(1));
        launcher.Add(TestData.LauncherManifest("1.0"), "启动器 1.0");
        this.host.Clock.Advance(TimeSpan.FromMinutes(1));
        content.Add(TestData.ContentManifest("1.1", TestData.Pvf), "游戏 1.1");
        this.host.Clock.Advance(TimeSpan.FromMinutes(1));
        launcher.Add(TestData.LauncherManifest("1.1"), "启动器 1.1");
        this.host.Clock.Advance(TimeSpan.FromMinutes(1));
        content.Add(TestData.ContentManifest("1.2", TestData.Pvf), "游戏 1.2");

        var all = await this.GetAsync<ChangelogPage>(GatewayRoutes.Changelog);
        Assert.Equal(1, all.Page);
        Assert.Equal(20, all.PageSize);
        Assert.Equal(5, all.Total);
        Assert.Equal(
            ["content 1.2", "launcher 1.1", "content 1.1", "launcher 1.0", "content 1.0"],
            all.Items.Select(item => $"{item.Kind} {item.Version}"));
        Assert.Equal("游戏 1.0\n\n第二段", all.Items[^1].Notes);
        Assert.True(all.Items.Zip(all.Items.Skip(1)).All(pair => pair.First.AddedAt >= pair.Second.AddedAt));

        var page2 = await this.GetAsync<ChangelogPage>(GatewayRoutes.ChangelogPage(2, 2));
        Assert.Equal(["content 1.1", "launcher 1.0"], page2.Items.Select(item => $"{item.Kind} {item.Version}"));
        Assert.Equal(5, page2.Total);
        var page3 = await this.GetAsync<ChangelogPage>(GatewayRoutes.ChangelogPage(3, 2));
        Assert.Equal(["content 1.0"], page3.Items.Select(item => $"{item.Kind} {item.Version}"));
        Assert.Empty((await this.GetAsync<ChangelogPage>(GatewayRoutes.ChangelogPage(4, 2))).Items);
        Assert.Equal(100, (await this.GetAsync<ChangelogPage>(GatewayRoutes.ChangelogPage(1, 100))).PageSize);
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?page=-1")]
    [InlineData("?page=abc")]
    [InlineData("?page=1.5")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?pageSize=")]
    [InlineData("?page=1&page=2")]
    [InlineData("?page=99999999999")]
    public async Task ChangelogRejectsInvalidPaging(string query)
    {
        using var response = await this.host.Client.GetAsync(GatewayRoutes.Changelog + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await TestData.ReadErrorAsync(response);
        Assert.Equal(ApiErrorCodes.InvalidRequest, error.Code);
        Assert.NotEmpty(error.FieldErrors!);
    }

    [Fact]
    public async Task UnknownRouteIsApiError()
    {
        using var response = await this.host.Client.GetAsync(GatewayRoutes.Prefix + "nope");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(string.IsNullOrEmpty((await TestData.ReadErrorAsync(response)).Code));
    }

    [Fact]
    public void VersionAdditionsAreAudited()
    {
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.Pvf), "");
        this.host.Get<LauncherVersionService>().Add(TestData.LauncherManifest("2.0"), "");

        var entries = this.host.Get<AuditService>().List().Items;

        Assert.Equal(["launcher.add 2.0", "content.add 1.0"], entries.Select(entry => $"{entry.Action} {entry.Target}"));
    }

    private async Task<T> GetAsync<T>(string route)
    {
        using var response = await this.host.Client.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(ContractJson.Options))!;
    }
}
