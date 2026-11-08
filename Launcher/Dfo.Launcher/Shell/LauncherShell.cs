using Dfo.Launcher.Api;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Updates;

namespace Dfo.Launcher.Shell;

public enum ServerState
{
    Checking,
    Ready,
    Unavailable,
    ConfigError,
}

public enum AccountForm
{
    Login,
    Register,
}

public enum GameRunState
{
    Idle,
    Starting,
    Running,
}

public enum PrimaryActionKind
{
    StartGame,
    Update,
    PauseDownload,
    None,
}

/// <summary>The big button in the action bar: its label, whether it can be pressed and why not.</summary>
public sealed record PrimaryAction(PrimaryActionKind Kind, string Text, bool Enabled, bool Accent, string? Hint = null);

/// <summary>The host window as the shell needs it; implemented by the WPF window.</summary>
public interface ILauncherWindow
{
    void Minimize();

    void Restore();

    void Close();

    void OpenFolder(string path);
}

/// <summary>
/// The launcher's whole UI state, independent of any UI technology. Razor components render it and call
/// its methods; <see cref="Changed"/> tells them to re-render.
/// </summary>
/// <remarks>
/// Signing in is local: the account card only keeps the credentials. The HTTP login runs when the player
/// presses "开始游戏", because a ticket is valid for 180 seconds and can be redeemed once
/// (Document/LauncherV2-Design.md, prototype "就绪 · 已登录").
/// </remarks>
public sealed class LauncherShell(
    string gameDirectory,
    ILauncherConfigurationSource configuration,
    ILauncherApiClientFactory clients,
    ILauncherPreferencesStore preferences,
    ILauncherSettingsStore settings,
    IGameLauncher gameLauncher,
    IUpdateService updates,
    ILauncherWindow window,
    ILauncherEventLog log) : IDisposable
{
    private const string GenericFailure = "操作失败，请重试。";

    private ILauncherApiClient? apiClient;
    private string password = string.Empty;
    private int accountOperation;
    private int serverCheck;
    private int initialized;

    public event Action? Changed;

    public string GameDirectory => gameDirectory;

    public ServerState Server { get; private set; } = ServerState.Checking;

    public string? ServerMessage { get; private set; }

    public bool RegistrationEnabled { get; private set; }

    public bool IsSignedIn { get; private set; }

    public AccountForm Form { get; private set; } = AccountForm.Login;

    public string LoginId { get; private set; } = string.Empty;

    public bool Remember { get; private set; }

    /// <summary>A non-error message for the account card, such as a finished registration.</summary>
    public string? AccountNotice { get; private set; }

    public string? AccountError { get; private set; }

    public IReadOnlyList<string> FieldErrors { get; private set; } = [];

    public bool IsAccountBusy => Volatile.Read(ref this.accountOperation) != 0;

    public GameRunState Run { get; private set; } = GameRunState.Idle;

    public string? LaunchError { get; private set; }

    public UpdateSnapshot Updates { get; private set; } = UpdateSnapshot.NotConfigured;

    public bool LauncherBannerDismissed { get; private set; }

    public AfterLaunchBehavior AfterLaunch { get; private set; } = LauncherSettings.Default.AfterLaunch;

    public bool CanRegister =>
        this.Server == ServerState.Ready && this.RegistrationEnabled && !this.IsAccountBusy;

    public bool CanSwitchAccount => this.IsSignedIn && this.Run == GameRunState.Idle;

    public PrimaryAction Primary => this.ComputePrimary();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref this.initialized, 1) != 0)
        {
            return;
        }

        var saved = await preferences.LoadAsync(cancellationToken);
        if (saved.Remember && !string.IsNullOrEmpty(saved.LoginId))
        {
            this.LoginId = saved.LoginId;
            this.Remember = true;
            if (!string.IsNullOrEmpty(saved.Password))
            {
                this.password = saved.Password;
                this.IsSignedIn = true;
            }
        }

        this.AfterLaunch = (await settings.LoadAsync(cancellationToken)).AfterLaunch;
        this.NotifyChanged();

        await this.CheckUpdatesAsync(cancellationToken);
        await this.CheckServerAsync(cancellationToken);
    }

    public Task RetryAsync(CancellationToken cancellationToken = default) =>
        this.CheckServerAsync(cancellationToken);

    /// <summary>Keeps the credentials for the next game start; no network call.</summary>
    public void SignIn(string loginId, string enteredPassword, bool remember)
    {
        if (this.IsAccountBusy || this.IsSignedIn)
        {
            return;
        }

        this.ClearAccountMessages();
        loginId = (loginId ?? string.Empty).Trim();
        if (loginId.Length == 0 || string.IsNullOrEmpty(enteredPassword))
        {
            this.LoginId = loginId;
            this.AccountError = "请输入账号和密码。";
            this.NotifyChanged();
            return;
        }

        this.LoginId = loginId;
        this.password = enteredPassword;
        this.Remember = remember;
        this.IsSignedIn = true;
        this.LaunchError = null;
        this.NotifyChanged();
    }

    /// <summary>"切换账号": forgets the kept password, including a remembered one.</summary>
    public async Task SwitchAccountAsync(CancellationToken cancellationToken = default)
    {
        if (!this.CanSwitchAccount)
        {
            return;
        }

        this.password = string.Empty;
        this.IsSignedIn = false;
        this.Form = AccountForm.Login;
        this.LaunchError = null;
        this.ClearAccountMessages();
        if (this.Remember)
        {
            await preferences.SaveAsync(new LauncherPreferences(this.LoginId, null, true), cancellationToken);
        }

        this.NotifyChanged();
    }

    public void ShowRegister()
    {
        if (!this.CanRegister || this.IsSignedIn)
        {
            return;
        }

        this.Form = AccountForm.Register;
        this.ClearAccountMessages();
        this.NotifyChanged();
    }

    public void ShowLogin()
    {
        if (this.IsAccountBusy)
        {
            return;
        }

        this.Form = AccountForm.Login;
        this.ClearAccountMessages();
        this.NotifyChanged();
    }

    public async Task RegisterAsync(
        string loginId,
        string enteredPassword,
        string confirmation,
        CancellationToken cancellationToken = default)
    {
        if (this.Form != AccountForm.Register || !this.CanRegister || this.apiClient is null)
        {
            return;
        }

        this.ClearAccountMessages();
        loginId = (loginId ?? string.Empty).Trim();
        if (!string.Equals(enteredPassword, confirmation, StringComparison.Ordinal))
        {
            this.FieldErrors = ["两次输入的密码不一致。"];
            this.NotifyChanged();
            return;
        }

        if (!this.TryBeginAccountOperation())
        {
            return;
        }

        try
        {
            var result = await this.apiClient.RegisterAsync(loginId, enteredPassword, cancellationToken);
            if (!result.Succeeded)
            {
                this.ApplyAccountError(result);
                log.Write("api_operation_rejected");
                return;
            }

            log.Write("registration_succeeded");
            this.LoginId = result.Value!;
            this.Form = AccountForm.Login;
            this.AccountNotice = "账号注册成功，请登录。";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.AccountError = "操作已取消，可以重试。";
        }
        catch
        {
            log.Write("launcher_operation_failed");
            this.AccountError = GenericFailure;
        }
        finally
        {
            this.EndAccountOperation();
        }
    }

    /// <summary>Logs in over HTTP, saves the remembered credentials, starts DNF.exe and applies the after-launch setting.</summary>
    public async Task StartGameAsync(CancellationToken cancellationToken = default)
    {
        if (this.Primary is not { Kind: PrimaryActionKind.StartGame, Enabled: true }
            || this.apiClient is null
            || !this.TryBeginAccountOperation())
        {
            return;
        }

        Task? exited = null;
        try
        {
            this.LaunchError = null;
            this.Run = GameRunState.Starting;
            this.NotifyChanged();

            var login = await this.apiClient.LoginAsync(this.LoginId, this.password, cancellationToken);
            if (!login.Succeeded)
            {
                log.Write("api_operation_rejected");
                this.Run = GameRunState.Idle;
                if (IsCredentialRejection(login))
                {
                    this.password = string.Empty;
                    this.IsSignedIn = false;
                    this.Form = AccountForm.Login;
                    this.ApplyAccountError(login);
                }
                else
                {
                    this.LaunchError = login.Message ?? GenericFailure;
                }

                return;
            }

            await preferences.SaveAsync(
                this.Remember
                    ? new LauncherPreferences(this.LoginId, this.password, true)
                    : LauncherPreferences.Empty,
                cancellationToken);

            var launched = gameLauncher.Launch(login.Value!);
            if (!launched.Succeeded)
            {
                this.Run = GameRunState.Idle;
                this.LaunchError = launched.Message ?? "无法启动游戏。";
                return;
            }

            log.Write("login_and_launch_succeeded");
            this.Run = GameRunState.Running;
            exited = launched.Exited;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.Run = GameRunState.Idle;
            this.LaunchError = "操作已取消，可以重试。";
        }
        catch
        {
            log.Write("launcher_operation_failed");
            this.Run = GameRunState.Idle;
            this.LaunchError = GenericFailure;
        }
        finally
        {
            this.EndAccountOperation();
        }

        if (this.Run == GameRunState.Running)
        {
            this.ApplyAfterLaunch(exited);
        }
    }

    public async Task SetAfterLaunchAsync(AfterLaunchBehavior behavior, CancellationToken cancellationToken = default)
    {
        if (this.AfterLaunch == behavior || !Enum.IsDefined(behavior))
        {
            return;
        }

        this.AfterLaunch = behavior;
        this.NotifyChanged();
        await settings.SaveAsync(new LauncherSettings(behavior), cancellationToken);
    }

    public void DismissLauncherBanner()
    {
        this.LauncherBannerDismissed = true;
        this.NotifyChanged();
    }

    public void OpenGameDirectory() => window.OpenFolder(gameDirectory);

    public void MinimizeWindow() => window.Minimize();

    public void CloseWindow() => window.Close();

    public void Dispose()
    {
        this.password = string.Empty;
        this.apiClient?.Dispose();
    }

    private void ApplyAfterLaunch(Task? exited)
    {
        switch (this.AfterLaunch)
        {
            case AfterLaunchBehavior.Close:
                window.Close();
                return;
            case AfterLaunchBehavior.Minimize:
                window.Minimize();
                break;
        }

        _ = this.WatchGameExitAsync(exited);
    }

    private async Task WatchGameExitAsync(Task? exited)
    {
        try
        {
            if (exited is not null)
            {
                await exited;
            }
        }
        catch
        {
            // The game's own failure is not the launcher's; the button simply becomes available again.
        }

        this.Run = GameRunState.Idle;
        if (this.AfterLaunch == AfterLaunchBehavior.Minimize)
        {
            window.Restore();
        }

        this.NotifyChanged();
    }

    private async Task CheckUpdatesAsync(CancellationToken cancellationToken)
    {
        try
        {
            this.Updates = await updates.CheckAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.Write("update_check_failed");
            this.Updates = UpdateSnapshot.NotConfigured;
        }

        this.NotifyChanged();
    }

    private async Task CheckServerAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref this.serverCheck, 1, 0) != 0)
        {
            return;
        }

        this.Server = ServerState.Checking;
        this.ServerMessage = null;
        this.NotifyChanged();
        try
        {
            LauncherConfiguration current;
            try
            {
                current = configuration.Read();
            }
            catch (LauncherConfigurationException exception)
            {
                log.Write("launcher_configuration_invalid");
                this.SetServer(ServerState.ConfigError, exception.Message);
                return;
            }

            this.apiClient?.Dispose();
            this.apiClient = clients.Create(current.BaseUrl);
            var bootstrap = await this.apiClient.GetBootstrapAsync(cancellationToken);
            if (!bootstrap.Succeeded)
            {
                log.Write("api_operation_rejected");
                this.SetServer(ServerState.Unavailable, bootstrap.Message ?? "无法连接服务器，请重试。");
                return;
            }

            if (!string.Equals(bootstrap.Value!.ApiVersion, "1", StringComparison.Ordinal))
            {
                this.SetServer(ServerState.Unavailable, "服务器版本与此启动器不兼容。");
                return;
            }

            if (!string.Equals(bootstrap.Value.Status, "ready", StringComparison.Ordinal))
            {
                this.SetServer(ServerState.Unavailable, "服务暂不可用，请稍后重试。");
                return;
            }

            this.RegistrationEnabled = bootstrap.Value.RegistrationEnabled;
            log.Write("bootstrap_ready");
            this.SetServer(ServerState.Ready, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.SetServer(ServerState.Unavailable, "服务检查已取消，可以重试。");
        }
        catch
        {
            log.Write("bootstrap_failed");
            this.SetServer(ServerState.Unavailable, "无法检查服务器，请重试。");
        }
        finally
        {
            Volatile.Write(ref this.serverCheck, 0);
        }
    }

    private PrimaryAction ComputePrimary()
    {
        var content = this.Updates.Content;
        switch (content.Kind)
        {
            case ContentUpdateKind.Checking:
                return new(PrimaryActionKind.None, "检查中…", false, false);
            case ContentUpdateKind.UpdateAvailable:
                return new(PrimaryActionKind.Update, "更新", true, true);
            case ContentUpdateKind.Downloading:
                return new(PrimaryActionKind.PauseDownload, "暂停", true, true);
            case ContentUpdateKind.Applying:
                return new(PrimaryActionKind.None, "安装中…", false, false);
        }

        if (this.Run == GameRunState.Starting)
        {
            return new(PrimaryActionKind.StartGame, "启动中…", false, false);
        }

        if (this.Run == GameRunState.Running)
        {
            return new(PrimaryActionKind.StartGame, "游戏运行中", false, false);
        }

        var hint = this.Server switch
        {
            ServerState.Checking => "正在连接服务器",
            ServerState.Unavailable => "服务器暂不可用",
            ServerState.ConfigError => "启动器配置有误",
            _ => this.IsSignedIn ? null : "请先在右侧登录",
        };
        return new(PrimaryActionKind.StartGame, "开始游戏", hint is null, false, hint);
    }

    private static bool IsCredentialRejection<T>(LauncherApiResult<T> result) =>
        result.FieldErrors is { Count: > 0 }
        || result.ErrorCode is "invalid_credentials" or "invalid_request";

    private void ApplyAccountError<T>(LauncherApiResult<T> result)
    {
        if (result.FieldErrors is { Count: > 0 })
        {
            this.FieldErrors = result.FieldErrors.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
            this.AccountError = null;
        }
        else
        {
            this.AccountError = result.Message ?? GenericFailure;
        }
    }

    private void SetServer(ServerState state, string? message)
    {
        this.Server = state;
        this.ServerMessage = message;
        this.NotifyChanged();
    }

    private void ClearAccountMessages()
    {
        this.AccountNotice = null;
        this.AccountError = null;
        this.FieldErrors = [];
    }

    private bool TryBeginAccountOperation()
    {
        var acquired = Interlocked.CompareExchange(ref this.accountOperation, 1, 0) == 0;
        if (acquired)
        {
            this.NotifyChanged();
        }

        return acquired;
    }

    private void EndAccountOperation()
    {
        Volatile.Write(ref this.accountOperation, 0);
        this.NotifyChanged();
    }

    private void NotifyChanged() => this.Changed?.Invoke();
}
