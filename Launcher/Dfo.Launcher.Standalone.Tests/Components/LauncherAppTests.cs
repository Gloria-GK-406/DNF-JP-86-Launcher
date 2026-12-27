using Bunit;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Standalone.Components;
using Dfo.Launcher.Standalone.Gate;
using Dfo.Launcher.Standalone.Preferences;
using Dfo.Launcher.Standalone.Shell;
using Dfo.Launcher.Standalone.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Launcher.Standalone.Tests.Components;

public sealed class LauncherAppTests : IDisposable
{
    private readonly BunitContext context = new();
    private readonly ShellHarness harness = new();
    private StandaloneShell? shell;

    public void Dispose()
    {
        this.context.Dispose();
        this.shell?.Dispose();
    }

    [Fact]
    public void Home_shows_the_login_card_and_a_disabled_start_button_and_nothing_excluded()
    {
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
        Assert.Equal("ok", app.Find(".srv").GetAttribute("data-s"));
        Assert.Equal("账号登录", app.Find(".acct h2").TextContent);
        Assert.Equal("服务器正常", app.Find(".pl b").TextContent);
        Assert.Empty(app.FindAll(".sub span"));
        Assert.Empty(app.FindAll(".sub button"));
        var primary = Assert.Single(app.FindAll("button.primary"));
        Assert.Equal("开始游戏", primary.TextContent);
        Assert.True(primary.HasAttribute("disabled"));
        Assert.Equal("请先在右侧登录", app.Find(".hint").TextContent);
        Assert.Equal(["最小化", "关闭"], app.FindAll(".top button").Select(button => button.GetAttribute("aria-label")));
        Excluded.AssertNone(app);
    }

    [Fact]
    public void Signing_in_collapses_the_card_and_start_launches_the_game_then_closes_the_window()
    {
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));

        Input(app, "#uid", "player");
        Input(app, "#pwd", "secret");
        Submit(app, ".acct form");

        Assert.Equal("player", app.Find(".who b").TextContent);
        Assert.Equal("仅本次登录有效", app.Find(".who small").TextContent);
        Assert.Equal(string.Empty, app.Find(".hint").TextContent);
        Assert.False(app.Find(".primary").HasAttribute("disabled"));
        Assert.Empty(this.harness.Gate.Logins);
        Excluded.AssertNone(app);

        Click(app, ".primary");

        app.WaitForAssertion(() => Assert.Single(this.harness.Game.Launched));
        Assert.Equal([("player", "secret")], this.harness.Gate.Logins.Select(login => (login.Request.LoginId, login.Request.Password)));
        Assert.Equal(1, this.harness.Window.Closed);
    }

    [Fact]
    public void Top_bar_buttons_minimize_and_close_the_window()
    {
        var app = this.Render();

        ClickAt(app, ".caps button", 0);
        ClickAt(app, ".caps button", 1);

        Assert.Equal(1, this.harness.Window.Minimized);
        Assert.Equal(1, this.harness.Window.Closed);
    }

    /// <summary>Spec RQ-006：胶囊文字、提示与进度区；非就绪时有"重试"，"开始游戏"不可用（即使已登录）。</summary>
    [Theory]
    [InlineData("token401", "token 错误", "bad", "Launcher.ini 中的 Token 与服务端不一致")]
    [InlineData("token429", "token 错误", "bad", "Launcher.ini 中的 Token 与服务端不一致")]
    [InlineData("disabled", "服务器不可用", "warn", "服务端未启用 gate 接口或地址不对")]
    [InlineData("notready", "服务器不可用", "warn", "服务器暂不可用")]
    [InlineData("unreachable", "无法连接", "warn", "无法连接服务器，请检查网络后重试。")]
    [InlineData("timeout", "无法连接", "warn", "连接服务器超时，请重试。")]
    [InlineData("invalid", "服务器异常", "bad", "服务器响应无法识别")]
    [InlineData("config", "配置错误", "bad", "Launcher.ini 缺少 Token。")]
    public void Server_states_show_capsule_prompt_and_retry_and_keep_start_disabled(string state, string capsule, string css, string prompt)
    {
        this.harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        switch (state)
        {
            case "token401":
                this.harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.TokenRejected, 401);
                break;
            case "token429":
                this.harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.TokenRejected, 429);
                break;
            case "disabled":
                this.harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.GateDisabled, 404);
                break;
            case "notready":
                this.harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.NotReady, 503);
                break;
            case "unreachable":
                this.harness.Gate.Status = FakeGate.Unreachable<GameServerStatus>();
                break;
            case "timeout":
                this.harness.Gate.Status = FakeGate.Unreachable<GameServerStatus>(GateClientMessages.Timeout);
                break;
            case "invalid":
                this.harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.InvalidResponse, 200);
                break;
            default:
                this.harness.Configuration.Text = $"[Launcher]\nBaseUrl={ShellHarness.BaseUrl}\n";
                break;
        }

        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal(capsule, app.Find(".srv span").TextContent));
        Assert.Equal(css, app.Find(".srv").GetAttribute("data-s"));
        Assert.Equal(prompt, app.Find(".srv").GetAttribute("title"));
        Assert.Equal(capsule, app.Find(".pl b").TextContent);
        Assert.Equal(prompt, app.Find(".sub span").TextContent);
        Assert.Equal(["重试"], app.FindAll(".sub button").Select(button => button.TextContent));
        Assert.Equal("player", app.Find(".who b").TextContent);
        Assert.True(app.Find(".primary").HasAttribute("disabled"));
        Assert.Equal(string.Empty, app.Find(".hint").TextContent);
        Assert.DoesNotContain(this.harness.Token, app.Markup, StringComparison.Ordinal);
        Excluded.AssertNone(app);
    }

    [Fact]
    public void Retry_checks_the_server_again()
    {
        this.harness.Gate.Status = FakeGate.Unreachable<GameServerStatus>();
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("无法连接", app.Find(".srv span").TextContent));

        this.harness.Gate.Status = FakeGate.Ok(ShellHarness.Status());
        Click(app, ".sub button");

        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
        Assert.Empty(app.FindAll(".sub button"));
        Assert.Equal(2, this.harness.Gate.StatusCalls);
    }

    [Fact]
    public void A_launch_error_takes_the_progress_area_ahead_of_the_server_state()
    {
        this.harness.Gate.Status = FakeGate.Ok(ShellHarness.Status(launch: "unknown"));
        this.harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        var app = this.Render();
        app.WaitForAssertion(() => Assert.False(app.Find(".primary").HasAttribute("disabled")));

        Click(app, ".primary");

        app.WaitForAssertion(() => Assert.Equal("启动失败", app.Find(".pl b").TextContent));
        Assert.Equal("不支持的启动方式", app.Find(".sub .bad").TextContent);
        Assert.Empty(app.FindAll(".sub button"));
        Assert.Equal("服务器正常", app.Find(".srv span").TextContent);
        Assert.False(app.Find(".primary").HasAttribute("disabled"));
    }

    /// <summary>变更挑战 CH-2(a)：启动失败之后服务器不再就绪，进度区改为服务器状态与"重试"；恢复就绪后不再出现"启动失败"。</summary>
    [Fact]
    public void A_server_problem_after_a_launch_error_takes_the_progress_area_with_retry()
    {
        this.harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        this.harness.Gate.Login = FakeGate.Outcome<LoginResponse>(GateOutcome.InvalidResponse, 500, "internal_error", "内部错误。");
        var app = this.Render();
        app.WaitForAssertion(() => Assert.False(app.Find(".primary").HasAttribute("disabled")));
        Click(app, ".primary");
        app.WaitForAssertion(() => Assert.Equal("启动失败", app.Find(".pl b").TextContent));

        this.harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.TokenRejected, 401);
        this.harness.Clock.FireAll();

        app.WaitForAssertion(() => Assert.Equal("token 错误", app.Find(".pl b").TextContent));
        Assert.Equal("Launcher.ini 中的 Token 与服务端不一致", app.Find(".sub span").TextContent);
        Assert.Equal(["重试"], app.FindAll(".sub button").Select(button => button.TextContent));

        this.harness.Gate.Status = FakeGate.Ok(ShellHarness.Status());
        this.harness.Clock.FireAll();

        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".pl b").TextContent));
        Assert.Empty(app.FindAll(".sub span"));
        Assert.Empty(app.FindAll(".sub button"));
        Assert.False(app.Find(".primary").HasAttribute("disabled"));
    }

    /// <summary>变更挑战 CH-2(b)：自动刷新在途时点进度区的"重试"，在途检查结束后按改好的配置再查一次。</summary>
    [Fact]
    public void Retry_clicked_during_an_automatic_refresh_checks_again_with_the_new_configuration()
    {
        var fixedToken = TestTokens.Create();
        this.harness.Gate.StatusFor = configuration => configuration.Token == fixedToken
            ? FakeGate.Ok(ShellHarness.Status())
            : FakeGate.Unreachable<GameServerStatus>();
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal(["重试"], app.FindAll(".sub button").Select(button => button.TextContent)));

        this.harness.Gate.StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this.harness.Clock.FireAll();
        app.WaitForAssertion(() => Assert.Equal(2, this.harness.Gate.StatusCalls));
        this.harness.Configuration.Text = ShellHarness.Ini(ShellHarness.BaseUrl, fixedToken);
        Click(app, ".sub button");
        var pending = this.harness.Gate.StatusGate;
        this.harness.Gate.StatusGate = null;
        pending.SetResult();

        // 顶栏与进度区各自排队重绘，两处断言放在同一次等待里。
        app.WaitForAssertion(() =>
        {
            Assert.Equal("服务器正常", app.Find(".pl b").TextContent);
            Assert.Empty(app.FindAll(".sub button"));
            Assert.Equal("服务器正常", app.Find(".srv span").TextContent);
        });
        Assert.Equal(3, this.harness.Gate.StatusCalls);
    }

    [Fact]
    public void A_server_rejection_while_starting_shows_on_the_signed_in_card_and_in_the_progress_area()
    {
        this.harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        this.harness.Gate.Login = FakeGate.Outcome<LoginResponse>(GateOutcome.TokenRejected, 401, "unauthorized", "unauthorized");
        var app = this.Render();
        app.WaitForAssertion(() => Assert.False(app.Find(".primary").HasAttribute("disabled")));

        Click(app, ".primary");

        app.WaitForAssertion(() =>
        {
            Assert.Equal("token 错误", app.Find(".srv span").TextContent);
            Assert.Equal("player", app.Find(".who b").TextContent);
            Assert.Equal("Launcher.ini 中的 Token 与服务端不一致", app.Find(".acct .err").TextContent);
            Assert.Equal("token 错误", app.Find(".pl b").TextContent);
        });
        Assert.Equal(["重试"], app.FindAll(".sub button").Select(button => button.TextContent));
        Assert.Empty(this.harness.Game.Launched);
    }

    [Fact]
    public void Rejected_login_reopens_the_form_with_the_error()
    {
        this.harness.Gate.Login = FakeGate.Failed<LoginResponse>(401, "invalid_credentials", "账号或密码错误。");
        var app = this.Render();
        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
        Input(app, "#uid", "player");
        Input(app, "#pwd", "wrong");
        Submit(app, ".acct form");

        Click(app, ".primary");

        app.WaitForAssertion(() => Assert.Equal("账号或密码错误。", app.Find(".acct .err").TextContent));
        Assert.Equal("player", app.Find("#uid").GetAttribute("value"));
        Assert.Equal(string.Empty, app.Find("#pwd").GetAttribute("value") ?? string.Empty);
        Assert.Equal("服务器正常", app.Find(".srv span").TextContent);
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
        Assert.Null(this.harness.Gate.LastChange);

        Input(app, "#change-old", "secret-1");
        Input(app, "#change-new", "secret-2");
        Input(app, "#change-confirm", "secret-2");
        Submit(app, ".acct form");
        app.WaitForAssertion(() => Assert.Equal("账号登录", app.Find(".acct h2").TextContent));
        Assert.Equal(new PasswordChangeRequest("player", "secret-1", "secret-2"), this.harness.Gate.LastChange);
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
        Excluded.AssertNone(app);

        Input(app, "#reg-id", "newbie");
        Input(app, "#reg-pwd", "secret-1");
        Input(app, "#reg-pwd2", "secret-2");
        Submit(app, ".acct form");
        Assert.Equal("两次输入的密码不一致。", app.Find(".acct .err").TextContent);
        Assert.Empty(this.harness.Gate.Registrations);

        Input(app, "#reg-pwd", "secret-1");
        Input(app, "#reg-pwd2", "secret-1");
        Submit(app, ".acct form");

        app.WaitForAssertion(() => Assert.Equal("账号登录", app.Find(".acct h2").TextContent));
        Assert.Equal("账号注册成功，请登录。", app.Find(".acct .notice").TextContent);
        Assert.Equal("newbie", app.Find("#uid").GetAttribute("value"));
    }

    [Fact]
    public void Registration_closed_by_the_server_hides_the_register_entry()
    {
        this.harness.Gate.Status = FakeGate.Ok(ShellHarness.Status(registration: false));
        var app = this.Render();

        app.WaitForAssertion(() => Assert.Equal("服务器正常", app.Find(".srv span").TextContent));
        Assert.Empty(app.FindAll(".row .linkbtn"));
    }

    /// <summary>TASK-03 快审 N-3：注册被服务端拒绝后，"注册"显示为禁用，"返回登录"可以点。</summary>
    [Fact]
    public void After_the_server_rejects_a_registration_register_is_disabled_and_back_to_login_works()
    {
        this.harness.Gate.Registration = FakeGate.Outcome<RegisterResponse>(GateOutcome.TokenRejected, 401, "unauthorized", "unauthorized");
        var app = this.Render();
        app.WaitForAssertion(() => Assert.False(app.Find(".row .linkbtn").HasAttribute("disabled")));
        Click(app, ".row .linkbtn");
        Input(app, "#reg-id", "newbie");
        Input(app, "#reg-pwd", "secret-1");
        Input(app, "#reg-pwd2", "secret-1");

        Submit(app, ".acct form");

        app.WaitForAssertion(() => Assert.Equal("token 错误", app.Find(".srv span").TextContent));
        Assert.Equal("Launcher.ini 中的 Token 与服务端不一致", app.Find(".acct .err").TextContent);
        Assert.True(app.Find("button.login").HasAttribute("disabled"));
        var back = app.FindAll(".acct button").Single(button => button.TextContent == "返回登录");
        Assert.False(back.HasAttribute("disabled"));

        ClickText(app, ".acct button", "返回登录");

        Assert.Equal("账号登录", app.Find(".acct h2").TextContent);
    }

    private static void Click(IRenderedComponent<LauncherApp> app, string selector) =>
        app.InvokeAsync(() => app.Find(selector).Click()).GetAwaiter().GetResult();

    private static void ClickAt(IRenderedComponent<LauncherApp> app, string selector, int index) =>
        app.InvokeAsync(() => app.FindAll(selector)[index].Click()).GetAwaiter().GetResult();

    private static void ClickText(IRenderedComponent<LauncherApp> app, string selector, string text) =>
        app.InvokeAsync(() => app.FindAll(selector).Single(element => element.TextContent == text).Click()).GetAwaiter().GetResult();

    private static void Input(IRenderedComponent<LauncherApp> app, string selector, string value) =>
        app.InvokeAsync(() => app.Find(selector).Input(value)).GetAwaiter().GetResult();

    private static void Submit(IRenderedComponent<LauncherApp> app, string selector) =>
        app.InvokeAsync(() => app.Find(selector).Submit()).GetAwaiter().GetResult();

    private IRenderedComponent<LauncherApp> Render()
    {
        this.shell = this.harness.Create();
        this.context.Services.AddSingleton(this.shell);
        return this.context.Render<LauncherApp>();
    }
}

/// <summary>Spec RQ-009"不包含"清单：渲染出的 DOM 中不得出现这些元素与文字。</summary>
internal static class Excluded
{
    /// <summary>联网版中资讯、轮播、更新日志、设置、自更新横幅、齿轮菜单、进度条所用的元素。</summary>
    public static readonly string[] Selectors =
    [
        ".news", ".feed", ".carousel", ".slide", ".dots", ".tabs", ".nav", ".banner", ".gear", ".menu", ".menu-scrim",
        ".track", ".fill", ".sheet", ".log", ".vers", ".set", ".chip", "[role=menu]", "[role=menuitem]", "[role=tab]",
    ];

    /// <summary>
    /// 资讯（公告、活动）、更新日志、设置、更新、下载、暂停与继续、修复、自更新横幅（立即重启、启动器版本）、
    /// 齿轮菜单（更多操作、导出诊断日志）、打开游戏目录、维护、PVF 不一致。
    /// </summary>
    public static readonly string[] Words =
    [
        "公告", "活动", "更新", "日志", "设置", "下载", "暂停", "继续", "修复", "重启", "启动器",
        "更多操作", "⚙", "诊断", "目录", "维护", "PVF", "数据与客户端版本不一致",
    ];

    public static void AssertNone(IRenderedComponent<LauncherApp> app)
    {
        foreach (var selector in Selectors)
        {
            Assert.True(app.FindAll(selector).Count == 0, $"不应出现 {selector}");
        }

        var markup = app.Markup;
        foreach (var word in Words)
        {
            Assert.False(markup.Contains(word, StringComparison.OrdinalIgnoreCase), $"不应出现 {word}");
        }
    }
}
