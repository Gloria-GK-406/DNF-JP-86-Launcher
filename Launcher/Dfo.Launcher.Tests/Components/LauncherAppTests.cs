using Bunit;
using Dfo.Launcher.Components;
using Dfo.Launcher.Content;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Tests.Shell;
using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.SelfUpdate;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Launcher.Tests.Components;

public sealed class LauncherAppTests : IDisposable
{
    private readonly BunitContext context = new();
    private readonly ShellHarness harness = new();
    private readonly FixedContentFeed feed = new();
    private LauncherShell? shell;

    public void Dispose()
    {
        this.context.Dispose();
        this.shell?.Dispose();
    }

    [Fact]
    public void Home_shows_the_login_card_empty_news_and_a_disabled_start_button()
    {
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
        Assert.Equal("账号登录", app.Find(".acct h2").TextContent);
        Assert.Equal("暂无内容", app.Find(".feed .empty").TextContent);
        Assert.Empty(app.FindAll(".carousel"));
        Assert.Empty(app.FindAll(".banner"));
        var primary = app.Find(".primary");
        Assert.Equal("开始游戏", primary.TextContent);
        Assert.True(primary.HasAttribute("disabled"));
        Assert.Equal("请先在右侧登录", app.Find(".hint").TextContent);
        Assert.Equal("游戏已是最新", app.Find(".pl b").TextContent);
    }

    [Fact]
    public void Signing_in_collapses_the_card_and_start_launches_the_game()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));

        Input(app, "#uid", "player");
        Input(app, "#pwd", "secret");
        Submit(app, ".acct form");

        Assert.Equal("player", app.Find(".who b").TextContent);
        Assert.Equal("仅本次登录有效", app.Find(".who small").TextContent);
        Assert.Empty(this.harness.Gateway.Logins);

        Click(app, ".primary");

        app.WaitForAssertion(() => Assert.Single(this.harness.Game.Launched));
        Assert.Equal([("player", "secret")], this.harness.Gateway.Logins);
        Assert.Equal(1, this.harness.Window.Closed);
    }

    [Fact]
    public void Rejected_login_reopens_the_form_with_the_error()
    {
        this.harness.Gateway.Login = new(null, "invalid_credentials", "账号或密码错误。", null, 401);
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
        Input(app, "#uid", "player");
        Input(app, "#pwd", "wrong");
        Submit(app, ".acct form");

        Click(app, ".primary");

        app.WaitForAssertion(() => Assert.Equal("账号或密码错误。", app.Find(".acct .err").TextContent));
        Assert.Equal("player", app.Find("#uid").GetAttribute("value"));
        Assert.Equal(string.Empty, app.Find("#pwd").GetAttribute("value") ?? string.Empty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Account_card_restores_the_id_after_password_removal_without_overwriting_edits(bool editing)
    {
        this.harness.Preferences.Loaded = new LauncherPreferences("remembered", null, true);
        this.shell = this.harness.Create();
        this.context.Services.AddSingleton(this.shell);
        var card = this.context.Render<AccountCard>();
        if (editing)
        {
            await card.InvokeAsync(() => card.Find("#uid").Input("typing"));
        }

        await card.InvokeAsync(() => this.shell.InitializeAsync());

        Assert.Equal(editing ? "typing" : "remembered", card.Find("#uid").GetAttribute("value"));
        Assert.Equal(!editing, card.Find("input[type=checkbox]").HasAttribute("checked"));
        Assert.Empty(card.Find("#pwd").GetAttribute("value") ?? "");
    }

    [Fact]
    public void Password_form_keeps_the_id_but_never_copies_the_login_password()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.False(app.Find(".change-entry").HasAttribute("disabled")));
        Input(app, "#uid", "player");
        Input(app, "#pwd", "private");
        Click(app, ".change-entry");
        Assert.Equal("修改密码", app.Find(".acct h2").TextContent);
        Assert.Equal("player", app.Find("#change-id").GetAttribute("value"));
        Assert.All(app.FindAll(".acct input[type=password]"), input => Assert.Empty(input.GetAttribute("value") ?? ""));

        Input(app, "#change-old", "secret-1");
        Input(app, "#change-new", "secret-2");
        Input(app, "#change-confirm", "secret-3");
        Submit(app, ".acct form");
        Assert.Contains("不一致", app.Find(".acct .err").TextContent);
        Assert.Null(this.harness.Gateway.LastChange);

        Input(app, "#change-old", "secret-1");
        Input(app, "#change-new", "secret-2");
        Input(app, "#change-confirm", "secret-2");
        Submit(app, ".acct form");
        app.WaitForAssertion(() => Assert.Equal("账号登录", app.Find(".acct h2").TextContent));
        Assert.Equal(new PasswordChangeRequest("player", "secret-1", "secret-2"), this.harness.Gateway.LastChange);
        Assert.Equal("player", app.Find("#uid").GetAttribute("value"));
        Assert.Empty(app.Find("#pwd").GetAttribute("value") ?? "");
        Assert.Contains("密码已修改", app.Find(".notice").TextContent);
    }

    [Fact]
    public void Register_form_checks_the_confirmation_and_returns_to_login_on_success()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.False(app.Find(".row .linkbtn").HasAttribute("disabled")));

        Click(app, ".row .linkbtn");
        Assert.Equal("注册账号", app.Find(".acct h2").TextContent);

        Input(app, "#reg-id", "newbie");
        Input(app, "#reg-pwd", "secret-1");
        Input(app, "#reg-pwd2", "secret-2");
        Submit(app, ".acct form");
        Assert.Equal("两次输入的密码不一致。", app.Find(".acct .err").TextContent);

        Input(app, "#reg-pwd", "secret-1");
        Input(app, "#reg-pwd2", "secret-1");
        Submit(app, ".acct form");

        app.WaitForAssertion(() => Assert.Equal("账号登录", app.Find(".acct h2").TextContent));
        Assert.Equal("账号注册成功，请登录。", app.Find(".acct .notice").TextContent);
        Assert.Equal("newbie", app.Find("#uid").GetAttribute("value"));
    }

    [Fact]
    public void Unreachable_gateway_offers_retry_in_the_action_bar()
    {
        this.harness.Gateway.Status = FakeGateway.Unreachable<GatewayStatus>();
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("无法连接服务器", app.Find(".pl b").TextContent));
        Assert.Equal("无法连接", app.Find(".srv span").TextContent);
        Assert.Equal("warn", app.Find(".srv").GetAttribute("data-s"));
        Assert.Equal("无法连接服务器，请检查网络后重试。", app.Find(".sub .bad").TextContent);

        this.harness.Gateway.Status = new(GatewayStatus.Ready(ShellHarness.Server()));
        Click(app, ".sub button");

        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
    }

    [Theory]
    [InlineData("maintenance", "维护中", "服务器维护中", false)]
    [InlineData("server", "服务器不可用", "服务器暂不可用", true)]
    [InlineData("pvf", "服务器不可用", "服务器数据与客户端版本不一致，暂时无法登录", false)]
    public void Server_states_show_their_capsule_and_prompt_once_and_disable_the_start_button(
        string status, string capsule, string prompt, bool retry)
    {
        this.harness.Gateway.Status = status switch
        {
            "maintenance" => new(GatewayStatus.Maintenance()),
            "pvf" => new(GatewayStatus.Unavailable(UnavailableReasons.Pvf)),
            _ => new(GatewayStatus.Unavailable(UnavailableReasons.Server)),
        };
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal(capsule, app.Find(".srv span").TextContent));
        Assert.Equal(prompt, app.Find(".pl b").TextContent);
        Assert.Equal(string.Empty, app.Find(".hint").TextContent);
        Assert.True(app.Find(".primary").HasAttribute("disabled"));
        Assert.Equal(retry, app.FindAll(".sub button").Count == 1);
    }

    [Fact]
    public void News_has_two_tabs_fills_the_carousel_with_featured_events_and_filters_by_tab()
    {
        this.feed.News =
        [
            new(NewsKind.Notice, "维护公告", "正文", new(2026, 11, 10)),
            new(NewsKind.Event, "周末活动", "掉落双倍", new(2026, 11, 8), Featured: true),
            new(NewsKind.Event, "不轮播的活动", null, null),
        ];
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("周末活动", app.Find(".slide.on h3").TextContent));
        Assert.Equal(["公告", "活动"], app.FindAll(".tabs [role=tab]").Select(tab => tab.TextContent));
        Assert.Single(app.FindAll(".slide"));
        Assert.Equal("维护公告", app.Find(".feed li span:nth-child(2)").TextContent);

        ClickAt(app, ".tabs [role=tab]", 1);

        Assert.Equal(["周末活动", "不轮播的活动"], app.FindAll(".feed li span:nth-child(2)").Select(span => span.TextContent));
        Assert.Equal("11/08", app.Find(".feed li time").TextContent);
    }

    [Fact]
    public void News_failure_shows_a_short_prompt_and_retry_reloads()
    {
        this.feed.News = null;
        var app = this.Render();

        app.WaitForAssertion(() => Assert.StartsWith("加载失败", app.Find(".feed .empty").TextContent));

        this.feed.News = [new(NewsKind.Notice, "恢复后的公告", null, new(2026, 11, 10))];
        Click(app, ".feed .empty button");

        app.WaitForAssertion(() => Assert.Equal("恢复后的公告", app.Find(".feed li span:nth-child(2)").TextContent));
        Assert.Equal(2, this.feed.NewsRequests);
    }

    [Fact]
    public void Clicking_a_notice_opens_its_detail_with_the_body_verbatim_and_it_closes_three_ways()
    {
        const string body = "10:00 – 12:00 维护\n\n- <b>不是标签</b>";
        this.feed.News = [new(NewsKind.Notice, "维护公告", body, new(2026, 11, 10))];
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Single(app.FindAll(".feed li button")));
        Assert.Empty(app.FindAll(".tabs .more"));
        Assert.Empty(app.FindAll(".news-detail"));

        Click(app, ".feed li button");

        Assert.Equal("维护公告", app.Find(".news-detail h2").TextContent);
        Assert.Equal("公告", app.Find(".news-detail .nd-meta .k").TextContent);
        Assert.Equal("2026-11-10", app.Find(".news-detail .nd-meta time").TextContent);
        var rendered = app.Find(".news-detail .notes");
        Assert.Equal(body, rendered.TextContent);
        Assert.Empty(rendered.Children);

        Click(app, ".news-detail .prompt-actions button");
        Assert.Empty(app.FindAll(".news-detail"));

        Click(app, ".feed li button");
        KeyDown(app, ".news-detail", "Escape");
        Assert.Empty(app.FindAll(".news-detail"));

        Click(app, ".feed li button");
        Click(app, ".prompt-mask");
        Assert.Empty(app.FindAll(".news-detail"));
    }

    [Fact]
    public void Event_detail_shows_its_period_and_opens_from_the_list_or_the_carousel()
    {
        this.feed.News =
        [
            new(NewsKind.Event, "周末活动", "掉落双倍", new(2026, 11, 15), Featured: true)
            {
                StartsAt = new DateTime(2026, 11, 15, 0, 0, 0),
                EndsAt = new DateTime(2026, 11, 17, 6, 30, 0),
            },
            new(NewsKind.Event, "长期活动", null, null),
        ];
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("周末活动", app.Find(".slide.on h3").TextContent));

        Click(app, ".slide.on");

        Assert.Equal("周末活动", app.Find(".news-detail h2").TextContent);
        Assert.Equal("活动", app.Find(".news-detail .nd-meta .k").TextContent);
        Assert.Equal("11/15 00:00 → 11/17 06:30", app.Find(".news-detail .nd-meta time").TextContent);
        Assert.Equal("掉落双倍", app.Find(".news-detail .notes").TextContent);
        Click(app, ".news-detail .prompt-actions button");

        ClickAt(app, ".tabs [role=tab]", 1);
        ClickAt(app, ".feed li button", 1);

        Assert.Equal("长期活动", app.Find(".news-detail h2").TextContent);
        Assert.Equal("即日起 → 长期", app.Find(".news-detail .nd-meta time").TextContent);
        Assert.Empty(app.FindAll(".news-detail .notes"));
    }

    [Fact]
    public void Changelog_page_shows_an_empty_state_and_a_retryable_failure()
    {
        var empty = this.Render();
        ClickAt(empty, ".nav button", 1);
        empty.WaitForAssertion(() => Assert.Equal("暂无更新日志", empty.Find(".log .empty").TextContent));

        this.feed.Changelog = null;
        ClickAt(empty, ".nav button", 0);
        ClickAt(empty, ".nav button", 1);
        empty.WaitForAssertion(() => Assert.StartsWith("加载失败", empty.Find(".log .empty").TextContent));

        this.feed.Changelog = [new(ChangelogKind.Content, "0.2.13", new(2026, 11, 12), "修复")];
        Click(empty, ".log .empty button");
        empty.WaitForAssertion(() => Assert.Equal("0.2.13", empty.Find(".detail h2").TextContent));
    }

    [Fact]
    public void Changelog_renders_multi_line_notes_verbatim_and_marks_game_and_launcher_entries()
    {
        const string notes = "新增\n- 自动更新\n\n修复\n- <b>不是标签</b>";
        this.feed.Changelog =
        [
            new(ChangelogKind.Launcher, "1.4.0", new(2026, 11, 10), notes),
            new(ChangelogKind.Content, "0.2.12", new(2026, 11, 2), "日常任务整合"),
        ];
        var app = this.Render();
        ClickAt(app, ".nav button", 1);

        app.WaitForAssertion(() => Assert.Equal("1.4.0", app.Find(".detail h2").TextContent));
        var rendered = app.Find(".detail .notes");
        Assert.Equal(notes, rendered.TextContent);
        Assert.Empty(rendered.Children);
        Assert.Equal("启动器", app.Find(".detail .chip").TextContent);
        Assert.Equal(["启动器", "游戏"], app.FindAll(".vers .chip").Select(chip => chip.TextContent));

        ClickAt(app, ".vers button", 1);

        Assert.Equal("0.2.12", app.Find(".detail h2").TextContent);
        Assert.Equal("游戏", app.Find(".detail .chip").TextContent);
    }

    [Fact]
    public void Settings_switch_after_launch_behavior()
    {
        var app = this.Render();
        ClickAt(app, ".nav button", 2);
        ClickAt(app, ".set nav button", 1);

        ClickText(app, ".seg button", "保持打开");

        app.WaitForAssertion(() => Assert.Equal(AfterLaunchBehavior.KeepOpen, this.shell!.AfterLaunch));
        Assert.Equal([new LauncherSettings(AfterLaunchBehavior.KeepOpen)], this.harness.Settings.Saved);
        Assert.Equal("true", app.FindAll(".seg button").Single(button => button.TextContent == "保持打开").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Settings_download_limit_takes_effect_and_repair_starts_a_scan()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("游戏已是最新", app.Find(".pl b").TextContent));
        ClickAt(app, ".nav button", 2);

        ClickText(app, ".seg button", "5 MB/s");

        app.WaitForAssertion(() => Assert.Equal("true", app.FindAll(".seg button").Single(button => button.TextContent == "5 MB/s").GetAttribute("aria-pressed")));
        Assert.Equal(5_242_880, this.harness.Content.RateLimits[^1]);
        Assert.Equal(5_242_880, this.harness.Settings.Saved.Single().DownloadRateLimit);

        this.harness.Content.RepairResult = new(ContentUpdaterState.Scanning, TargetVersion: "0.2.13",
            Scan: new RepairScanProgress(3, 12, 300, 1200, "Script.pvf"));
        Click(app, ".btn2");

        app.WaitForAssertion(() => Assert.Equal("正在检查文件", app.Find(".pl b").TextContent));
        Assert.Equal("3 / 12 个文件", app.Find(".meta span").TextContent);
        Assert.Equal("width:25%", app.Find(".fill").GetAttribute("style"));
        Assert.True(app.Find(".btn2").HasAttribute("disabled"));
    }

    [Fact]
    public void Update_available_shows_the_download_size_and_the_update_button_starts_it()
    {
        this.harness.Content.CheckResult = new(ContentUpdaterState.UpdateAvailable, "0.2.12", "0.2.13", 412_600_000, 37);
        this.harness.Content.UpdateResult = new(ContentUpdaterState.Paused, "0.2.12", "0.2.13", 412_600_000, 37,
            new DownloadProgress(412_600_000, 100_000_000, 0, null, null, 9, 37));
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("发现新版本 0.2.13", app.Find(".pl b").TextContent));
        Assert.Equal("需下载 393.5 MB · 37 个文件", app.Find(".sub span").TextContent);
        Assert.Empty(app.FindAll(".track"));

        Click(app, ".primary");

        app.WaitForAssertion(() => Assert.Equal("继续", app.Find(".primary").TextContent));
        Assert.Equal(["check", "update"], this.harness.Content.Calls);
    }

    [Fact]
    public void Downloading_shows_progress_and_pause_then_paused_shows_continue()
    {
        this.harness.Content.CheckResult = new(ContentUpdaterState.Downloading, "0.2.12", "0.2.13", 400_000_000, 37,
            new DownloadProgress(400_000_000, 100_000_000, 20_000_000, TimeSpan.FromSeconds(15), "Script.pvf", 9, 37));
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("正在下载 0.2.13", app.Find(".pl b").TextContent));
        Assert.Equal("width:25%", app.Find(".fill").GetAttribute("style"));
        Assert.Equal(["95.4 MB / 381.5 MB", "19.1 MB/s", "剩余 15 秒"], app.FindAll(".meta span").Select(span => span.TextContent));
        Assert.Equal("暂停", app.Find(".primary").TextContent);
        Assert.Contains("alt", app.Find(".primary").ClassList);

        Click(app, ".primary");
        Assert.Equal(1, this.harness.Content.Pauses);

        this.harness.Content.Publish(new(ContentUpdaterState.Paused, "0.2.12", "0.2.13", 400_000_000, 37,
            new DownloadProgress(400_000_000, 100_000_000, 0, null, null, 9, 37)));

        app.WaitForAssertion(() => Assert.Equal("继续", app.Find(".primary").TextContent));
        Assert.False(app.Find(".primary").HasAttribute("disabled"));
        Assert.Empty(app.FindAll(".track"));
    }

    [Fact]
    public void Needs_repair_shows_one_line_and_the_repair_button()
    {
        this.harness.Content.CheckResult = new(ContentUpdaterState.NeedsRepair, Message: "没有找到版本信息", RepairReason: RepairReason.MissingInstalled);
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("重建版本信息", app.Find(".primary").TextContent));
        Assert.Equal("没有找到版本信息", app.Find(".pl b").TextContent);
        Assert.Empty(app.FindAll(".sub span"));

        Click(app, ".primary");

        app.WaitForAssertion(() => Assert.Equal(["check", "repair"], this.harness.Content.Calls));
    }

    [Fact]
    public void Missing_version_info_shows_the_rebuild_prompt_and_later_closes_it()
    {
        this.harness.Content.CheckResult = new(ContentUpdaterState.NeedsRepair, TargetVersion: "0.2.13", Message: "没有找到版本信息", RepairReason: RepairReason.MissingInstalled);
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("没有找到版本信息", app.Find(".prompt h2").TextContent));
        Assert.Contains("0.2.13", app.Find(".prompt p").TextContent);

        ClickText(app, ".prompt button", "稍后");

        app.WaitForAssertion(() => Assert.Empty(app.FindAll(".prompt")));
        Assert.Equal(["check"], this.harness.Content.Calls);
    }

    [Fact]
    public void Rebuild_prompt_starts_the_rebuild_and_a_result_over_the_limit_points_to_the_full_client()
    {
        this.harness.Content.CheckResult = new(ContentUpdaterState.NeedsRepair, TargetVersion: "0.2.13", Message: "没有找到版本信息", RepairReason: RepairReason.MissingInstalled);
        this.harness.Content.RepairResult = new(ContentUpdaterState.DownloadTooLarge, null, "0.2.13", 3L << 30, 500,
            Message: ContentUpdater.DownloadTooLargeMessage(ContentUpdater.DefaultDownloadLimitBytes), IsRepair: true);
        var app = this.Render();
        app.WaitForAssertion(() => Assert.NotEmpty(app.FindAll(".prompt")));

        ClickText(app, ".prompt button", "重建版本信息");

        app.WaitForAssertion(() => Assert.Equal("需要下载 3072.0 MB", app.Find(".prompt h2").TextContent));
        Assert.Equal(
            "500 个文件缺失或与最新版本 0.2.13 不一致，超过 500 MB，启动器不提供下载，请从网盘下载完整客户端。",
            app.Find(".prompt p").TextContent);
        Assert.Equal(["知道了"], app.FindAll(".prompt button").Select(button => button.TextContent).ToArray());
        ClickText(app, ".prompt button", "知道了");

        app.WaitForAssertion(() => Assert.Empty(app.FindAll(".prompt")));
        Assert.Equal(["check", "repair"], this.harness.Content.Calls);
    }

    [Fact]
    public void Version_update_over_the_limit_points_to_the_full_client()
    {
        this.harness.Content.CheckResult = new(ContentUpdaterState.DownloadTooLarge, "0.2.12", "0.2.13", 3L << 30, 425,
            Message: ContentUpdater.DownloadTooLargeMessage(ContentUpdater.DefaultDownloadLimitBytes));
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("需要下载 3072.0 MB", app.Find(".prompt h2").TextContent));
        Assert.Equal(
            "更新到 0.2.13 需要下载 425 个文件，超过 500 MB，启动器不提供下载，请从网盘下载完整客户端。",
            app.Find(".prompt p").TextContent);
        Assert.Equal(["知道了"], app.FindAll(".prompt button").Select(button => button.TextContent).ToArray());
        ClickText(app, ".prompt button", "知道了");

        app.WaitForAssertion(() => Assert.Empty(app.FindAll(".prompt")));
        Assert.Equal("请从网盘下载完整客户端", app.Find(".pl b").TextContent);
        Assert.Equal("无法开始游戏", app.Find(".primary").TextContent);
        Assert.Equal(["check"], this.harness.Content.Calls);
    }

    [Fact]
    public void Content_errors_show_the_updater_message_with_retry()
    {
        this.harness.Content.CheckResult = new(ContentUpdaterState.Failed, "0.2.12", "0.2.13",
            ErrorCode: DownloadErrors.DownloadFailed, Message: "下载失败：Script.pvf", CanRetry: true);
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("下载失败：Script.pvf", app.Find(".sub .bad").TextContent));

        Click(app, ".sub button");

        app.WaitForAssertion(() => Assert.Equal(["check", "update"], this.harness.Content.Calls));
    }

    [Fact]
    public void A_failed_launcher_update_check_shows_a_retry_and_keeps_the_start_button_disabled()
    {
        this.harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.GatewayError, Message = "连接服务器超时，请重试。" };
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("无法检查启动器更新", app.Find(".pl b").TextContent));
        Assert.Equal("连接服务器超时，请重试。", app.Find(".sub .bad").TextContent);
        Assert.True(app.Find(".primary").HasAttribute("disabled"));
        Assert.Empty(app.FindAll(".banner"));

        this.harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpToDate };
        Click(app, ".sub button");

        app.WaitForAssertion(() => Assert.Equal("游戏已是最新", app.Find(".pl b").TextContent));
    }

    [Fact]
    public void Gear_menu_repair_and_open_directory()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("游戏已是最新", app.Find(".pl b").TextContent));
        Click(app, ".gear");

        ClickText(app, ".menu button", "检查并修复游戏文件");

        app.WaitForAssertion(() => Assert.Equal(["check", "repair"], this.harness.Content.Calls));
        Assert.Empty(app.FindAll(".menu"));

        Click(app, ".gear");
        ClickText(app, ".menu button", "打开游戏目录");

        Assert.Equal([this.harness.GameDirectory], this.harness.Window.OpenedFolders);
    }

    [Fact]
    public void Launcher_update_banner_shows_progress_then_restart_now_and_cannot_be_dismissed()
    {
        this.harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, TargetVersion = "1.4.0" };
        this.harness.SelfUpdates.PrepareGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this.harness.SelfUpdates.PrepareResult = new() { State = LauncherSelfUpdateState.ReadyToRestart, TargetVersion = "1.4.0" };
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("正在下载启动器 1.4.0", app.Find(".banner span").TextContent));
        Assert.Empty(app.FindAll(".banner button"));
        Assert.True(app.Find(".acct button.login").HasAttribute("disabled"));

        this.harness.SelfUpdates.PrepareGate.SetResult();

        app.WaitForAssertion(() => Assert.Equal("启动器 1.4.0 已就绪", app.Find(".banner span").TextContent));
        Assert.Equal(["立即重启"], app.FindAll(".banner button").Select(button => button.TextContent));

        Click(app, ".banner button");

        Assert.Contains("restart", this.harness.SelfUpdates.Calls);
        Assert.Equal(1, this.harness.Window.Closed);
    }

    // 更新子系统的事件经线程池投递，界面随时可能重新渲染：查找元素与触发事件放在同一次 InvokeAsync 里，中间不会插入渲染。
    private static void Click(IRenderedComponent<LauncherApp> app, string selector) =>
        app.InvokeAsync(() => app.Find(selector).Click()).GetAwaiter().GetResult();

    private static void ClickAt(IRenderedComponent<LauncherApp> app, string selector, int index) =>
        app.InvokeAsync(() => app.FindAll(selector)[index].Click()).GetAwaiter().GetResult();

    private static void ClickText(IRenderedComponent<LauncherApp> app, string selector, string text) =>
        app.InvokeAsync(() => app.FindAll(selector).Single(element => element.TextContent == text).Click()).GetAwaiter().GetResult();

    private static void KeyDown(IRenderedComponent<LauncherApp> app, string selector, string key) =>
        app.InvokeAsync(() => app.Find(selector).KeyDown(key: key)).GetAwaiter().GetResult();

    private static void Input(IRenderedComponent<LauncherApp> app, string selector, string value) =>
        app.InvokeAsync(() => app.Find(selector).Input(value)).GetAwaiter().GetResult();

    private static void Submit(IRenderedComponent<LauncherApp> app, string selector) =>
        app.InvokeAsync(() => app.Find(selector).Submit()).GetAwaiter().GetResult();

    private IRenderedComponent<LauncherApp> Render()
    {
        this.shell = this.harness.Create();
        this.context.Services.AddSingleton(this.shell);
        this.context.Services.AddSingleton<ILauncherContentFeed>(this.feed);
        return this.context.Render<LauncherApp>();
    }
}
