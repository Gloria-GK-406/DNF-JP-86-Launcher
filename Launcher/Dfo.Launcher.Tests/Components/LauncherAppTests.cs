using Bunit;
using Dfo.Launcher.Api;
using Dfo.Launcher.Components;
using Dfo.Launcher.Content;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Tests.Shell;
using Dfo.Launcher.Updates;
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
        var primary = app.Find(".primary");
        Assert.Equal("开始游戏", primary.TextContent);
        Assert.True(primary.HasAttribute("disabled"));
        Assert.Equal("请先在右侧登录", app.Find(".hint").TextContent);
        Assert.Equal("自动更新尚未启用", app.Find(".pl b").TextContent);
    }

    [Fact]
    public void Signing_in_collapses_the_card_and_start_launches_the_game()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));

        app.Find("#uid").Input("player");
        app.Find("#pwd").Input("secret");
        app.Find(".acct form").Submit();

        Assert.Equal("player", app.Find(".who b").TextContent);
        Assert.Equal("仅本次登录有效", app.Find(".who small").TextContent);
        Assert.Empty(this.harness.Api.Logins);

        app.Find(".primary").Click();

        app.WaitForAssertion(() => Assert.Single(this.harness.Game.Launched));
        Assert.Equal([("player", "secret")], this.harness.Api.Logins);
        Assert.Equal(1, this.harness.Window.Closed);
    }

    [Fact]
    public void Rejected_login_reopens_the_form_with_the_error()
    {
        this.harness.Api.Login = new(null, "invalid_credentials", "账号或密码错误。");
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
        app.Find("#uid").Input("player");
        app.Find("#pwd").Input("wrong");
        app.Find(".acct form").Submit();

        app.Find(".primary").Click();

        app.WaitForAssertion(() => Assert.Equal("账号或密码错误。", app.Find(".acct .err").TextContent));
        Assert.Equal("player", app.Find("#uid").GetAttribute("value"));
        Assert.Equal(string.Empty, app.Find("#pwd").GetAttribute("value") ?? string.Empty);
    }

    [Fact]
    public void Register_form_checks_the_confirmation_and_returns_to_login_on_success()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.False(app.Find(".row .linkbtn").HasAttribute("disabled")));

        app.Find(".row .linkbtn").Click();
        Assert.Equal("注册账号", app.Find(".acct h2").TextContent);

        app.Find("#reg-id").Input("newbie");
        app.Find("#reg-pwd").Input("secret-1");
        app.Find("#reg-pwd2").Input("secret-2");
        app.Find(".acct form").Submit();
        Assert.Equal("两次输入的密码不一致。", app.Find(".acct .err").TextContent);

        app.Find("#reg-pwd").Input("secret-1");
        app.Find("#reg-pwd2").Input("secret-1");
        app.Find(".acct form").Submit();

        app.WaitForAssertion(() => Assert.Equal("账号登录", app.Find(".acct h2").TextContent));
        Assert.Equal("账号注册成功，请登录。", app.Find(".acct .notice").TextContent);
        Assert.Equal("newbie", app.Find("#uid").GetAttribute("value"));
    }

    [Fact]
    public void Unavailable_server_offers_retry_in_the_action_bar()
    {
        this.harness.Api.Bootstrap = new(null, "network_error", "无法连接服务器，请检查网络后重试。");
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("无法连接服务器", app.Find(".pl b").TextContent));
        Assert.Equal("warn", app.Find(".srv").GetAttribute("data-s"));
        Assert.Equal("无法连接服务器，请检查网络后重试。", app.Find(".sub .bad").TextContent);

        this.harness.Api.Bootstrap = new(new LauncherBootstrap("1", "ready", true));
        app.Find(".sub button").Click();

        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
    }

    [Fact]
    public void News_feed_fills_the_carousel_and_filters_by_tab()
    {
        this.feed.News =
        [
            new(NewsKind.Notice, "维护公告", null, new(2026, 11, 10), Featured: true),
            new(NewsKind.Event, "周末活动", "掉落双倍", new(2026, 11, 8)),
        ];
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("维护公告", app.Find(".slide.on h3").TextContent));
        Assert.Equal("维护公告", app.Find(".feed li span:nth-child(2)").TextContent);

        app.FindAll(".tabs [role=tab]")[1].Click();

        Assert.Equal("周末活动", app.Find(".feed li span:nth-child(2)").TextContent);
        Assert.Equal("11/08", app.Find(".feed li time").TextContent);
    }

    [Fact]
    public void Changelog_page_shows_an_empty_state_and_entries()
    {
        var empty = this.Render();
        empty.FindAll(".nav button")[1].Click();
        empty.WaitForAssertion(() => Assert.StartsWith("暂无更新日志", empty.Find(".log .empty").TextContent));
    }

    [Fact]
    public void Changelog_entries_render_sections_and_switch_versions()
    {
        this.feed.Changelog =
        [
            new("0.2.12", new(2026, 11, 2), ChangelogKind.Server, "日常任务整合", [new("修复", ["遗忘之地退出"])]),
            new("1.4.0", new(2026, 11, 10), ChangelogKind.Launcher, "启动器更新", [new("新增", ["自动更新", "文件修复"])]),
        ];
        var app = this.Render();
        app.FindAll(".nav button")[1].Click();

        app.WaitForAssertion(() => Assert.Equal("启动器更新", app.Find(".detail h2").TextContent));
        Assert.Equal(2, app.FindAll(".detail li").Count);
        Assert.Equal("启动器", app.Find(".detail .chip").TextContent);

        app.FindAll(".vers button")[1].Click();

        Assert.Equal("日常任务整合", app.Find(".detail h2").TextContent);
    }

    [Fact]
    public void Settings_switch_after_launch_behavior()
    {
        var app = this.Render();
        app.FindAll(".nav button")[2].Click();
        app.FindAll(".set nav button")[1].Click();

        var keepOpen = app.FindAll(".seg button").Single(button => button.TextContent == "保持打开");
        keepOpen.Click();

        app.WaitForAssertion(() => Assert.Equal(AfterLaunchBehavior.KeepOpen, this.shell!.AfterLaunch));
        Assert.Equal([new LauncherSettings(AfterLaunchBehavior.KeepOpen)], this.harness.Settings.Saved);
        Assert.Equal("true", app.FindAll(".seg button").Single(button => button.TextContent == "保持打开").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Downloading_update_shows_progress_and_a_pause_button()
    {
        this.harness.Updates.Snapshot = new(new ContentUpdateStatus(
            ContentUpdateKind.Downloading, "0.2.12", "0.2.13", 400_000_000, 100_000_000, 37, 9, 20_000_000, "Script.pvf"));
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("正在下载 0.2.13", app.Find(".pl b").TextContent));
        Assert.Equal("width:25%", app.Find(".fill").GetAttribute("style"));
        Assert.Equal(["100.0 MB / 400.0 MB", "20.0 MB/s", "剩余 15 秒"], app.FindAll(".meta span").Select(span => span.TextContent));
        Assert.Equal("暂停", app.Find(".primary").TextContent);
        Assert.Contains("alt", app.Find(".primary").ClassList);
    }

    [Fact]
    public void Ready_launcher_update_shows_a_dismissable_banner()
    {
        this.harness.Updates.Snapshot = new(ContentUpdateStatus.NotConfigured, "1.4.0");
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("1.4.0", app.Find(".banner .ver").TextContent));
        app.Find(".banner .later").Click();

        Assert.Empty(app.FindAll(".banner"));
    }

    [Fact]
    public void Gear_menu_opens_the_game_directory()
    {
        var app = this.Render();
        app.Find(".gear").Click();

        app.FindAll(".menu button").Single(button => button.TextContent == "打开游戏目录").Click();

        Assert.Equal([@"C:\Games\DNF"], this.harness.Window.OpenedFolders);
        Assert.Empty(app.FindAll(".menu"));
    }

    private IRenderedComponent<LauncherApp> Render()
    {
        this.shell = this.harness.Create();
        this.context.Services.AddSingleton(this.shell);
        this.context.Services.AddSingleton<ILauncherContentFeed>(this.feed);
        return this.context.Render<LauncherApp>();
    }
}
