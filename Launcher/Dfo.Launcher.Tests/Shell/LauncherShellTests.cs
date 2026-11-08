using Dfo.Launcher.Api;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;

namespace Dfo.Launcher.Tests.Shell;

public sealed class LauncherShellTests
{
    [Fact]
    public async Task Invalid_configuration_blocks_HTTP_and_retry_recovers_to_ready()
    {
        var harness = new ShellHarness();
        harness.Configuration.Error = "Launcher.ini 缺少 BaseUrl。";
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(ServerState.ConfigError, shell.Server);
        Assert.Equal("Launcher.ini 缺少 BaseUrl。", shell.ServerMessage);
        Assert.Equal(0, harness.ClientsCreated);
        Assert.False(shell.Primary.Enabled);
        Assert.Contains("launcher_configuration_invalid", harness.Log.Events);

        harness.Configuration.Error = null;
        await shell.RetryAsync();

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Null(shell.ServerMessage);
        Assert.True(shell.RegistrationEnabled);
    }

    [Theory]
    [InlineData("network", "无法连接服务器，请检查网络后重试。")]
    [InlineData("version", "服务器版本与此启动器不兼容。")]
    [InlineData("status", "服务暂不可用，请稍后重试。")]
    public async Task Bootstrap_problems_leave_the_server_unavailable_and_retryable(string problem, string message)
    {
        var harness = new ShellHarness();
        harness.Api.Bootstrap = problem switch
        {
            "network" => new(null, "network_error", message),
            "version" => new(new LauncherBootstrap("2", "ready", true)),
            _ => new(new LauncherBootstrap("1", "maintenance", true)),
        };
        using var shell = harness.Create();

        await shell.InitializeAsync();

        Assert.Equal(ServerState.Unavailable, shell.Server);
        Assert.Equal(message, shell.ServerMessage);
        Assert.False(shell.CanRegister);
        Assert.Equal("服务器暂不可用", shell.Primary.Hint);

        harness.Api.Bootstrap = new(new LauncherBootstrap("1", "ready", false));
        await shell.RetryAsync();

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.False(shell.RegistrationEnabled);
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
        Assert.Empty(harness.Api.Logins);
        Assert.Equal(new PrimaryAction(PrimaryActionKind.StartGame, "开始游戏", true, false), shell.Primary);
    }

    [Fact]
    public async Task Start_game_logs_in_saves_remembered_credentials_launches_and_closes_by_default()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "password-secret", remember: true);

        await shell.StartGameAsync();

        Assert.Equal([("player", "password-secret")], harness.Api.Logins);
        Assert.Equal([new LauncherPreferences("player", "password-secret", true)], harness.Preferences.Saved);
        Assert.Single(harness.Game.Launched);
        Assert.Equal(GameRunState.Running, shell.Run);
        Assert.Equal(1, harness.Window.Closed);
        Assert.Contains("login_and_launch_succeeded", harness.Log.Events);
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
        harness.Api.Login = new(null, "invalid_credentials", "账号或密码错误。");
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
    public async Task Field_errors_from_login_are_listed_in_key_order()
    {
        var harness = new ShellHarness();
        harness.Api.Login = new(null, "invalid_request", "请求字段无效。",
            new Dictionary<string, string> { ["password"] = "密码太短。", ["loginId"] = "账号格式不对。" });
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
        harness.Api.Login = new(null, "network_error", "无法连接服务器，请检查网络后重试。");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.True(shell.IsSignedIn);
        Assert.Equal("无法连接服务器，请检查网络后重试。", shell.LaunchError);
        Assert.True(shell.Primary.Enabled);

        harness.Api.Login = new(ShellHarness.ValidLogin());
        await shell.StartGameAsync();

        Assert.Null(shell.LaunchError);
        Assert.Equal(2, harness.Api.Logins.Count);
    }

    [Fact]
    public async Task Launch_failure_is_recoverable_and_never_claims_running()
    {
        var harness = new ShellHarness();
        harness.Game.Result = new GameLaunchResult(false, "game_not_found", "启动器目录中未找到 DNF.exe。");
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        await shell.StartGameAsync();

        Assert.Equal(GameRunState.Idle, shell.Run);
        Assert.Equal("启动器目录中未找到 DNF.exe。", shell.LaunchError);
        Assert.Equal(0, harness.Window.Closed);
        Assert.True(shell.Primary.Enabled);
    }

    [Fact]
    public async Task Duplicate_start_is_gated_while_the_first_login_is_in_flight()
    {
        var harness = new ShellHarness();
        harness.Settings.Loaded = new LauncherSettings(AfterLaunchBehavior.KeepOpen);
        harness.Api.LoginGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        var first = shell.StartGameAsync();
        Assert.Equal(GameRunState.Starting, shell.Run);
        Assert.False(shell.Primary.Enabled);
        await shell.StartGameAsync();
        harness.Api.LoginGate.SetResult();
        await first;

        Assert.Single(harness.Api.Logins);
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
        Assert.Empty(harness.Api.Registrations);

        harness.Api.Registration = new("newbie");
        await shell.RegisterAsync(" newbie ", "secret-1", "secret-1");

        Assert.Equal([("newbie", "secret-1")], harness.Api.Registrations);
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
        harness.Api.Registration = new(null, "account_exists", "账号已存在。");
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
        harness.Api.Bootstrap = new(new LauncherBootstrap("1", "ready", false));
        using var shell = harness.Create();
        await shell.InitializeAsync();

        shell.ShowRegister();

        Assert.Equal(AccountForm.Login, shell.Form);
    }

    [Fact]
    public async Task Update_states_take_over_the_primary_button()
    {
        var harness = new ShellHarness();
        harness.Updates.Snapshot = new(new ContentUpdateStatus(ContentUpdateKind.UpdateAvailable, "0.2.12", "0.2.13"));
        using var shell = harness.Create();
        await shell.InitializeAsync();
        shell.SignIn("player", "secret", remember: false);

        Assert.Equal(new PrimaryAction(PrimaryActionKind.Update, "更新", true, true), shell.Primary);

        await shell.StartGameAsync();
        Assert.Empty(harness.Api.Logins);
    }

    [Fact]
    public async Task After_launch_setting_is_loaded_and_saved()
    {
        var harness = new ShellHarness();
        harness.Settings.Loaded = new LauncherSettings(AfterLaunchBehavior.KeepOpen);
        using var shell = harness.Create();
        await shell.InitializeAsync();
        Assert.Equal(AfterLaunchBehavior.KeepOpen, shell.AfterLaunch);

        await shell.SetAfterLaunchAsync(AfterLaunchBehavior.Minimize);
        await shell.SetAfterLaunchAsync(AfterLaunchBehavior.Minimize);

        Assert.Equal([new LauncherSettings(AfterLaunchBehavior.Minimize)], harness.Settings.Saved);
    }

    [Fact]
    public async Task Changed_fires_for_state_transitions()
    {
        var harness = new ShellHarness();
        using var shell = harness.Create();
        var changes = 0;
        shell.Changed += () => changes++;

        await shell.InitializeAsync();
        var afterInitialize = changes;
        shell.SignIn("player", "secret", remember: false);

        Assert.True(afterInitialize > 0);
        Assert.True(changes > afterInitialize);
    }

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
