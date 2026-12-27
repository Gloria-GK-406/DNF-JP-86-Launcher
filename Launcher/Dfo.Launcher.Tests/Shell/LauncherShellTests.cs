using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Tests.Shell;

public sealed class LauncherShellTests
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
        harness.Gateway.PasswordResult = new(null, "invalid_request", "请求字段无效", errors, 400);
        await shell.ChangePasswordAsync("player", "secret-1", "short", "short");
        Assert.Contains("新密码", shell.AccountError);
        Assert.Equal(AccountForm.ChangePassword, shell.Form);
        harness.Gateway.PasswordResult = new(new PasswordChanged());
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
        Assert.False(shell.Primary.Enabled);
        Assert.False(shell.CanSwitchAccount);
        shell.ShowLogin();
        Assert.True(shell.IsSignedIn);
        shell.ShowPasswordChange("other");
        harness.Gateway.PasswordResult = new(null, "invalid_credentials", "账号或密码错误。", HttpStatus: 401);
        await shell.ChangePasswordAsync("other", "wrong", "secret-2", "secret-2");
        Assert.Equal("账号或旧密码错误。", shell.AccountError);
        Assert.Empty(harness.Preferences.Saved);
        Assert.Equal(AccountForm.ChangePassword, shell.Form);

        harness.Gateway.PasswordResult = new(new PasswordChanged());
        await shell.ChangePasswordAsync("other", "secret-1", "secret-2", "secret-2");
        Assert.Equal("player", harness.Gateway.LastChange!.LoginId);
        Assert.Equal(new LauncherPreferences("player", null, true), Assert.Single(harness.Preferences.Saved));
        Assert.False(shell.IsSignedIn);
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.False(shell.Primary.Enabled);
        Assert.Empty(harness.Gateway.Logins);
    }

    [Fact]
    public async Task Invalid_configuration_blocks_the_gateway_and_retry_recovers_to_ready()
    {
        var harness = new ShellHarness();
        harness.Configuration.Error = "Launcher.ini 缺少 BaseUrl。";
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(ServerState.ConfigError, shell.Server);
        Assert.Equal("配置错误", shell.ServerLabel);
        Assert.Equal("Launcher.ini 缺少 BaseUrl。", shell.ServerMessage);
        Assert.Empty(harness.Gateway.Configured);
        Assert.Equal(0, harness.Gateway.StatusCalls);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "开始游戏", false, false, "启动器配置有误"), shell.Primary);
        Assert.Contains("launcher_configuration_invalid", harness.Log.Events);
        Assert.DoesNotContain("confirm", harness.SelfUpdates.Calls);

        harness.Configuration.Error = null;
        await shell.RetryAsync();

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Null(shell.ServerMessage);
        Assert.Equal([FakeConfigurationSource.BaseUrl], harness.Gateway.Configured);
        Assert.True(shell.RegistrationEnabled);
        Assert.Equal(1, harness.SelfUpdates.Calls.Count(call => call == "confirm"));
        Assert.Equal(["check"], harness.Content.Calls);
    }

    public static TheoryData<string, ServerState, string, string?, string?> GatewayStates => new()
    {
        { "ready", ServerState.Ready, "服务器正常", null, null },
        { "maintenance", ServerState.Maintenance, "维护中", "服务器维护中", "服务器维护中" },
        { "server", ServerState.Unavailable, "服务器不可用", "服务器暂不可用", "服务器暂不可用" },
        { "pvf", ServerState.PvfMismatch, "服务器不可用", "服务器数据与客户端版本不一致，暂时无法登录", "服务器数据与客户端版本不一致，暂时无法登录" },
        { "unreachable", ServerState.Unreachable, "无法连接", GatewayClientErrors.NetworkErrorMessage, "无法连接服务器" },
    };

    [Theory]
    [MemberData(nameof(GatewayStates))]
    public async Task Each_gateway_status_sets_the_capsule_the_prompt_and_whether_the_game_can_start(
        string status, ServerState state, string capsule, string? prompt, string? hint)
    {
        var harness = new ShellHarness();
        harness.Gateway.Status = StatusOf(status);
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(state, shell.Server);
        Assert.Equal(capsule, shell.ServerLabel);
        Assert.Equal(prompt, shell.ServerMessage);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "开始游戏", state == ServerState.Ready, false, hint), shell.Primary);
        Assert.Equal(state == ServerState.Ready, shell.CanRegister);

        await shell.StartGameAsync();

        Assert.Equal(state == ServerState.Ready ? 1 : 0, harness.Gateway.Logins.Count);
    }

    [Theory]
    [InlineData(ApiErrorCodes.Maintenance, ServerState.Maintenance, "服务器维护中")]
    [InlineData(ApiErrorCodes.ServerUnavailable, ServerState.Unavailable, "服务器暂不可用")]
    [InlineData(ApiErrorCodes.PvfMismatch, ServerState.PvfMismatch, "服务器数据与客户端版本不一致，暂时无法登录")]
    public async Task Gateway_503_on_login_maps_to_the_status_prompt_and_keeps_the_account(string code, ServerState state, string prompt)
    {
        var harness = new ShellHarness();
        harness.Gateway.Login = new(null, code, "网关给出的原文", null, 503);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal(prompt, shell.LaunchError);
        Assert.Equal(state, shell.Server);
        Assert.Equal(prompt, shell.ServerMessage);
        Assert.True(shell.IsSignedIn);
        Assert.Empty(harness.Game.Launched);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.False(shell.Primary.Enabled);
    }

    [Theory]
    [InlineData(ApiErrorCodes.Maintenance, "服务器维护中")]
    [InlineData(ApiErrorCodes.ServerUnavailable, "服务器暂不可用")]
    [InlineData(ApiErrorCodes.PvfMismatch, "服务器数据与客户端版本不一致，暂时无法登录")]
    public async Task Gateway_503_on_registration_maps_to_the_status_prompt(string code, string prompt)
    {
        var harness = new ShellHarness();
        harness.Gateway.Registration = new(null, code, "网关给出的原文", null, 503);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowRegister();

        await shell.RegisterAsync("newbie", "secret", "secret");

        Assert.Equal(prompt, shell.AccountError);
        Assert.Equal(AccountForm.Register, shell.Form);
        Assert.False(shell.CanRegister);
    }

    [Fact]
    public async Task Signing_in_is_local_and_unlocks_the_start_button()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "开始游戏", false, false, "请先在右侧登录"), shell.Primary);

        shell.SignIn("  ", "secret", remember: false);
        Assert.False(shell.IsSignedIn);
        Assert.Equal("请输入账号和密码。", shell.AccountError);

        shell.SignIn(" player ", "secret", remember: true);

        Assert.True(shell.IsSignedIn);
        Assert.Equal("player", shell.LoginId);
        Assert.Null(shell.AccountError);
        Assert.Empty(harness.Gateway.Logins);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "开始游戏", true, false), shell.Primary);
    }

    [Fact]
    public async Task Start_game_logs_in_through_the_gateway_launches_with_the_status_launch_value_and_closes_by_default()
    {
        var harness = new ShellHarness();
        var login = ShellHarness.ValidLogin();
        harness.Gateway.Login = new(login);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "password-secret", remember: true);

        await shell.StartGameAsync();

        Assert.Equal([("player", "password-secret")], harness.Gateway.Logins);
        Assert.Equal([new LauncherPreferences("player", "password-secret", true)], harness.Preferences.Saved);
        var launched = Assert.Single(harness.Game.Launched);
        Assert.Equal(GameLaunchKinds.A21, launched.Launch);
        Assert.Same(login, launched.Login);
        Assert.Equal(GameRunState.Running, shell.Run);
        Assert.Equal(1, harness.Window.Closed);
        Assert.Contains("login_and_launch_succeeded", harness.Log.Events);
    }

    [Theory]
    [InlineData("a22")]
    [InlineData("A21")]
    public async Task Unknown_launch_value_reports_an_error_without_logging_in_or_starting_the_game(string launch)
    {
        var harness = new ShellHarness();
        harness.Gateway.Status = new(GatewayStatus.Ready(ShellHarness.Server(launch)));
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal("不支持的启动方式", shell.LaunchError);
        Assert.Empty(harness.Gateway.Logins);
        Assert.Empty(harness.Game.Launched);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Equal(0, harness.Window.Closed);
    }

    [Fact]
    public async Task Not_remembering_clears_saved_credentials_on_start()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "password-secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal([LauncherPreferences.Empty], harness.Preferences.Saved);
    }

    [Fact]
    public async Task Minimize_after_launch_restores_the_window_when_the_game_exits()
    {
        var harness = new ShellHarness();
        harness.Settings.Loaded = new LauncherSettings(AfterLaunchBehavior.Minimize);
        var exited = new TaskCompletionSource();
        harness.Game.Result = new GameLaunchResult(true, Exited: exited.Task);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal(1, harness.Window.Minimized);
        Assert.Equal(0, harness.Window.Closed);
        Assert.Equal(GameRunState.Running, shell.Run);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "游戏运行中", false, false), shell.Primary);
        Assert.False(shell.CanSwitchAccount);
        Assert.False(shell.CanRepair);

        exited.SetResult();
        await WaitUntilAsync(() => shell.Run == GameRunState.Idle);

        Assert.Equal(1, harness.Window.Restored);
        Assert.True(shell.Primary.Enabled);
    }

    [Fact]
    public async Task Keep_open_never_touches_the_window()
    {
        var harness = new ShellHarness();
        harness.Settings.Loaded = new LauncherSettings(AfterLaunchBehavior.KeepOpen);
        harness.Game.Result = new GameLaunchResult(true, Exited: Task.CompletedTask);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();
        await WaitUntilAsync(() => shell.Run == GameRunState.Idle);

        Assert.Equal((0, 0, 0), (harness.Window.Minimized, harness.Window.Restored, harness.Window.Closed));
    }

    [Fact]
    public async Task Rejected_credentials_sign_out_and_show_the_error_in_the_login_form()
    {
        var harness = new ShellHarness();
        harness.Gateway.Login = new(null, "invalid_credentials", "账号或密码错误。", null, 401);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "wrong", remember: true);

        await shell.StartGameAsync();

        Assert.False(shell.IsSignedIn);
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.Equal("账号或密码错误。", shell.AccountError);
        Assert.Null(shell.LaunchError);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Empty(harness.Game.Launched);
        Assert.Empty(harness.Preferences.Saved);
        Assert.False(shell.Primary.Enabled);
    }

    [Fact]
    public async Task Token_rejection_from_the_server_is_not_treated_as_wrong_credentials()
    {
        // N-5：注册、登录的 401 按 code 区分；unauthorized 是网关与服务端之间的 token 问题，不能让玩家重新输密码。
        var harness = new ShellHarness();
        harness.Gateway.Login = new(null, "unauthorized", "token 缺失或不匹配。", null, 401);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: true);

        await shell.StartGameAsync();

        Assert.True(shell.IsSignedIn);
        Assert.Null(shell.AccountError);
        Assert.Equal("token 缺失或不匹配。", shell.LaunchError);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Empty(harness.Game.Launched);
    }

    [Fact]
    public async Task Field_errors_from_login_are_listed_in_key_order()
    {
        var harness = new ShellHarness();
        harness.Gateway.Login = new(null, "invalid_request", "请求字段无效。",
            new Dictionary<string, string> { ["password"] = "密码太短。", ["loginId"] = "账号格式不对。" }, 400);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("p", "x", remember: false);

        await shell.StartGameAsync();

        Assert.False(shell.IsSignedIn);
        Assert.Equal(["账号格式不对。", "密码太短。"], shell.FieldErrors);
        Assert.Null(shell.AccountError);
    }

    [Fact]
    public async Task Service_failures_during_start_keep_the_account_signed_in()
    {
        var harness = new ShellHarness();
        harness.Gateway.Login = FakeGateway.Unreachable<LoginResponse>();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.True(shell.IsSignedIn);
        Assert.Equal(GatewayClientErrors.NetworkErrorMessage, shell.LaunchError);
        Assert.True(shell.Primary.Enabled);

        harness.Gateway.Login = new(ShellHarness.ValidLogin());
        await shell.StartGameAsync();

        Assert.Null(shell.LaunchError);
        Assert.Equal(2, harness.Gateway.Logins.Count);
    }

    [Fact]
    public async Task Launch_failure_is_recoverable_and_never_claims_running()
    {
        var harness = new ShellHarness();
        harness.Game.Result = new GameLaunchResult(false, "game_not_found", "游戏目录中未找到 DNF.exe。");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Equal("游戏目录中未找到 DNF.exe。", shell.LaunchError);
        Assert.Equal(0, harness.Window.Closed);
        Assert.True(shell.Primary.Enabled);
    }

    [Fact]
    public async Task Duplicate_start_is_gated_while_the_first_login_is_in_flight()
    {
        var harness = new ShellHarness();
        harness.Settings.Loaded = new LauncherSettings(AfterLaunchBehavior.KeepOpen);
        harness.Gateway.LoginGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        var first = shell.StartGameAsync();
        Assert.Equal(GameRunState.Starting, shell.Run);
        Assert.False(shell.Primary.Enabled);
        await shell.StartGameAsync();
        harness.Gateway.LoginGate.SetResult();
        await first;

        Assert.Single(harness.Gateway.Logins);
        Assert.Single(harness.Game.Launched);
    }

    [Fact]
    public async Task Remembered_credentials_restore_a_signed_in_card()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("remembered", "remembered-password", true);
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.True(shell.IsSignedIn);
        Assert.True(shell.Remember);
        Assert.Equal("remembered", shell.LoginId);
        Assert.True(shell.Primary.Enabled);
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
    }

    [Fact]
    public async Task Switching_account_forgets_the_remembered_password()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("remembered", "remembered-password", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        await shell.SwitchAccountAsync();

        Assert.False(shell.IsSignedIn);
        Assert.Equal("remembered", shell.LoginId);
        Assert.Equal([new LauncherPreferences("remembered", null, true)], harness.Preferences.Saved);
    }

    [Fact]
    public async Task Registration_checks_confirmation_locally_then_returns_to_login()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowRegister();
        Assert.Equal(AccountForm.Register, shell.Form);

        await shell.RegisterAsync("newbie", "secret-1", "secret-2");

        Assert.Equal(["两次输入的密码不一致。"], shell.FieldErrors);
        Assert.Empty(harness.Gateway.Registrations);

        harness.Gateway.Registration = new(new RegisterResponse("newbie"));
        await shell.RegisterAsync(" newbie ", "secret-1", "secret-1");

        Assert.Equal([("newbie", "secret-1")], harness.Gateway.Registrations);
        Assert.Equal(AccountForm.Login, shell.Form);
        Assert.Equal("newbie", shell.LoginId);
        Assert.Equal("账号注册成功，请登录。", shell.AccountNotice);
        Assert.False(shell.IsSignedIn);
        Assert.Contains("registration_succeeded", harness.Log.Events);
    }

    [Fact]
    public async Task Registration_errors_keep_the_register_form()
    {
        var harness = new ShellHarness();
        harness.Gateway.Registration = new(null, "account_exists", "账号已存在。", null, 409);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.ShowRegister();

        await shell.RegisterAsync("taken", "secret", "secret");

        Assert.Equal(AccountForm.Register, shell.Form);
        Assert.Equal("账号已存在。", shell.AccountError);
    }

    [Fact]
    public async Task Registration_is_unavailable_when_the_server_disables_it()
    {
        var harness = new ShellHarness();
        harness.Gateway.Status = new(GatewayStatus.Ready(ShellHarness.Server(registration: false)));
        using var shell = harness.Create();
        await shell.InitializeAsync();

        shell.ShowRegister();

        Assert.False(shell.RegistrationEnabled);
        Assert.Equal(AccountForm.Login, shell.Form);
    }

    public static TheoryData<ContentStatus, PrimaryAction> ContentStates => new()
    {
        { new(ContentUpdaterState.Checking), new(PrimaryActionKind.None, "检查中…", false, false) },
        { new(ContentUpdaterState.Scanning), new(PrimaryActionKind.None, "检查中…", false, false) },
        { new(ContentUpdaterState.UpdateAvailable, "0.2.12", "0.2.13", 1000, 3), new(PrimaryActionKind.Update, "更新", true, true) },
        { new(ContentUpdaterState.Downloading, "0.2.12", "0.2.13"), new(PrimaryActionKind.PauseDownload, "暂停", true, true) },
        { new(ContentUpdaterState.Paused, "0.2.12", "0.2.13"), new(PrimaryActionKind.ResumeDownload, "继续", true, true) },
        { new(ContentUpdaterState.Applying, "0.2.12", "0.2.13"), new(PrimaryActionKind.None, "安装中…", false, false) },
        { new(ContentUpdaterState.NeedsRepair, Message: "没有找到版本信息", RepairReason: RepairReason.MissingInstalled), new(PrimaryActionKind.Repair, "重建版本信息", true, true) },
        { new(ContentUpdaterState.NotGameDirectory, Message: "当前目录不是游戏客户端"), new(PrimaryActionKind.None, "无法开始游戏", false, false) },
        { TooLargeRepair(), new(PrimaryActionKind.None, "无法开始游戏", false, false) },
        { new(ContentUpdaterState.Failed, Message: "更新失败", CanRetry: true), new(PrimaryActionKind.StartGame, "开始游戏", false, false) },
        { new(ContentUpdaterState.GatewayError, Message: "无法连接"), new(PrimaryActionKind.StartGame, "开始游戏", false, false) },
        { new(ContentUpdaterState.NoRemoteVersion, Message: "没有版本"), new(PrimaryActionKind.StartGame, "开始游戏", false, false) },
        { new(ContentUpdaterState.TrustNotConfigured, Message: "没有信任根"), new(PrimaryActionKind.StartGame, "开始游戏", false, false) },
        { new(ContentUpdaterState.InvalidManifest, Message: "签名无效"), new(PrimaryActionKind.StartGame, "开始游戏", false, false) },
    };

    [Theory]
    [MemberData(nameof(ContentStates))]
    public async Task Content_states_drive_the_primary_button_and_only_up_to_date_content_can_start_the_game(
        ContentStatus status, PrimaryAction expected)
    {
        var harness = new ShellHarness();
        harness.Content.CheckResult = status;
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(expected, shell.Primary);

        await shell.StartGameAsync();

        Assert.Empty(harness.Gateway.Logins);
        Assert.Empty(harness.Game.Launched);
    }

    [Fact]
    public async Task Missing_version_info_prompts_and_accepting_starts_the_rebuild()
    {
        var harness = new ShellHarness();
        harness.Content.CheckResult = MissingVersionInfo();
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(ContentPromptKind.Rebuild, shell.Prompt);

        await shell.AcceptPromptAsync();

        Assert.Equal(["check", "repair"], harness.Content.Calls);
        Assert.Null(shell.Prompt);
        Assert.True(shell.Content.CanStartGame);
    }

    [Fact]
    public async Task Dismissed_rebuild_prompt_stays_dismissed_while_the_button_still_rebuilds()
    {
        var harness = new ShellHarness();
        harness.Content.CheckResult = MissingVersionInfo();
        using var shell = harness.Create();
        await shell.InitializeAsync();

        shell.DismissPrompt();
        Assert.Null(shell.Prompt);

        await shell.RetryContentAsync();
        Assert.Equal(ContentUpdaterState.NeedsRepair, shell.Content.State);
        Assert.Null(shell.Prompt);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.Repair, "重建版本信息", true, true), shell.Primary);
    }

    [Fact]
    public async Task Repair_over_the_limit_never_downloads_and_tells_again_on_every_repair_the_player_starts()
    {
        var harness = new ShellHarness();
        harness.Content.CheckResult = MissingVersionInfo();
        harness.Content.RepairResult = TooLargeRepair();
        using var shell = harness.Create();
        await shell.InitializeAsync();

        await shell.AcceptPromptAsync();
        Assert.Equal(ContentPromptKind.DownloadTooLarge, shell.Prompt);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.None, "无法开始游戏", false, false), shell.Primary);

        // 提示上唯一的按钮"知道了"走 DismissPrompt；AcceptPromptAsync 也只关闭，不下载。
        await shell.AcceptPromptAsync();
        Assert.Null(shell.Prompt);
        await shell.UpdateContentAsync();
        await shell.RetryContentAsync();

        await shell.RepairAsync();
        Assert.Equal(ContentPromptKind.DownloadTooLarge, shell.Prompt);

        shell.DismissPrompt();
        Assert.Null(shell.Prompt);
        Assert.DoesNotContain("update", harness.Content.Calls);
        Assert.Equal(["check", "repair", "check", "repair"], harness.Content.Calls);
    }

    private static ContentStatus TooLargeRepair() =>
        new(ContentUpdaterState.DownloadTooLarge, null, "0.2.13", 3L << 30, 500,
            Message: ContentUpdater.DownloadTooLargeMessage(ContentUpdater.DefaultDownloadLimitBytes), IsRepair: true);

    [Fact]
    public async Task Version_update_over_the_limit_prompts_once_and_cannot_update_or_start()
    {
        var harness = new ShellHarness();
        harness.Content.CheckResult = new(ContentUpdaterState.DownloadTooLarge, "0.2.12", "0.2.13", 3L << 30, 425,
            Message: ContentUpdater.DownloadTooLargeMessage(ContentUpdater.DefaultDownloadLimitBytes));
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(ContentPromptKind.DownloadTooLarge, shell.Prompt);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.None, "无法开始游戏", false, false), shell.Primary);

        shell.DismissPrompt();
        await shell.UpdateContentAsync();
        await shell.RetryContentAsync();

        Assert.Null(shell.Prompt);
        Assert.Equal(ContentUpdaterState.DownloadTooLarge, shell.Content.State);
        Assert.DoesNotContain("update", harness.Content.Calls);
    }

    [Fact]
    public async Task Not_a_game_directory_prompts_and_cannot_repair()
    {
        var harness = new ShellHarness();
        harness.Content.CheckResult = new(ContentUpdaterState.NotGameDirectory, Message: "当前目录不是游戏客户端");
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(ContentPromptKind.NotGameDirectory, shell.Prompt);
        Assert.False(shell.CanRepair);

        await shell.AcceptPromptAsync();
        await shell.RepairAsync();

        Assert.Null(shell.Prompt);
        Assert.Equal(["check"], harness.Content.Calls);
        Assert.False(shell.Primary.Enabled);
    }

    private static ContentStatus MissingVersionInfo() =>
        new(ContentUpdaterState.NeedsRepair, TargetVersion: "0.2.13", Message: "没有找到版本信息", RepairReason: RepairReason.MissingInstalled);

    [Fact]
    public async Task Update_pause_and_resume_go_to_the_content_updater()
    {
        var harness = new ShellHarness();
        harness.Content.CheckResult = new(ContentUpdaterState.UpdateAvailable, "0.2.12", "0.2.13", 1000, 3);
        harness.Content.UpdateResult = new(ContentUpdaterState.Paused, "0.2.12", "0.2.13");
        using var shell = harness.Create();
        await shell.InitializeAsync();

        await shell.UpdateContentAsync();
        Assert.Equal(ContentUpdaterState.Paused, shell.Content.State);
        Assert.Equal("继续", shell.Primary.Text);

        harness.Content.UpdateResult = new(ContentUpdaterState.UpToDate, "0.2.13", "0.2.13");
        await shell.UpdateContentAsync();
        Assert.Equal(["check", "update", "update"], harness.Content.Calls);
        Assert.Equal(ContentUpdaterState.UpToDate, shell.Content.State);

        harness.Content.Publish(new(ContentUpdaterState.Downloading, "0.2.13", "0.2.14"));
        await WaitUntilAsync(() => shell.Content.State == ContentUpdaterState.Downloading);
        shell.PauseDownload();
        Assert.Equal(1, harness.Content.Pauses);
    }

    [Fact]
    public async Task Maintenance_still_allows_content_updates_and_repair_but_not_the_game()
    {
        var harness = new ShellHarness();
        harness.Gateway.Status = new(GatewayStatus.Maintenance());
        harness.Content.CheckResult = new(ContentUpdaterState.UpdateAvailable, "0.2.12", "0.2.13", 1000, 3);
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(new PrimaryAction(PrimaryActionKind.Update, "更新", true, true), shell.Primary);
        Assert.True(shell.CanRepair);

        await shell.UpdateContentAsync();

        Assert.Equal(["check", "update"], harness.Content.Calls);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "开始游戏", false, false, "服务器维护中"), shell.Primary);

        await shell.RepairAsync();
        Assert.Equal(["check", "update", "repair"], harness.Content.Calls);
    }

    [Fact]
    public async Task Content_check_exceptions_become_a_retryable_error_instead_of_crashing()
    {
        var harness = new ShellHarness();
        harness.Content.CheckException = new IOException("installed.json is locked");
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(ContentUpdaterState.Failed, shell.Content.State);
        Assert.False(string.IsNullOrEmpty(shell.Content.Message));
        Assert.False(shell.Primary.Enabled);
        Assert.Contains("content_update_failed", harness.Log.Events);

        harness.Content.CheckException = null;
        await shell.RetryContentAsync();

        Assert.Equal(ContentUpdaterState.UpToDate, shell.Content.State);
        Assert.True(shell.Primary.Enabled);
    }

    [Fact]
    public async Task Required_launcher_update_is_prepared_at_once_and_blocks_login_registration_game_and_content_updates()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, RunningVersion = "1.0.0", TargetVersion = "1.1.0" };
        harness.SelfUpdates.PrepareGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Content.CheckResult = new(ContentUpdaterState.UpdateAvailable, "0.2.12", "0.2.13", 1000, 3);
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();

        await shell.InitializeAsync();
        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.Downloading);

        Assert.Equal(["check", "prepare"], harness.SelfUpdates.Calls.Where(call => call != "confirm"));
        Assert.True(shell.SelfUpdateBlocks);
        Assert.False(shell.CanSignIn);
        Assert.False(shell.CanRegister);
        Assert.False(shell.CanRepair);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.Update, "更新", false, true), shell.Primary);
        await shell.UpdateContentAsync();
        await shell.RepairAsync();
        Assert.Equal(["check"], harness.Content.Calls);

        harness.Content.Publish(new(ContentUpdaterState.UpToDate, "0.2.13", "0.2.13"));
        await WaitUntilAsync(() => shell.Content.State == ContentUpdaterState.UpToDate);
        Assert.False(shell.Primary.Enabled);
        await shell.StartGameAsync();
        Assert.Empty(harness.Gateway.Logins);

        harness.SelfUpdates.PrepareGate.SetResult();
        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.ReadyToRestart);
        Assert.True(shell.SelfUpdateBlocks);
        Assert.False(shell.Primary.Enabled);
    }

    [Fact]
    public async Task A_signed_out_card_cannot_sign_in_while_the_launcher_update_blocks()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, TargetVersion = "1.1.0" };
        using var shell = harness.Create();
        await shell.InitializeAsync();
        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.ReadyToRestart);

        shell.SignIn("player", "secret", remember: false);
        shell.ShowRegister();

        Assert.False(shell.IsSignedIn);
        Assert.Equal(AccountForm.Login, shell.Form);
    }

    [Fact]
    public async Task Failed_launcher_update_still_blocks_and_can_be_retried()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, TargetVersion = "1.1.0" };
        harness.SelfUpdates.PrepareResult = new()
        {
            State = LauncherSelfUpdateState.Failed,
            TargetVersion = "1.1.0",
            ErrorCode = LauncherSelfUpdateErrors.DownloadFailed,
            Message = LauncherSelfUpdateErrors.DownloadFailedMessage,
        };
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.Failed);

        Assert.True(shell.SelfUpdateBlocks);
        Assert.False(shell.Primary.Enabled);

        harness.SelfUpdates.PrepareResult = new() { State = LauncherSelfUpdateState.ReadyToRestart, TargetVersion = "1.1.0" };
        await shell.RetrySelfUpdateAsync();

        Assert.Equal(LauncherSelfUpdateState.ReadyToRestart, shell.SelfUpdate.State);
        Assert.Equal(2, harness.SelfUpdates.Calls.Count(call => call == "prepare"));
    }

    [Fact]
    public async Task Restart_now_starts_the_bootstrapper_and_closes_or_asks_to_reopen_when_it_cannot()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, TargetVersion = "1.1.0" };
        using var shell = harness.Create();
        await shell.InitializeAsync();
        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.ReadyToRestart);

        harness.SelfUpdates.RestartResult = false;
        shell.RestartLauncher();

        Assert.True(shell.SelfUpdateRestartFailed);
        Assert.Equal(0, harness.Window.Closed);

        harness.SelfUpdates.RestartResult = true;
        shell.RestartLauncher();

        Assert.Equal(2, harness.SelfUpdates.Calls.Count(call => call == "restart"));
        Assert.Equal(1, harness.Window.Closed);
    }

    [Fact]
    public async Task Start_rechecks_content_before_logging_in_and_shows_update_when_a_new_version_appeared()
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.True(shell.Primary.Enabled);

        harness.Content.CheckResult = new(ContentUpdaterState.UpdateAvailable, "0.2.13", "0.2.14", 1000, 1);
        await shell.StartGameAsync();

        Assert.Empty(harness.Gateway.Logins);
        Assert.Empty(harness.Game.Launched);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Null(shell.LaunchError);
        Assert.Equal(["check", "check"], harness.Content.Calls);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.Update, "更新", true, true), shell.Primary);
    }

    [Fact]
    public async Task Start_rechecks_the_launcher_before_logging_in_and_a_new_launcher_version_forces_the_update()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpToDate, RunningVersion = "1.0.0", TargetVersion = "1.0.0" };
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.True(shell.Primary.Enabled);

        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, RunningVersion = "1.0.0", TargetVersion = "1.1.0" };
        await shell.StartGameAsync();
        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.ReadyToRestart);

        Assert.Empty(harness.Gateway.Logins);
        Assert.Empty(harness.Game.Launched);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.True(shell.SelfUpdateBlocks);
        Assert.False(shell.Primary.Enabled);
        Assert.Equal(["check"], harness.Content.Calls);
    }

    [Fact]
    public async Task A_launcher_update_found_while_logging_in_stops_the_launch()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpToDate, RunningVersion = "1.0.0" };
        harness.Gateway.LoginGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        var start = shell.StartGameAsync();
        await WaitUntilAsync(() => harness.Gateway.Logins.Count == 1);
        harness.SelfUpdates.Publish(new() { State = LauncherSelfUpdateState.UpdateRequired, RunningVersion = "1.0.0", TargetVersion = "1.1.0" });
        harness.Gateway.LoginGate.SetResult();
        await start;

        Assert.Empty(harness.Game.Launched);
        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Equal(0, harness.Window.Closed);
    }

    [Fact]
    public async Task Refresh_rechecks_an_up_to_date_launcher_so_a_newly_published_version_is_forced()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpToDate, RunningVersion = "1.0.0" };
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, RunningVersion = "1.0.0", TargetVersion = "1.1.0" };
        harness.Clock.FireAll();

        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.ReadyToRestart);
        Assert.True(shell.SelfUpdateBlocks);
        Assert.False(shell.Primary.Enabled);
    }

    [Fact]
    public async Task Server_becoming_ready_rechecks_up_to_date_content_but_a_steady_ready_server_does_not()
    {
        var harness = new ShellHarness();
        harness.Gateway.Status = new(GatewayStatus.Maintenance());
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.Equal(["check"], harness.Content.Calls);

        harness.Clock.FireAll();
        await WaitUntilAsync(() => harness.Gateway.StatusCalls == 2);
        await Task.Delay(50);
        Assert.Equal(["check"], harness.Content.Calls);

        harness.Gateway.Status = new(GatewayStatus.Ready(ShellHarness.Server()));
        harness.Content.CheckResult = new(ContentUpdaterState.UpdateAvailable, "0.2.13", "0.2.14", 1000, 1);
        harness.Clock.FireAll();

        await WaitUntilAsync(() => shell.Content.State == ContentUpdaterState.UpdateAvailable);
        Assert.Equal(["check", "check"], harness.Content.Calls);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.Update, "更新", true, true), shell.Primary);

        harness.Content.UpdateResult = new(ContentUpdaterState.UpToDate, "0.2.14", "0.2.14");
        await shell.UpdateContentAsync();
        harness.Clock.FireAll();
        await WaitUntilAsync(() => harness.Gateway.StatusCalls == 4);
        await Task.Delay(50);
        Assert.Equal(["check", "check", "update"], harness.Content.Calls);
    }

    [Theory]
    [InlineData(LauncherSelfUpdateState.GatewayError)]
    [InlineData(LauncherSelfUpdateState.InvalidManifest)]
    [InlineData(LauncherSelfUpdateState.TrustNotConfigured)]
    public async Task A_failed_launcher_update_check_disables_the_game_until_a_retry_succeeds(LauncherSelfUpdateState state)
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = state, Message = "检查失败" };
        harness.Preferences.Loaded = new LauncherPreferences("player", "secret", true);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Equal(ContentUpdaterState.UpToDate, shell.Content.State);
        Assert.False(shell.SelfUpdateBlocks);
        Assert.True(shell.SelfUpdateCheckFailed);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "开始游戏", false, false), shell.Primary);
        await shell.StartGameAsync();
        Assert.Empty(harness.Gateway.Logins);

        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpToDate };
        await shell.RetryAsync();

        Assert.True(shell.Primary.Enabled);
        await shell.StartGameAsync();
        Assert.Single(harness.Gateway.Logins);
    }

    [Fact]
    public async Task Startup_is_confirmed_after_the_local_check_even_when_the_gateway_is_unreachable()
    {
        var harness = new ShellHarness();
        harness.Gateway.Status = FakeGateway.Unreachable<GatewayStatus>();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.GatewayError, Message = GatewayClientErrors.NetworkErrorMessage };
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal("confirm", harness.SelfUpdates.Calls[0]);
        Assert.Equal(ServerState.Unreachable, shell.Server);

        await shell.RetryAsync();
        Assert.Equal(1, harness.SelfUpdates.Calls.Count(call => call == "confirm"));
    }

    [Fact]
    public async Task Startup_is_not_confirmed_when_the_game_directory_cannot_be_read()
    {
        var harness = new ShellHarness { GameDirectory = Path.Combine(Path.GetTempPath(), $"dfo-missing-{Guid.NewGuid():N}") };
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.DoesNotContain("confirm", harness.SelfUpdates.Calls);
    }

    [Fact]
    public async Task Status_is_refreshed_every_60_seconds_without_flashing_checking()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.Equal([TimeSpan.FromSeconds(60)], harness.Clock.Periods);
        Assert.Equal(1, harness.Gateway.StatusCalls);

        harness.Gateway.Status = new(GatewayStatus.Maintenance());
        var states = new List<ServerState>();
        shell.Changed += () =>
        {
            lock (states)
            {
                states.Add(shell.Server);
            }
        };
        harness.Clock.FireAll();
        await WaitUntilAsync(() => shell.Server == ServerState.Maintenance);

        Assert.Equal(2, harness.Gateway.StatusCalls);
        lock (states)
        {
            Assert.DoesNotContain(ServerState.Checking, states);
        }
    }

    [Fact]
    public async Task Refresh_rechecks_a_launcher_update_check_that_failed_so_going_offline_does_not_skip_it()
    {
        var harness = new ShellHarness();
        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.GatewayError };
        harness.Content.CheckResult = new(ContentUpdaterState.GatewayError, Message: "无法连接");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.False(shell.SelfUpdateBlocks);

        harness.SelfUpdates.CheckResult = new() { State = LauncherSelfUpdateState.UpdateRequired, TargetVersion = "1.1.0" };
        harness.Content.CheckResult = new(ContentUpdaterState.UpToDate, "0.2.13", "0.2.13");
        harness.Clock.FireAll();

        await WaitUntilAsync(() => shell.SelfUpdate.State == LauncherSelfUpdateState.ReadyToRestart);
        await WaitUntilAsync(() => shell.Content.State == ContentUpdaterState.UpToDate);
        Assert.True(shell.SelfUpdateBlocks);
        Assert.Contains("prepare", harness.SelfUpdates.Calls);
        Assert.Equal(["check", "check"], harness.Content.Calls);
    }

    [Fact]
    public async Task Download_limit_is_applied_at_startup_and_changes_take_effect_and_are_saved()
    {
        var harness = new ShellHarness();
        harness.Settings.Loaded = new LauncherSettings(AfterLaunchBehavior.KeepOpen, 5_242_880);
        using var shell = harness.Create();
        await shell.InitializeAsync();

        Assert.Equal(5_242_880, shell.DownloadRateLimit);
        Assert.Equal([5_242_880L], harness.Content.RateLimits);

        await shell.SetDownloadRateLimitAsync(2_097_152);
        await shell.SetDownloadRateLimitAsync(3_000_000);

        Assert.Equal([5_242_880L, 2_097_152L], harness.Content.RateLimits);
        Assert.Equal([new LauncherSettings(AfterLaunchBehavior.KeepOpen, 2_097_152)], harness.Settings.Saved);
    }

    [Fact]
    public async Task After_launch_setting_is_loaded_and_saved_with_the_download_limit()
    {
        var harness = new ShellHarness();
        harness.Settings.Loaded = new LauncherSettings(AfterLaunchBehavior.KeepOpen, 10_485_760);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.Equal(AfterLaunchBehavior.KeepOpen, shell.AfterLaunch);

        await shell.SetAfterLaunchAsync(AfterLaunchBehavior.Minimize);
        await shell.SetAfterLaunchAsync(AfterLaunchBehavior.Minimize);

        Assert.Equal([new LauncherSettings(AfterLaunchBehavior.Minimize, 10_485_760)], harness.Settings.Saved);
    }

    [Fact]
    public async Task Updater_events_are_recorded_and_posted_as_changes()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.Changed += () => changed.TrySetResult();

        harness.Content.Publish(new(ContentUpdaterState.Downloading, "0.2.13", "0.2.14"));

        Assert.Equal(ContentUpdaterState.Downloading, shell.Content.State);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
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

    private static GatewayResult<GatewayStatus> StatusOf(string status) => status switch
    {
        "ready" => new(GatewayStatus.Ready(ShellHarness.Server())),
        "maintenance" => new(GatewayStatus.Maintenance()),
        "server" => new(GatewayStatus.Unavailable(UnavailableReasons.Server)),
        "pvf" => new(GatewayStatus.Unavailable(UnavailableReasons.Pvf)),
        _ => FakeGateway.Unreachable<GatewayStatus>(),
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition was not met in time.");
            await Task.Delay(10);
        }
    }
}
