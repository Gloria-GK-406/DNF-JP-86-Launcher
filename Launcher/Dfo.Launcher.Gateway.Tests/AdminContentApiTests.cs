using System.Net;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Tests.Infrastructure;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>AC-015：公告、活动、维护与操作记录的管理 API；概览。</summary>
public sealed class AdminContentApiTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    private HttpClient Client => this.host.Client;

    public async Task InitializeAsync()
    {
        this.host = await GatewayTestHost.StartAsync();
        await this.host.LoginAsync();
    }

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Fact]
    public async Task NoticesCanBeAddedListedAndDeleted()
    {
        using var created = await this.Client.PostAsync("/admin/api/notices", TestData.JsonContent(new { title = "维护通知", body = "第一行\n\n第三行" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var notice = await TestData.ReadJsonAsync(created);
        var id = (long)notice["id"]!;
        Assert.Equal("第一行\n\n第三行", (string)notice["body"]!);

        var list = (await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/notices"))).AsArray();
        Assert.Equal(id, (long)Assert.Single(list)!["id"]!);

        using var deleted = await this.Client.DeleteAsync($"/admin/api/notices/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var again = await this.Client.DeleteAsync($"/admin/api/notices/{id}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(AdminErrorCodes.NotFound, (await TestData.ReadErrorAsync(again)).Code);

        Assert.Equal([AuditActions.NoticeDelete, AuditActions.NoticeAdd], this.AuditActionsNewestFirst());
    }

    [Theory]
    [InlineData(41, 10, "title")]
    [InlineData(10, 201, "body")]
    [InlineData(0, 10, "title")]
    [InlineData(10, 0, "body")]
    public async Task NoticeLengthLimitsAreFieldErrors(int titleLength, int bodyLength, string field)
    {
        using var response = await this.Client.PostAsync(
            "/admin/api/notices",
            TestData.JsonContent(new { title = new string('字', titleLength), body = new string('文', bodyLength) }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await TestData.ReadErrorAsync(response);
        Assert.Equal("invalid_request", error.Code);
        Assert.True(error.FieldErrors!.ContainsKey(field));
        Assert.Empty(this.host.Get<NoticeService>().List());
        Assert.Empty(this.AuditActionsNewestFirst());
    }

    [Fact]
    public async Task NoticeAtLimitsIsAccepted()
    {
        using var response = await this.Client.PostAsync(
            "/admin/api/notices",
            TestData.JsonContent(new { title = new string('字', 40), body = new string('文', 200) }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task NoticesCannotBeEdited()
    {
        using var response = await AdminAuthTests.Send(this.Client, "PUT", "notices/1", """{"title":"t","body":"b"}""");

        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, response.StatusCode.ToString());
    }

    [Fact]
    public async Task EventsCanBeCreatedUpdatedAndDeleted()
    {
        using var created = await this.Client.PostAsync(
            "/admin/api/events",
            TestData.JsonContent(new { name = "周末双倍", summary = "掉率 ×2", startsAt = (DateTimeOffset?)null, endsAt = (DateTimeOffset?)null, carousel = true }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = await TestData.ReadJsonAsync(created);
        var id = (long)item["id"]!;
        Assert.Null(item["startsAt"]);
        Assert.True((bool)item["carousel"]!);

        var starts = this.host.Clock.GetUtcNow().AddDays(1);
        using var updated = await this.Client.PutAsync(
            $"/admin/api/events/{id}",
            TestData.JsonContent(new { name = "周末三倍", summary = "", startsAt = starts, endsAt = starts.AddDays(2), carousel = false }));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var changed = await TestData.ReadJsonAsync(updated);
        Assert.Equal("周末三倍", (string)changed["name"]!);
        Assert.Equal(starts, DateTimeOffset.Parse((string)changed["startsAt"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.False((bool)changed["carousel"]!);

        var list = (await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/events"))).AsArray();
        Assert.Equal("周末三倍", (string)Assert.Single(list)!["name"]!);

        using var missing = await this.Client.PutAsync("/admin/api/events/999", TestData.JsonContent(new { name = "x", summary = "" }));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var deleted = await this.Client.DeleteAsync($"/admin/api/events/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var deletedAgain = await this.Client.DeleteAsync($"/admin/api/events/{id}");
        Assert.Equal(HttpStatusCode.NotFound, deletedAgain.StatusCode);

        Assert.Equal([AuditActions.EventDelete, AuditActions.EventUpdate, AuditActions.EventCreate], this.AuditActionsNewestFirst());
    }

    [Fact]
    public async Task EventStartMustBeBeforeEnd()
    {
        var at = this.host.Clock.GetUtcNow();

        using var equal = await this.Client.PostAsync("/admin/api/events", TestData.JsonContent(new { name = "活动", summary = "", startsAt = at, endsAt = at }));
        using var reversed = await this.Client.PostAsync("/admin/api/events", TestData.JsonContent(new { name = "活动", summary = "", startsAt = at, endsAt = at.AddHours(-1) }));
        using var missingName = await this.Client.PostAsync("/admin/api/events", TestData.JsonContent(new { summary = "" }));

        Assert.True((await TestData.ReadErrorAsync(equal)).FieldErrors!.ContainsKey("endsAt"));
        Assert.True((await TestData.ReadErrorAsync(reversed)).FieldErrors!.ContainsKey("endsAt"));
        Assert.True((await TestData.ReadErrorAsync(missingName)).FieldErrors!.ContainsKey("name"));
        Assert.All(new[] { equal, reversed, missingName }, response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        Assert.Empty(this.host.Get<EventService>().List());
    }

    [Fact]
    public async Task InvalidDateIs400()
    {
        using var response = await this.Client.PostAsync(
            "/admin/api/events",
            new StringContent("""{"name":"活动","summary":"","startsAt":"明天"}""", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CarouselIsLimitedToFive()
    {
        for (var i = 0; i < 5; i++)
        {
            using var ok = await this.Client.PostAsync("/admin/api/events", TestData.JsonContent(new { name = $"活动{i}", summary = "", carousel = true }));
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        }

        using var sixth = await this.Client.PostAsync("/admin/api/events", TestData.JsonContent(new { name = "第六个", summary = "", carousel = true }));
        Assert.Equal(HttpStatusCode.BadRequest, sixth.StatusCode);
        Assert.True((await TestData.ReadErrorAsync(sixth)).FieldErrors!.ContainsKey("carousel"));

        using var notCarousel = await this.Client.PostAsync("/admin/api/events", TestData.JsonContent(new { name = "第六个", summary = "", carousel = false }));
        Assert.Equal(HttpStatusCode.Created, notCarousel.StatusCode);
        var id = (long)(await TestData.ReadJsonAsync(notCarousel))["id"]!;

        using var promote = await this.Client.PutAsync($"/admin/api/events/{id}", TestData.JsonContent(new { name = "第六个", summary = "", carousel = true }));
        Assert.Equal(HttpStatusCode.BadRequest, promote.StatusCode);
        Assert.Equal(6, this.host.Get<EventService>().List().Count);
    }

    [Fact]
    public async Task MaintenanceToggleIsAuditedAndValidated()
    {
        using var on = await this.Client.PutAsync("/admin/api/maintenance", TestData.JsonContent(new { maintenance = true }));
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True((bool)(await TestData.ReadJsonAsync(on))["maintenance"]!);
        using var off = await this.Client.PutAsync("/admin/api/maintenance", TestData.JsonContent(new { maintenance = false }));
        Assert.False((bool)(await TestData.ReadJsonAsync(off))["maintenance"]!);

        using var missing = await this.Client.PutAsync("/admin/api/maintenance", TestData.JsonContent(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.True((await TestData.ReadErrorAsync(missing)).FieldErrors!.ContainsKey("maintenance"));
        using var wrongType = await this.Client.PutAsync(
            "/admin/api/maintenance",
            new StringContent("""{"maintenance":"yes"}""", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);

        Assert.Equal([AuditActions.MaintenanceOff, AuditActions.MaintenanceOn], this.AuditActionsNewestFirst());
    }

    [Fact]
    public async Task AuditIsPagedNewestFirstAndCannotBeDeleted()
    {
        for (var i = 0; i < 5; i++)
        {
            this.host.Clock.Advance(TimeSpan.FromMinutes(1));
            using var _ = await this.Client.PostAsync("/admin/api/notices", TestData.JsonContent(new { title = $"公告{i}", body = "内容" }));
        }

        var page = await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/audit?page=2&pageSize=2"));
        Assert.Equal(5, (int)page["total"]!);
        Assert.Equal(2, (int)page["page"]!);
        var items = page["items"]!.AsArray();
        Assert.Equal(["#3 公告2", "#2 公告1"], items.Select(item => (string)item!["target"]!));
        Assert.All(items, item => Assert.Equal(AuditActions.NoticeAdd, (string)item!["action"]!));
        Assert.NotNull(items[0]!["at"]);

        using var invalid = await this.Client.GetAsync("/admin/api/audit?page=0");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var tooLarge = await this.Client.GetAsync("/admin/api/audit?pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, tooLarge.StatusCode);

        foreach (var (method, path) in new[] { ("DELETE", "audit"), ("DELETE", "audit/1"), ("PUT", "audit/1") })
        {
            using var response = await AdminAuthTests.Send(this.Client, method, path);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{method} {path}: {response.StatusCode}");
        }

        Assert.Equal(5, this.host.Get<AuditService>().List().Total);
    }

    [Fact]
    public async Task OverviewSummarizesState()
    {
        for (var i = 0; i < 8; i++)
        {
            this.host.Clock.Advance(TimeSpan.FromSeconds(1));
            this.host.Get<NoticeService>().Add($"公告{i}", "内容");
        }

        var now = this.host.Clock.GetUtcNow();
        this.host.Get<EventService>().Create(new Storage.EventInput("进行中", "", now.AddHours(-1), now.AddHours(1), false));
        this.host.Get<EventService>().Create(new Storage.EventInput("即将开始", "", now.AddHours(1), null, false));
        this.host.Get<EventService>().Create(new Storage.EventInput("已结束", "", now.AddHours(-3), now.AddHours(-2), false));
        this.host.Get<ContentVersionService>().Add(TestData.ContentManifest("1.0", TestData.Pvf), "更新");
        await this.host.Get<MaintenanceService>().SetAsync(true);

        var overview = (await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/overview"))).AsObject();

        Assert.True((bool)overview["maintenance"]!);
        Assert.False((bool)overview["server"]!["bound"]!);
        Assert.Equal("1.0", (string)overview["content"]!["version"]!);
        Assert.Null(overview["launcher"]);
        Assert.Equal(8, (int)overview["noticeCount"]!);
        Assert.Equal(1, (int)overview["activeEventCount"]!);
        var recent = overview["recentAudit"]!.AsArray();
        Assert.Equal(7, recent.Count);
        Assert.Equal(AuditActions.MaintenanceOn, (string)recent[0]!["action"]!);
        Assert.Equal(AuditActions.ContentAdd, (string)recent[1]!["action"]!);
    }

    [Fact]
    public async Task OverviewShowsBoundServerHealth()
    {
        await this.host.BindAsync();

        var server = (await TestData.ReadJsonAsync(await this.Client.GetAsync("/admin/api/overview")))["server"]!.AsObject();

        Assert.True((bool)server["bound"]!);
        Assert.Equal(GatewayTestHost.ServerName, (string)server["name"]!);
        Assert.Equal("healthy", (string)server["health"]!);
    }

    private List<string> AuditActionsNewestFirst() =>
        [.. this.host.Get<AuditService>().List(1, AuditService.MaxPageSize).Items.Select(entry => entry.Action)];
}
