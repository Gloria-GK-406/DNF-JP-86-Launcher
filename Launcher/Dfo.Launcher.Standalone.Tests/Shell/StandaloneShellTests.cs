using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;
using Dfo.Launcher.Standalone.Preferences;
using Dfo.Launcher.Standalone.Shell;

namespace Dfo.Launcher.Standalone.Tests.Shell;

public sealed class StandaloneShellTests
{
    [Fact]
    public async Task PasswordPolicyFailureDoesNotClearAnotherAccount()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        harness.Preferences.Loaded = new LauncherPreferences("other", "other-password", true);
        shell.ShowPasswordChange("player");
        var errors = new Dictionary<string, string> { ["newPassword"] = "密码长度无效" };
        harness.Gate.PasswordResult = FakeGate.Failed<PasswordChanged>(400, "invalid_request", "请求字段无效", errors);
        await shell.ChangePasswordAsync("player", "secret-1", "short", "short");
        Assert.Contains("新密码", shell.AccountError);
        Assert.Equal(AccountForm.ChangePassword, shell.Form);
        harness.Gate.PasswordResult = new(GateOutcome.Ok, new PasswordChanged());
        await shell.ChangePasswordAsync("player", "secret-1", "secret-2", "secret-2");
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.Empty(harness.Preferences.Saved);
    }

    [Fact]
    public async Task ChangingRememberedPasswordRequiresOldPasswordAndClearsSavedSecretOnlyAfterSuccess()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret-1", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowPasswordChange("other");
        Assert.False(shell.CanStart);
        Assert.False(shell.CanSwitchAccount);
        shell.ShowLogin();
        Assert.True(shell.IsSignedIn);
        shell.ShowPasswordChange("other");
        harness.Gate.PasswordResult = new(GateOutcome.Failed, Error: new ApiError("invalid_credentials", "账号或密码错误。"), HttpStatus: 401);
        await shell.ChangePasswordAsync("other", "wrong", "secret-2", "secret-2");
        Assert.Equal("账号或旧密码错误。", shell.AccountError);
        Assert.Empty(harness.Preferences.Saved);
        Assert.Equal(AccountForm.ChangePassword, shell.Form);

        harness.Gate.PasswordResult = new(GateOutcome.Ok, new PasswordChanged());
        await shell.ChangePasswordAsync("other", "secret-1", "secret-2", "secret-2");
        Assert.Equal("player", harness.Gate.LastChange!.LoginId);
        Assert.Equal(new LauncherPreferences("player", null, true), Assert.Single(harness.Preferences.Saved));
        Assert.False(shell.IsSignedIn);
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.False(shell.CanStart);
        Assert.Empty(harness.Gate.Logins);
    }

    private const string TokenPrompt = "Launcher.ini 中的 Token 与服务端不一致";
    private const string GenericFailure = "操作失败，请重试。";

    // ---- 服务器状态（RQ-006） ----

    public static TheoryData<string, ServerState, string, string?> StatusOutcomes => new()
    {
        { "ok", ServerState.Ready, "服务器正常", null },
        { "token", ServerState.TokenRejected, "token 错误", TokenPrompt },
        { "disabled", ServerState.GateDisabled, "服务器不可用", "服务端未启用 gate 接口或地址不对" },
        { "not-ready", ServerState.NotReady, "服务器不可用", "服务器暂不可用" },
        { "network", ServerState.Unreachable, "无法连接", GateClientMessages.NetworkError },
        { "timeout", ServerState.Unreachable, "无法连接", GateClientMessages.Timeout },
        { "invalid", ServerState.InvalidResponse, "服务器异常", "服务器响应无法识别" },
    };

    [Theory]
    [MemberData(nameof(StatusOutcomes))]
    public async Task Each_status_outcome_sets_the_capsule_and_prompt_and_only_ready_allows_start_and_registration(
        string outcome, ServerState state, string capsule, string? prompt)
    {
        var harness = new ShellHarness();
        harness.Gate.Status = StatusOf(outcome);
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(state, shell.Server);
        Assert.Equal(capsule, shell.ServerLabel);
        Assert.Equal(prompt, shell.ServerMessage);
        Assert.True(shell.IsSignedIn);
        Assert.Equal(state == ServerState.Ready, shell.CanStart);
        Assert.Equal(state == ServerState.Ready, shell.CanRegister);
        Assert.Equal(state == ServerState.Ready, shell.RegistrationEnabled);

        await shell.StartGameAsync();

        Assert.Equal(state == ServerState.Ready ? 1 : 0, harness.Gate.Logins.Count);
    }

    [Fact]
    public async Task Invalid_response_never_shows_the_client_message()
    {
        // F-6：界面文案按 Outcome 映射，不显示 GateResult.Message。
        var harness = new ShellHarness();
        harness.Gate.Status = new GateResult<GameServerStatus>(GateOutcome.InvalidResponse, HttpStatus: 500, Message: "客户端给出的原文");
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(ServerState.InvalidResponse, shell.Server);
        Assert.Equal("服务器响应无法识别", shell.ServerMessage);
    }

    [Fact]
    public async Task While_the_first_check_runs_the_capsule_says_connecting_without_a_prompt()
    {
        var harness = new ShellHarness();
        harness.Gate.StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();

        var initializing = shell.InitializeAsync();
        await ShellHarness.WaitUntilAsync(() => harness.Gate.StatusCalls == 1);

        Assert.Equal(ServerState.Checking, shell.Server);
        Assert.Equal("正在连接服务器…", shell.ServerLabel);
        Assert.Null(shell.ServerMessage);
        Assert.False(shell.CanStart);
        Assert.False(shell.CanRegister);

        harness.Gate.StatusGate.SetResult();
        await initializing;

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.True(shell.CanStart);
    }

    [Fact]
    public async Task Configuration_error_makes_no_request_and_retry_rereads_the_file_until_it_is_fixed()
    {
        var harness = new ShellHarness();
        var valid = harness.Configuration.Text;
        harness.Configuration.Text = $"[Launcher]\nToken={harness.Token}\n";
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(ServerState.ConfigError, shell.Server);
        Assert.Equal("配置错误", shell.ServerLabel);
        Assert.Equal("Launcher.ini 缺少 BaseUrl。", shell.ServerMessage);
        Assert.Empty(harness.Gate.Configured);
        Assert.Equal(0, harness.Gate.Requests);
        Assert.False(shell.CanStart);
        Assert.False(shell.CanRegister);
        Assert.Equal(1, harness.Configuration.Reads);

        await shell.RetryAsync();
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => harness.Configuration.Reads == 3);

        Assert.Equal(ServerState.ConfigError, shell.Server);
        Assert.Equal(0, harness.Gate.Requests);

        harness.Configuration.Text = valid;
        await shell.RetryAsync();

        Assert.Equal(4, harness.Configuration.Reads);
        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Null(shell.ServerMessage);
        var configured = Assert.Single(harness.Gate.Configured);
        Assert.Equal(harness.Token, configured.Token);
        Assert.Equal(1, harness.Gate.StatusCalls);
    }

    [Fact]
    public async Task A_configuration_that_breaks_after_startup_stops_requests_and_disables_start()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.True(shell.CanStart);

        harness.Configuration.Text = "[Launcher]\nBaseUrl=http://example.test/\nToken=" + harness.Token + "\n";
        await shell.RetryAsync();

        Assert.Equal(ServerState.ConfigError, shell.Server);
        Assert.Equal("Launcher.ini 中的 BaseUrl 无效。", shell.ServerMessage);
        Assert.Equal(1, harness.Gate.StatusCalls);
        Assert.False(shell.CanStart);
        await shell.StartGameAsync();
        Assert.Empty(harness.Gate.Logins);
    }

    [Fact]
    public async Task Ready_keeps_launch_login_and_registration_from_the_status()
    {
        var harness = new ShellHarness();
        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status(registration: false, login: "/custom/prefix"));
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.False(shell.RegistrationEnabled);
        Assert.False(shell.CanRegister);
        shell.ShowRegister();
        Assert.Equal(AccountForm.Login, shell.Form);

        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status(registration: true, login: "/custom/prefix"));
        await shell.RetryAsync();

        Assert.True(shell.RegistrationEnabled);
        shell.ShowRegister();
        Assert.Equal(AccountForm.Register, shell.Form);
        await shell.RegisterAsync("newbie", "secret-1", "secret-1");
        shell.SignIn("newbie", "secret-1", remember: false);
        await shell.StartGameAsync();

        Assert.Equal("/custom/prefix", Assert.Single(harness.Gate.Registrations).Login);
        Assert.Equal("/custom/prefix", Assert.Single(harness.Gate.Logins).Login);
        Assert.Equal(GameLaunchKinds.A21, Assert.Single(harness.Game.Launched).Launch);
    }

    // ---- 60 秒刷新 ----

    [Fact]
    public async Task Status_is_refreshed_every_60_seconds_without_flashing_checking()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.Equal([TimeSpan.FromSeconds(60)], harness.Clock.DueTimes);
        Assert.Equal([TimeSpan.FromSeconds(60)], harness.Clock.Periods);
        Assert.Equal(1, harness.Gate.StatusCalls);

        harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.NotReady, 503);
        var states = new List<ServerState>();
        shell.Changed += () =>
        {
            lock (states)
            {
                states.Add(shell.Server);
            }
        };
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => shell.Server == ServerState.NotReady);

        Assert.Equal(2, harness.Gate.StatusCalls);
        Assert.Equal(2, harness.Configuration.Reads);
        lock (states)
        {
            Assert.DoesNotContain(ServerState.Checking, states);
        }

        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status());
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => shell.Server == ServerState.Ready);
        Assert.Equal(3, harness.Gate.StatusCalls);
    }

    [Fact]
    public async Task A_refresh_does_not_start_while_the_previous_one_is_still_running()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();

        harness.Gate.StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => harness.Gate.StatusCalls == 2);
        harness.Clock.FireAll();

        // 进行中的刷新不被重入：定时触发被跳过；重试立即返回，在途期间不再发请求（只记下待重试，见 CH-2(b) 的用例）。
        var retry = shell.RetryAsync();
        Assert.True(retry.IsCompleted);
        await retry;
        await Task.Delay(50);

        Assert.Equal(2, harness.Gate.StatusCalls);
        var pending = harness.Gate.StatusGate;
        harness.Gate.StatusGate = null;
        pending.SetResult();

        // 上一次刷新在线程池上收尾；收尾之后才会再查（补查待重试，或之后的定时触发）。
        await ShellHarness.WaitUntilAsync(() =>
        {
            harness.Clock.FireAll();
            return harness.Gate.StatusCalls >= 3;
        });
    }

    [Fact]
    public async Task Manual_retry_shows_checking_first_and_clears_after_the_result()
    {
        var harness = new ShellHarness();
        harness.Gate.Status = FakeGate.Unreachable<GameServerStatus>();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.Equal(ServerState.Unreachable, shell.Server);

        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status());
        harness.Gate.StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = shell.RetryAsync();
        await ShellHarness.WaitUntilAsync(() => harness.Gate.StatusCalls == 2);

        Assert.Equal(ServerState.Checking, shell.Server);
        Assert.Null(shell.ServerMessage);

        harness.Gate.StatusGate.SetResult();
        await retry;
        Assert.Equal(ServerState.Ready, shell.Server);
    }

    /// <summary>变更挑战 CH-2(b)：初始检查还没结束时点"重试"，不能被吞掉；初始检查结束后按新配置再查一次。</summary>
    [Fact]
    public async Task A_retry_during_the_first_check_checks_again_with_the_new_configuration_afterwards()
    {
        var harness = new ShellHarness();
        var fixedToken = TestTokens.Create();
        harness.Gate.StatusFor = TokenDecides(fixedToken);
        harness.Gate.StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shell = harness.Create();

        var initializing = shell.InitializeAsync();
        await ShellHarness.WaitUntilAsync(() => harness.Gate.StatusCalls == 1);
        harness.Configuration.Text = ShellHarness.Ini(ShellHarness.BaseUrl, fixedToken);
        var retry = shell.RetryAsync();

        var pending = harness.Gate.StatusGate;
        harness.Gate.StatusGate = null;
        pending.SetResult();
        await initializing;
        await retry;

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Equal(2, harness.Gate.StatusCalls);
        Assert.Equal(fixedToken, harness.Gate.Configured[^1].Token);
    }

    /// <summary>变更挑战 CH-2(b)：自动刷新在途时点"重试"，在途检查结束后立即按新配置补查一次；多次点击只补一次。</summary>
    [Fact]
    public async Task Retries_during_an_automatic_refresh_are_merged_into_one_check_with_the_new_configuration()
    {
        var harness = new ShellHarness();
        var fixedToken = TestTokens.Create();
        harness.Gate.StatusFor = TokenDecides(fixedToken);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.Equal(ServerState.TokenRejected, shell.Server);

        harness.Gate.StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => harness.Gate.StatusCalls == 2);
        harness.Configuration.Text = ShellHarness.Ini(ShellHarness.BaseUrl, fixedToken);
        for (var click = 0; click < 3; click++)
        {
            var retry = shell.RetryAsync();
            Assert.True(retry.IsCompleted);
            await retry;
        }

        Assert.Equal(2, harness.Gate.StatusCalls);
        var pending = harness.Gate.StatusGate;
        harness.Gate.StatusGate = null;
        pending.SetResult();

        await ShellHarness.WaitUntilAsync(() => shell.Server == ServerState.Ready);
        await Task.Delay(100);
        Assert.Equal(3, harness.Gate.StatusCalls);
        Assert.Equal(fixedToken, harness.Gate.Configured[^1].Token);
    }

    /// <summary>变更挑战 CH-2(a)：服务器不再就绪时丢掉启动错误，恢复就绪后也不再出现过时的启动错误。</summary>
    [Fact]
    public async Task A_launch_error_is_dropped_when_the_server_stops_being_ready_and_does_not_return_after_recovery()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        harness.Gate.Login = FakeGate.Outcome<LoginResponse>(GateOutcome.InvalidResponse, 500, "internal_error", "内部错误。");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        await shell.StartGameAsync();
        Assert.Equal(GenericFailure, shell.LaunchError);

        harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.TokenRejected, 401);
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => shell.Server == ServerState.TokenRejected);

        Assert.Null(shell.LaunchError);
        Assert.Equal(TokenPrompt, shell.ServerMessage);

        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status());
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => shell.Server == ServerState.Ready);

        Assert.Null(shell.LaunchError);
        Assert.True(shell.CanStart);
    }

    /// <summary>变更挑战 CH-2(a)：登录在途时服务器变为非就绪，随后到来的启动错误不显示，恢复就绪后也不显示。</summary>
    [Fact]
    public async Task A_launch_error_that_arrives_after_the_server_stopped_being_ready_is_never_shown()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        harness.Gate.Login = FakeGate.Outcome<LoginResponse>(GateOutcome.InvalidResponse, 500, "internal_error", "内部错误。");
        harness.Gate.LoginGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        var starting = shell.StartGameAsync();
        harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.NotReady, 503);
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => shell.Server == ServerState.NotReady);
        harness.Gate.LoginGate.SetResult();
        await starting;

        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Null(shell.LaunchError);

        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status());
        harness.Clock.FireAll();
        await ShellHarness.WaitUntilAsync(() => shell.Server == ServerState.Ready);

        Assert.Null(shell.LaunchError);
    }

    // ---- 账号流程（RQ-007） ----

    [Fact]
    public async Task Signing_in_is_local_and_unlocks_start()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.False(shell.CanStart);

        shell.SignIn("  ", "secret", remember: false);
        Assert.False(shell.IsSignedIn);
        Assert.Equal("请输入账号和密码。", shell.AccountError);

        shell.SignIn(" player ", "secret", remember: true);

        Assert.True(shell.IsSignedIn);
        Assert.Equal("player", shell.LoginId);
        Assert.True(shell.Remember);
        Assert.Null(shell.AccountError);
        Assert.Empty(harness.Gate.Logins);
        Assert.True(shell.CanStart);
    }

    [Fact]
    public async Task Registration_checks_the_confirmation_locally_then_registers_and_returns_to_login()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowRegister();
        Assert.Equal(AccountForm.Register, shell.Form);

        await shell.RegisterAsync("newbie", "secret-1", "secret-2");

        Assert.Equal(["两次输入的密码不一致。"], shell.FieldErrors);
        Assert.Empty(harness.Gate.Registrations);
        Assert.Equal(AccountForm.Register, shell.Form);

        harness.Gate.Registration = new GateResult<RegisterResponse>(GateOutcome.Ok, new RegisterResponse("newbie"), HttpStatus: 201);
        await shell.RegisterAsync(" newbie ", "secret-1", "secret-1");

        var registration = Assert.Single(harness.Gate.Registrations);
        Assert.Equal(ShellHarness.LoginPrefix, registration.Login);
        Assert.Equal(new CredentialsRequest("newbie", "secret-1"), registration.Request);
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.Equal("newbie", shell.LoginId);
        Assert.Equal("账号注册成功，请登录。", shell.AccountNotice);
        Assert.Empty(shell.FieldErrors);
        Assert.Null(shell.AccountError);
        Assert.False(shell.IsSignedIn);
        Assert.Contains("registration_succeeded", harness.Log.Events);
    }

    [Fact]
    public async Task Show_login_returns_from_the_register_form()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowRegister();

        shell.ShowLogin();

        Assert.Equal(AccountForm.Login, shell.Form);
    }

    public static TheoryData<string, GateResult<RegisterResponse>, string?, string[]> RegistrationAccountErrors => new()
    {
        { "account_exists", FakeGate.Failed<RegisterResponse>(409, "account_exists", "账号已存在。"), "账号已存在。", [] },
        { "400 without fieldErrors", FakeGate.Failed<RegisterResponse>(400, ApiErrorCodes.InvalidRequest, "请求字段无效。"), "请求字段无效。", [] },
        {
            "400 with fieldErrors",
            FakeGate.Failed<RegisterResponse>(400, ApiErrorCodes.InvalidRequest, "请求字段无效。",
                new Dictionary<string, string> { ["password"] = "密码太短。", ["loginId"] = "账号格式不对。" }),
            null,
            ["账号格式不对。", "密码太短。"]
        },
        { "500", FakeGate.Outcome<RegisterResponse>(GateOutcome.InvalidResponse, 500), GenericFailure, [] },
        { "302", FakeGate.Outcome<RegisterResponse>(GateOutcome.InvalidResponse, 302), GenericFailure, [] },
        {
            "500 even with a server message",
            new GateResult<RegisterResponse>(GateOutcome.InvalidResponse, Error: new ApiError("internal_error", "服务端内部错误。"), HttpStatus: 500, Message: "客户端原文"),
            GenericFailure,
            []
        },
    };

    [Theory]
    [MemberData(nameof(RegistrationAccountErrors))]
    public async Task Registration_errors_that_are_not_about_the_server_keep_the_register_form_and_the_server_state(
        string name, GateResult<RegisterResponse> result, string? accountError, string[] fieldErrors)
    {
        Assert.NotNull(name);
        var harness = new ShellHarness();
        harness.Gate.Registration = result;
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowRegister();

        await shell.RegisterAsync("taken", "secret", "secret");

        Assert.Equal(AccountForm.Register, shell.Form);
        Assert.Equal(accountError, shell.AccountError);
        Assert.Equal(fieldErrors, shell.FieldErrors);
        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.True(shell.CanRegister);
    }

    public static TheoryData<GateOutcome, int?, ServerState, string> ServerRejections => new()
    {
        { GateOutcome.TokenRejected, 401, ServerState.TokenRejected, TokenPrompt },
        { GateOutcome.TokenRejected, 429, ServerState.TokenRejected, TokenPrompt },
        { GateOutcome.GateDisabled, 404, ServerState.GateDisabled, "服务端未启用 gate 接口或地址不对" },
        { GateOutcome.NotReady, 503, ServerState.NotReady, "服务器暂不可用" },
        { GateOutcome.Unreachable, null, ServerState.Unreachable, GateClientMessages.NetworkError },
    };

    [Theory]
    [MemberData(nameof(ServerRejections))]
    public async Task Registration_rejected_by_the_server_changes_the_server_state(
        GateOutcome outcome, int? status, ServerState state, string prompt)
    {
        var harness = new ShellHarness();
        harness.Gate.Registration = Rejection<RegisterResponse>(outcome, status);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowRegister();

        await shell.RegisterAsync("newbie", "secret", "secret");

        Assert.Equal(state, shell.Server);
        Assert.Equal(prompt, shell.ServerMessage);
        Assert.Equal(prompt, shell.AccountError);
        Assert.Empty(shell.FieldErrors);
        Assert.False(shell.CanRegister);
        Assert.False(shell.RegistrationEnabled);
    }

    [Fact]
    public async Task Login_invalid_credentials_and_unauthorized_give_different_prompts()
    {
        // invalid_credentials：账号错误，退回登录表单，服务器状态不变。
        var harness = new ShellHarness();
        harness.Gate.Login = FakeGate.Failed<LoginResponse>(401, "invalid_credentials", "账号或密码错误。");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "wrong", remember: true);

        await shell.StartGameAsync();

        Assert.False(shell.IsSignedIn);
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.Equal("账号或密码错误。", shell.AccountError);
        Assert.Null(shell.LaunchError);
        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Empty(harness.Game.Launched);
        Assert.Empty(harness.Preferences.Saved);

        // unauthorized：token 错误，保持已登录，服务器状态改为 token 错误，提示不说账号或密码。
        var other = new ShellHarness();
        other.Gate.Login = new GateResult<LoginResponse>(
            GateOutcome.TokenRejected, Error: new ApiError("unauthorized", "token 缺失或不匹配。"), HttpStatus: 401);
        using var second = other.Create();
        await second.InitializeAsync();
        second.SignIn("player", "secret", remember: true);

        await second.StartGameAsync();

        Assert.True(second.IsSignedIn);
        Assert.Equal(ServerState.TokenRejected, second.Server);
        Assert.Equal("token 错误", second.ServerLabel);
        Assert.Equal(TokenPrompt, second.ServerMessage);
        Assert.Equal(TokenPrompt, second.AccountError);
        Assert.DoesNotContain("密码", second.AccountError);
        Assert.Null(second.LaunchError);
        Assert.Equal(GameRunState.Idle, second.Run);
        Assert.False(second.CanStart);
        Assert.Empty(other.Game.Launched);
        Assert.Empty(other.Preferences.Saved);
    }

    [Theory]
    [MemberData(nameof(ServerRejections))]
    public async Task Login_rejected_by_the_server_changes_the_server_state_keeps_the_account_and_recovers_after_retry(
        GateOutcome outcome, int? status, ServerState state, string prompt)
    {
        var harness = new ShellHarness();
        harness.Gate.Login = Rejection<LoginResponse>(outcome, status);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal(state, shell.Server);
        Assert.Equal(prompt, shell.ServerMessage);
        Assert.Equal(prompt, shell.AccountError);
        Assert.True(shell.IsSignedIn);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.False(shell.CanStart);
        Assert.Empty(harness.Game.Launched);

        harness.Gate.Login = FakeGate.Ok(ShellHarness.ValidLogin());
        await shell.RetryAsync();

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Null(shell.AccountError);
        Assert.True(shell.CanStart);
        await shell.StartGameAsync();
        Assert.Single(harness.Game.Launched);
    }

    [Fact]
    public async Task Login_failures_with_a_generic_cause_show_the_generic_text_even_when_the_server_gave_a_message()
    {
        var harness = new ShellHarness();
        harness.Gate.Login = new GateResult<LoginResponse>(
            GateOutcome.InvalidResponse, Error: new ApiError("internal_error", "服务端内部错误。"), HttpStatus: 500, Message: "客户端原文");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal(GenericFailure, shell.LaunchError);
        Assert.Null(shell.AccountError);
        Assert.True(shell.IsSignedIn);
        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.True(shell.CanStart);

        harness.Gate.Login = FakeGate.Outcome<LoginResponse>(GateOutcome.InvalidResponse, 302);
        await shell.StartGameAsync();
        Assert.Equal(GenericFailure, shell.LaunchError);
        Assert.Equal(2, harness.Gate.Logins.Count);
    }

    [Fact]
    public async Task Login_400_without_field_errors_shows_the_server_message_and_with_them_lists_the_field_errors()
    {
        var harness = new ShellHarness();
        harness.Gate.Login = FakeGate.Failed<LoginResponse>(400, ApiErrorCodes.InvalidRequest, "请求字段无效。");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("p", "x", remember: false);

        await shell.StartGameAsync();

        Assert.False(shell.IsSignedIn);
        Assert.Equal("请求字段无效。", shell.AccountError);
        Assert.Empty(shell.FieldErrors);
        Assert.Equal(ServerState.Ready, shell.Server);

        harness.Gate.Login = FakeGate.Failed<LoginResponse>(400, ApiErrorCodes.InvalidRequest, "请求字段无效。",
            new Dictionary<string, string> { ["password"] = "密码太短。", ["loginId"] = "账号格式不对。" });
        shell.SignIn("p", "x", remember: false);
        await shell.StartGameAsync();

        Assert.Equal(["账号格式不对。", "密码太短。"], shell.FieldErrors);
        Assert.Null(shell.AccountError);
    }

    // ---- 记住账号 ----

    [Fact]
    public async Task Remembered_credentials_are_saved_on_login_success_and_restored_as_a_signed_in_card()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "password-secret", remember: true);

        await shell.StartGameAsync();

        Assert.Equal([new LauncherPreferences("player", "password-secret", true)], harness.Preferences.Saved);

        var next = new ShellHarness();
        next.Preferences.Loaded = harness.Preferences.Saved[^1];
        using var restored = next.Create();
        await restored.InitializeAsync();

        Assert.True(restored.IsSignedIn);
        Assert.True(restored.Remember);
        Assert.Equal("player", restored.LoginId);
        Assert.True(restored.CanStart);
        await restored.StartGameAsync();
        Assert.Equal(new CredentialsRequest("player", "password-secret"), Assert.Single(next.Gate.Logins).Request);
    }

    [Fact]
    public async Task Remembered_credentials_are_restored_even_when_the_configuration_is_broken()
    {
        var harness = new ShellHarness();
        harness.Configuration.Text = "[Launcher]\n";
        harness.Preferences.Loaded = new LauncherPreferences("remembered", "remembered-password", true);
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(ServerState.ConfigError, shell.Server);
        Assert.True(shell.IsSignedIn);
        Assert.Equal("remembered", shell.LoginId);
        Assert.False(shell.CanStart);
    }

    [Fact]
    public async Task Remembered_account_without_password_only_prefills_the_form()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("remembered", null, true);
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.False(shell.IsSignedIn);
        Assert.Equal("remembered", shell.LoginId);
        Assert.True(shell.Remember);
        Assert.False(shell.CanStart);
    }

    [Fact]
    public async Task Unchecking_remember_clears_the_saved_credentials_when_the_login_succeeds()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("remembered", "remembered-password", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        await shell.SwitchAccountAsync();
        Assert.Equal([new LauncherPreferences("remembered", null, true)], harness.Preferences.Saved);
        Assert.False(shell.IsSignedIn);

        shell.SignIn("player", "password-secret", remember: false);
        harness.Gate.Login = FakeGate.Failed<LoginResponse>(401, "invalid_credentials", "账号或密码错误。");
        await shell.StartGameAsync();
        Assert.Single(harness.Preferences.Saved);

        shell.SignIn("player", "password-secret", remember: false);
        harness.Gate.Login = FakeGate.Ok(ShellHarness.ValidLogin());
        await shell.StartGameAsync();

        Assert.Equal(LauncherPreferences.Empty, harness.Preferences.Saved[^1]);
        Assert.Equal(2, harness.Preferences.Saved.Count);
    }

    [Fact]
    public async Task Switching_account_forgets_the_password_and_keeps_only_a_remembered_login_id()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);
        Assert.True(shell.CanSwitchAccount);

        await shell.SwitchAccountAsync();

        Assert.False(shell.IsSignedIn);
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.Empty(harness.Preferences.Saved);
        Assert.False(shell.CanStart);
    }

    // ---- 开始游戏（RQ-008） ----

    [Fact]
    public async Task Start_logs_in_launches_with_the_status_launch_and_the_login_response_then_closes_the_window()
    {
        var harness = new ShellHarness();
        var login = ShellHarness.ValidLogin();
        harness.Gate.Login = FakeGate.Ok(login);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "password-secret", remember: false);

        await shell.StartGameAsync();

        var request = Assert.Single(harness.Gate.Logins);
        Assert.Equal(ShellHarness.LoginPrefix, request.Login);
        Assert.Equal(new CredentialsRequest("player", "password-secret"), request.Request);
        var launched = Assert.Single(harness.Game.Launched);
        Assert.Equal(GameLaunchKinds.A21, launched.Launch);
        Assert.Same(login, launched.Login);
        Assert.Equal(1, harness.Window.Closed);
        Assert.Equal(0, harness.Window.Minimized);
        Assert.Equal(GameRunState.Running, shell.Run);
        Assert.False(shell.CanStart);
        Assert.False(shell.CanSwitchAccount);
        Assert.Null(shell.LaunchError);
        Assert.Contains("login_and_launch_succeeded", harness.Log.Events);

        await shell.StartGameAsync();
        Assert.Single(harness.Gate.Logins);
    }

    [Fact]
    public async Task Launch_failure_shows_the_library_message_and_can_be_retried()
    {
        var harness = new ShellHarness();
        harness.Game.Result = new GameLaunchResult(false, "game_not_found", "游戏目录中未找到 DNF.exe。");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal("游戏目录中未找到 DNF.exe。", shell.LaunchError);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Equal(0, harness.Window.Closed);
        Assert.True(shell.IsSignedIn);
        Assert.True(shell.CanStart);

        harness.Game.Result = new GameLaunchResult(true, Exited: new TaskCompletionSource().Task);
        await shell.StartGameAsync();

        Assert.Null(shell.LaunchError);
        Assert.Equal(2, harness.Gate.Logins.Count);
        Assert.Equal(2, harness.Game.Launched.Count);
        Assert.Equal(1, harness.Window.Closed);
    }

    [Theory]
    [InlineData("a22")]
    [InlineData("A21")]
    public async Task An_unsupported_launch_value_is_reported_without_logging_in(string launch)
    {
        var harness = new ShellHarness();
        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status(launch));
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal(GameLauncher.UnsupportedLaunchMessage, shell.LaunchError);
        Assert.Empty(harness.Gate.Logins);
        Assert.Empty(harness.Game.Launched);
        Assert.Equal(0, harness.Window.Closed);
        Assert.True(shell.CanStart);
    }

    [Fact]
    public async Task A_second_start_is_ignored_while_the_first_login_is_in_flight()
    {
        var harness = new ShellHarness();
        harness.Gate.LoginGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        var first = shell.StartGameAsync();
        Assert.Equal(GameRunState.Starting, shell.Run);
        Assert.False(shell.CanStart);
        Assert.False(shell.CanSwitchAccount);
        Assert.True(shell.IsAccountBusy);
        await shell.StartGameAsync();
        harness.Gate.LoginGate.SetResult();
        await first;

        Assert.Single(harness.Gate.Logins);
        Assert.Single(harness.Game.Launched);
        Assert.Equal(1, harness.Window.Closed);
    }

    [Fact]
    public async Task Start_is_unavailable_until_the_server_is_ready_and_the_player_signed_in()
    {
        var harness = new ShellHarness();
        harness.Gate.Status = FakeGate.Outcome<GameServerStatus>(GateOutcome.NotReady, 503);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        Assert.False(shell.CanStart);
        await shell.StartGameAsync();
        Assert.Empty(harness.Gate.Logins);

        harness.Gate.Status = FakeGate.Ok(ShellHarness.Status());
        await shell.RetryAsync();
        Assert.True(shell.CanStart);

        await shell.SwitchAccountAsync();
        Assert.False(shell.CanStart);
        await shell.StartGameAsync();
        Assert.Empty(harness.Gate.Logins);
    }

    [Fact]
    public void Window_buttons_go_to_the_host_window()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();

        shell.MinimizeWindow();
        shell.CloseWindow();

        Assert.Equal((1, 1), (harness.Window.Minimized, harness.Window.Closed));
    }

    [Fact]
    public async Task Changed_fires_for_state_transitions()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        var changes = 0;
        shell.Changed += () => Interlocked.Increment(ref changes);

        await shell.InitializeAsync();
        var afterInitialize = Volatile.Read(ref changes);
        shell.SignIn("player", "secret", remember: false);

        Assert.True(afterInitialize > 0);
        Assert.True(Volatile.Read(ref changes) > afterInitialize);
    }

    private static GateResult<T> Rejection<T>(GateOutcome outcome, int? status)
        where T : class => outcome switch
        {
            GateOutcome.Unreachable => FakeGate.Unreachable<T>(),
            GateOutcome.TokenRejected when status == 429 => FakeGate.Outcome<T>(outcome, 429, "too_many_requests", "失败次数过多。"),
            GateOutcome.TokenRejected => FakeGate.Outcome<T>(outcome, 401, "unauthorized", "token 缺失或不匹配。"),
            GateOutcome.GateDisabled => FakeGate.Outcome<T>(outcome, 404, "not_found", "接口不存在。"),
            GateOutcome.NotReady => FakeGate.Outcome<T>(outcome, 503, "service_unavailable", "服务端未就绪。"),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
        };

    /// <summary>带 <paramref name="acceptedToken"/> 的配置得到就绪，其余配置得到 token 错误。</summary>
    private static Func<StandaloneConfiguration, GateResult<GameServerStatus>> TokenDecides(string acceptedToken) =>
        configuration => string.Equals(configuration.Token, acceptedToken, StringComparison.Ordinal)
            ? FakeGate.Ok(ShellHarness.Status())
            : FakeGate.Outcome<GameServerStatus>(GateOutcome.TokenRejected, 401);

    private static GateResult<GameServerStatus> StatusOf(string outcome) => outcome switch
    {
        "ok" => FakeGate.Ok(ShellHarness.Status()),
        "token" => FakeGate.Outcome<GameServerStatus>(GateOutcome.TokenRejected, 401),
        "disabled" => FakeGate.Outcome<GameServerStatus>(GateOutcome.GateDisabled, 404),
        "not-ready" => FakeGate.Outcome<GameServerStatus>(GateOutcome.NotReady, 503),
        "network" => FakeGate.Unreachable<GameServerStatus>(),
        "timeout" => FakeGate.Unreachable<GameServerStatus>(GateClientMessages.Timeout),
        _ => FakeGate.Outcome<GameServerStatus>(GateOutcome.InvalidResponse, 500),
    };
}
