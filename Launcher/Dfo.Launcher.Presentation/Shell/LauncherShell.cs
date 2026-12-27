using System.IO;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Shell;

/// <summary>服务器状态，来自网关 <c>status</c>（设计稿第 4.2、9 节）。</summary>
public enum ServerState
{
    Checking,
    Ready,

    /// <summary><c>maintenance</c>：不能登录，仍可检查和下载内容更新。</summary>
    Maintenance,

    /// <summary><c>unavailable</c> + <c>server</c>。</summary>
    Unavailable,

    /// <summary><c>unavailable</c> + <c>pvf</c>。</summary>
    PvfMismatch,

    /// <summary>网关不可达或响应无法识别。</summary>
    Unreachable,

    /// <summary><c>Launcher.ini</c> 无效。</summary>
    ConfigError,
}

public enum AccountForm
{
    Login,
    Register,
    ChangePassword,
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
    ResumeDownload,
    Repair,
    None,
}

/// <summary>启动器主动弹出的内容提示（每次运行中，同一个提示被关掉或接受后不再弹出）。</summary>
public enum ContentPromptKind
{
    /// <summary>没有可用的版本信息：是否重建。</summary>
    Rebuild,

    /// <summary>当前目录不是游戏客户端。</summary>
    NotGameDirectory,

    /// <summary>版本更新或修复要下载的量超过上限：不下载，让玩家从网盘下载完整客户端。</summary>
    DownloadTooLarge,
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
/// <para>Signing in is local: the account card only keeps the credentials. The gateway login runs when the player
/// presses "开始游戏", because a ticket is valid for 180 seconds and can be redeemed once
/// (Document/LauncherV2-Design.md, prototype "就绪 · 已登录").</para>
/// <para>开始游戏同时要求：内容已是最新（<see cref="ContentStatus.CanStartGame"/>）、服务器 ready、已登录、
/// 自更新已检查且没有阻塞（<see cref="LauncherSelfUpdateSnapshot.BlocksLogin"/>）、游戏未在运行。
/// 自更新阻塞时也不能登录、注册，不能开始内容更新或修复。</para>
/// <para>内容更新与自更新的 <c>Changed</c> 在它们的内部锁内同步触发：这里只记下快照，再把 <see cref="Changed"/> 投递到线程池，
/// 由组件经 <c>InvokeAsync</c> 转到界面线程。</para>
/// </remarks>
public sealed class LauncherShell : IDisposable
{
    /// <summary>除启动、重试之外，每隔这么久自动刷新一次服务器状态。</summary>
    public static readonly TimeSpan StatusRefreshInterval = TimeSpan.FromSeconds(60);

    public const string MaintenanceText = "服务器维护中";
    public const string UnavailableText = "服务器暂不可用";
    public const string PvfMismatchText = "服务器数据与客户端版本不一致，暂时无法登录";

    private const string GenericFailure = "操作失败，请重试。";
    private const string UnreachableFallback = "无法连接服务器，请重试。";

    private readonly string gameDirectory;
    private readonly ILauncherConfigurationSource configuration;
    private readonly ILauncherGateway gateway;
    private readonly IContentUpdates contentUpdates;
    private readonly ISelfUpdates selfUpdates;
    private readonly ILauncherPreferencesStore preferences;
    private readonly ILauncherSettingsStore settings;
    private readonly IGameLauncher gameLauncher;
    private readonly ILauncherWindow window;
    private readonly ILauncherEventLog log;
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource lifetime = new();

    private volatile ContentStatus content;

    /// <summary>本次运行中已接受或关掉的内容提示（只在界面线程读写）。</summary>
    private readonly HashSet<ContentPromptKind> answeredPrompts = [];
    private volatile LauncherSelfUpdateSnapshot selfUpdate;
    private volatile ServerInfo? serverInfo;
    private ITimer? refreshTimer;
    private string password = string.Empty;
    private int accountOperation;
    private int serverCheck;
    private int refreshing;
    private int initialized;
    private int startupConfirmed;
    private int disposed;

    public LauncherShell(
        string gameDirectory,
        ILauncherConfigurationSource configuration,
        ILauncherGateway gateway,
        IContentUpdates contentUpdates,
        ISelfUpdates selfUpdates,
        ILauncherPreferencesStore preferences,
        ILauncherSettingsStore settings,
        IGameLauncher gameLauncher,
        ILauncherWindow window,
        ILauncherEventLog log,
        TimeProvider? clock = null)
    {
        this.gameDirectory = gameDirectory;
        this.configuration = configuration;
        this.gateway = gateway;
        this.contentUpdates = contentUpdates;
        this.selfUpdates = selfUpdates;
        this.preferences = preferences;
        this.settings = settings;
        this.gameLauncher = gameLauncher;
        this.window = window;
        this.log = log;
        this.clock = clock ?? TimeProvider.System;
        this.content = contentUpdates.Current;
        this.selfUpdate = selfUpdates.Current;
        this.contentUpdates.Changed += this.OnContentChanged;
        this.selfUpdates.Changed += this.OnSelfUpdateChanged;
    }

    public event Action? Changed;

    public string GameDirectory => this.gameDirectory;

    public ServerState Server { get; private set; } = ServerState.Checking;

    /// <summary>提示文字：维护、不可用、PVF 不一致时为固定文字，网关不可达时为网关客户端的消息，配置无效时为配置错误。</summary>
    public string? ServerMessage { get; private set; }

    /// <summary>顶栏状态胶囊的文字。</summary>
    public string ServerLabel => this.Server switch
    {
        ServerState.Ready => "服务器正常",
        ServerState.Maintenance => "维护中",
        ServerState.Unavailable or ServerState.PvfMismatch => "服务器不可用",
        ServerState.Unreachable => "无法连接",
        ServerState.ConfigError => "配置错误",
        _ => "正在连接服务器…",
    };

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

    public ContentStatus Content => this.content;

    public LauncherSelfUpdateSnapshot SelfUpdate => this.selfUpdate;

    /// <summary>自更新一律强制：已知有新版本、还没切换过去（含准备失败）时为 true。</summary>
    public bool SelfUpdateBlocks => this.selfUpdate.BlocksLogin;

    /// <summary>
    /// 自更新检查已成功且没有新版本（<see cref="LauncherSelfUpdateState.UpToDate"/>），或不适用（开发运行、预览）。
    /// 只有这两种状态能开始游戏；检查失败（网关错误、配置无效、未配置信任根）同样不能，需要重试。
    /// </summary>
    public bool SelfUpdateAllowsStart => this.selfUpdate.State is LauncherSelfUpdateState.UpToDate or LauncherSelfUpdateState.NotApplicable;

    /// <summary>自更新检查失败（不阻塞登录，但不能开始游戏），界面给出重试。</summary>
    public bool SelfUpdateCheckFailed => this.selfUpdate.State is LauncherSelfUpdateState.GatewayError
        or LauncherSelfUpdateState.InvalidManifest
        or LauncherSelfUpdateState.TrustNotConfigured;

    /// <summary>"立即重启"没能启动引导器。</summary>
    public bool SelfUpdateRestartFailed { get; private set; }

    public AfterLaunchBehavior AfterLaunch { get; private set; } = LauncherSettings.Default.AfterLaunch;

    /// <summary>下载限速，字节/秒，0 表示不限。</summary>
    public long DownloadRateLimit { get; private set; }

    public bool CanSignIn => !this.IsAccountBusy && !this.SelfUpdateBlocks;

    public bool CanChangePassword => this.Server == ServerState.Ready && this.Run == GameRunState.Idle && this.CanSignIn;

    public bool CanRegister =>
        this.Server == ServerState.Ready && this.RegistrationEnabled && !this.IsAccountBusy && !this.SelfUpdateBlocks;

    public bool CanSwitchAccount => this.IsSignedIn && this.Form == AccountForm.Login && this.Run == GameRunState.Idle;

    /// <summary>"检查并修复"：内容空闲、自更新不阻塞、游戏没在运行、目录是游戏客户端。维护中也可以。</summary>
    public bool CanRepair => !this.content.IsBusy && !this.SelfUpdateBlocks && this.Run == GameRunState.Idle
        && this.content.State != ContentUpdaterState.NotGameDirectory;

    /// <summary>
    /// 当前要弹出的内容提示；没有时为 null。自更新阻塞时不弹（横幅优先）。
    /// 同一种提示在一次运行中只弹一次：接受或关掉后，状态再回到同样的情况也不再打扰，主按钮与进度区仍会提示。
    /// 下载量超过上限的提示例外：玩家每次主动发起修复都会再提示一次。
    /// </summary>
    public ContentPromptKind? Prompt
    {
        get
        {
            if (this.SelfUpdateBlocks)
            {
                return null;
            }

            ContentPromptKind? kind = this.content switch
            {
                { State: ContentUpdaterState.NeedsRepair } => ContentPromptKind.Rebuild,
                { State: ContentUpdaterState.NotGameDirectory } => ContentPromptKind.NotGameDirectory,
                { State: ContentUpdaterState.DownloadTooLarge } => ContentPromptKind.DownloadTooLarge,
                _ => null,
            };
            return kind is { } value && !this.answeredPrompts.Contains(value) ? kind : null;
        }
    }

    /// <summary>提示上的主按钮：重建 → 开始重建；其余（下载量超过上限、不是游戏目录）→ 只关闭。</summary>
    public Task AcceptPromptAsync()
    {
        var prompt = this.Prompt;
        if (prompt is null)
        {
            return Task.CompletedTask;
        }

        this.answeredPrompts.Add(prompt.Value);
        this.NotifyChanged();
        return prompt switch
        {
            ContentPromptKind.Rebuild => this.RepairAsync(),
            _ => Task.CompletedTask,
        };
    }

    /// <summary>提示上的"稍后 / 取消 / 知道了"。</summary>
    public void DismissPrompt()
    {
        if (this.Prompt is { } prompt)
        {
            this.answeredPrompts.Add(prompt);
            this.NotifyChanged();
        }
    }

    public PrimaryAction Primary => this.ComputePrimary();

    /// <summary>
    /// 启动顺序：读取设置 → 读 <c>Launcher.ini</c> 并做本地自检，通过就确认启动（不依赖网关）→ 检查自更新（需要就立即开始准备）
    /// → 同时检查服务器状态与内容更新 → 开始每 60 秒自动刷新。
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref this.initialized, 1) != 0)
        {
            return;
        }

        var saved = await this.preferences.LoadAsync(cancellationToken);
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

        var loaded = await this.settings.LoadAsync(cancellationToken);
        this.AfterLaunch = loaded.AfterLaunch;
        this.DownloadRateLimit = LauncherSettings.IsValidDownloadRateLimit(loaded.DownloadRateLimit) ? loaded.DownloadRateLimit : 0;
        this.contentUpdates.SetRateLimit(this.DownloadRateLimit);
        this.SetServer(ServerState.Checking, null);

        if (this.ReadConfiguration())
        {
            this.TryConfirmStartup();
            await this.CheckSelfUpdateAsync();
            await Task.WhenAll(this.CheckStatusAsync(showChecking: false), this.RunContentAsync(ContentOperation.Check));
        }

        if (Volatile.Read(ref this.disposed) == 0)
        {
            this.refreshTimer = this.clock.CreateTimer(
                static state => ((LauncherShell)state!).OnRefreshTimer(),
                this,
                StatusRefreshInterval,
                StatusRefreshInterval);
        }
    }

    /// <summary>"重试"：重新读配置、检查服务器状态，并补做之前没成功的自更新检查与内容检查。</summary>
    public Task RetryAsync(CancellationToken cancellationToken = default) => this.RefreshAsync(manual: true);

    /// <summary>Keeps the credentials for the next game start; no network call.</summary>
    public void SignIn(string loginId, string enteredPassword, bool remember)
    {
        if (!this.CanSignIn || this.IsSignedIn)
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
            await this.preferences.SaveAsync(new LauncherPreferences(this.LoginId, null, true), cancellationToken);
        }

        this.NotifyChanged();
    }

    public void ShowPasswordChange(string loginId)
    {
        if (!this.CanChangePassword)
        {
            return;
        }

        if (!this.IsSignedIn)
        {
            this.LoginId = loginId.Trim();
        }

        this.Form = AccountForm.ChangePassword;
        this.ClearAccountMessages();
        this.NotifyChanged();
    }

    public async Task ChangePasswordAsync(
        string loginId,
        string oldPassword,
        string newPassword,
        string confirmation,
        CancellationToken cancellationToken = default)
    {
        if (this.Form != AccountForm.ChangePassword || !this.CanChangePassword)
        {
            return;
        }

        this.ClearAccountMessages();
        if (!string.Equals(newPassword, confirmation, StringComparison.Ordinal))
        {
            this.FieldErrors = ["两次输入的新密码不一致。"];
            this.NotifyChanged();
            return;
        }

        if (!this.TryBeginAccountOperation())
        {
            return;
        }

        try
        {
            var request = new PasswordChangeRequest(this.IsSignedIn ? this.LoginId : loginId.Trim(), oldPassword, newPassword);
            var result = await this.gateway.ChangePasswordAsync(request, cancellationToken);
            if (!result.Succeeded)
            {
                this.AccountError = this.ApplyRejection(result.ErrorCode) ?? result.ErrorCode switch
                {
                    "invalid_credentials" => "账号或旧密码错误。",
                    "unauthorized" or "too_many_requests" => "服务器认证失败，请联系管理员。",
                    "service_unavailable" => "服务器暂不可用。",
                    "invalid_request" when result.FieldErrors?.ContainsKey("newPassword") == true => "新密码须为 8–128 个字符，不能含 NUL。",
                    _ => null,
                };
                if (this.AccountError is null)
                {
                    this.ApplyAccountError(result);
                }

                return;
            }

            this.password = string.Empty;
            this.LoginId = request.LoginId;
            this.IsSignedIn = false;
            this.Form = AccountForm.Login;
            this.LaunchError = null;
            this.AccountNotice = "密码已修改，请用新密码登录。";
            // Gate 已提交，不能因本地保存失败而提示玩家重试改密。
            try
            {
                var saved = await this.preferences.LoadAsync(CancellationToken.None, ignoreReadErrors: false);
                this.Remember = saved.Remember && saved.LoginId == request.LoginId;
                if (this.Remember && saved.Password is not null)
                {
                    await this.preferences.SaveAsync(saved with { Password = null }, CancellationToken.None);
                }
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                this.AccountError = "本地旧密码清除失败，请检查文件权限。";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.AccountError = "操作已取消。";
        }
        catch
        {
            this.log.Write("launcher_operation_failed");
            this.AccountError = GenericFailure;
        }
        finally
        {
            this.EndAccountOperation();
        }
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
        if (this.Form != AccountForm.Register || !this.CanRegister)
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
            var result = await this.gateway.RegisterAsync(loginId, enteredPassword, cancellationToken);
            if (!result.Succeeded)
            {
                this.log.Write("api_operation_rejected");
                if (this.ApplyRejection(result.ErrorCode) is { } rejection)
                {
                    this.AccountError = rejection;
                }
                else
                {
                    this.ApplyAccountError(result);
                }

                return;
            }

            this.log.Write("registration_succeeded");
            this.LoginId = result.Value!.LoginId;
            this.Form = AccountForm.Login;
            this.AccountNotice = "账号注册成功，请登录。";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.AccountError = "操作已取消，可以重试。";
        }
        catch
        {
            this.log.Write("launcher_operation_failed");
            this.AccountError = GenericFailure;
        }
        finally
        {
            this.EndAccountOperation();
        }
    }

    /// <summary>
    /// Logs in through the gateway, saves the remembered credentials, starts DNF.exe the way <c>status.server.launch</c>
    /// says and applies the after-launch setting. An unknown launch value is reported before logging in.
    /// </summary>
    public async Task StartGameAsync(CancellationToken cancellationToken = default)
    {
        if (this.Primary is not { Kind: PrimaryActionKind.StartGame, Enabled: true }
            || this.serverInfo is not { } server
            || !this.TryBeginAccountOperation())
        {
            return;
        }

        Task? exited = null;
        try
        {
            this.LaunchError = null;
            if (!GameLaunchKinds.IsSupported(server.Launch))
            {
                this.log.Write("game_launch_unsupported");
                this.LaunchError = GameLauncher.UnsupportedLaunchMessage;
                return;
            }

            this.Run = GameRunState.Starting;
            this.NotifyChanged();

            // 启动器可能已经开了很久：登录前重查自更新与内容，有新版本就不登录，界面切到强制更新横幅或"更新"按钮。
            if (!await this.RecheckBeforeStartAsync())
            {
                this.log.Write("start_blocked_by_update");
                this.Run = GameRunState.Idle;
                return;
            }

            var login = await this.gateway.LoginAsync(this.LoginId, this.password, cancellationToken);
            if (!login.Succeeded)
            {
                this.log.Write("api_operation_rejected");
                this.Run = GameRunState.Idle;
                if (this.ApplyRejection(login.ErrorCode) is { } rejection)
                {
                    this.LaunchError = rejection;
                }
                else if (IsCredentialRejection(login))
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

            await this.preferences.SaveAsync(
                this.Remember
                    ? new LauncherPreferences(this.LoginId, this.password, true)
                    : LauncherPreferences.Empty,
                cancellationToken);

            // 登录期间可能有刷新改变了状态（例如查到新的启动器版本）：启动前再判断一次。
            if (!this.UpdatesAllowStart())
            {
                this.log.Write("start_blocked_by_update");
                this.Run = GameRunState.Idle;
                return;
            }

            var launched = this.gameLauncher.Launch(server.Launch, login.Value!);
            if (!launched.Succeeded)
            {
                this.Run = GameRunState.Idle;
                this.LaunchError = launched.Message ?? "无法启动游戏。";
                return;
            }

            this.log.Write("login_and_launch_succeeded");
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
            this.log.Write("launcher_operation_failed");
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

    /// <summary>主按钮"更新"与"继续"。维护中也可以。</summary>
    public Task UpdateContentAsync()
    {
        var current = this.content;
        var resumable = current.State is ContentUpdaterState.UpdateAvailable or ContentUpdaterState.Paused
            || current is { State: ContentUpdaterState.Failed, CanRetry: true };
        return resumable && !this.SelfUpdateBlocks && this.Run == GameRunState.Idle
            ? this.RunContentAsync(ContentOperation.Update)
            : Task.CompletedTask;
    }

    /// <summary>主按钮"暂停"。</summary>
    public void PauseDownload()
    {
        if (this.content.State == ContentUpdaterState.Downloading)
        {
            this.contentUpdates.Pause();
        }
    }

    /// <summary>齿轮菜单、设置页与主按钮的"检查并修复"（没有版本信息时主按钮是"重建版本信息"）。</summary>
    public Task RepairAsync()
    {
        if (!this.CanRepair)
        {
            return Task.CompletedTask;
        }

        // 玩家主动发起的修复：扫描后下载量超过上限时要再提示一次。
        this.answeredPrompts.Remove(ContentPromptKind.DownloadTooLarge);
        return this.RunContentAsync(ContentOperation.Repair);
    }

    /// <summary>进度区内容错误旁的"重试"：可直接重试的失败继续更新，其余重新检查。</summary>
    public Task RetryContentAsync()
    {
        var current = this.content;
        if (current.IsBusy)
        {
            return Task.CompletedTask;
        }

        return current is { State: ContentUpdaterState.Failed, CanRetry: true }
            ? this.UpdateContentAsync()
            : this.RunContentAsync(ContentOperation.Check);
    }

    /// <summary>横幅上准备失败后的"重试"。</summary>
    public Task RetrySelfUpdateAsync() =>
        this.selfUpdate.State == LauncherSelfUpdateState.Failed ? this.PrepareSelfUpdateAsync() : Task.CompletedTask;

    /// <summary>横幅"立即重启"：启动引导器后关闭启动器；没能启动时提示手动重新打开。</summary>
    public void RestartLauncher()
    {
        if (this.selfUpdate.State != LauncherSelfUpdateState.ReadyToRestart)
        {
            return;
        }

        bool restarted;
        try
        {
            restarted = this.selfUpdates.RestartIntoBootstrapper();
        }
        catch (InvalidOperationException)
        {
            restarted = false;
        }

        if (restarted)
        {
            this.log.Write("launcher_restart_started");
            this.window.Close();
            return;
        }

        this.log.Write("launcher_restart_failed");
        this.SelfUpdateRestartFailed = true;
        this.NotifyChanged();
    }

    public async Task SetAfterLaunchAsync(AfterLaunchBehavior behavior, CancellationToken cancellationToken = default)
    {
        if (this.AfterLaunch == behavior || !Enum.IsDefined(behavior))
        {
            return;
        }

        this.AfterLaunch = behavior;
        this.NotifyChanged();
        await this.settings.SaveAsync(new LauncherSettings(behavior, this.DownloadRateLimit), cancellationToken);
    }

    /// <summary>设置页"下载限速"：立即生效（下载中也是），并保存。</summary>
    public async Task SetDownloadRateLimitAsync(long bytesPerSecond, CancellationToken cancellationToken = default)
    {
        if (this.DownloadRateLimit == bytesPerSecond || !LauncherSettings.IsValidDownloadRateLimit(bytesPerSecond))
        {
            return;
        }

        this.DownloadRateLimit = bytesPerSecond;
        this.contentUpdates.SetRateLimit(bytesPerSecond);
        this.NotifyChanged();
        await this.settings.SaveAsync(new LauncherSettings(this.AfterLaunch, bytesPerSecond), cancellationToken);
    }

    public void OpenGameDirectory() => this.window.OpenFolder(this.gameDirectory);

    public void MinimizeWindow() => this.window.Minimize();

    public void CloseWindow() => this.window.Close();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        this.password = string.Empty;
        this.refreshTimer?.Dispose();
        this.contentUpdates.Changed -= this.OnContentChanged;
        this.selfUpdates.Changed -= this.OnSelfUpdateChanged;
        this.lifetime.Cancel();
        this.lifetime.Dispose();
    }

    private enum ContentOperation
    {
        Check,
        Update,
        Repair,
    }

    private CancellationToken Lifetime
    {
        get
        {
            try
            {
                return this.lifetime.Token;
            }
            catch (ObjectDisposedException)
            {
                return new CancellationToken(canceled: true);
            }
        }
    }

    private void OnRefreshTimer() => _ = this.RefreshAsync(manual: false);

    /// <summary>
    /// 重新读配置并检查状态。手动重试时胶囊先回到"正在连接"；自动刷新不闪烁，只在结果出来后更新。
    /// 之后补做失败过的检查：自更新检查失败（网关错误）就再查一次，这样离线启动后恢复联网也躲不过强制更新；
    /// 内容检查没成功（未检查、网关错误、没有有效版本、版本文件无效）就再查一次。
    /// </summary>
    private async Task RefreshAsync(bool manual)
    {
        if (Volatile.Read(ref this.disposed) != 0 || Interlocked.CompareExchange(ref this.refreshing, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (manual)
            {
                this.SetServer(ServerState.Checking, null);
            }

            if (!this.ReadConfiguration())
            {
                return;
            }

            this.TryConfirmStartup();
            var wasReady = this.Server == ServerState.Ready;
            await this.CheckStatusAsync(showChecking: false);
            if (this.Server == ServerState.Unreachable)
            {
                return;
            }

            // 自更新：已是最新也要重查（一次请求），启动器开着时发布的新版本同样强制更新；检查失败的也重查。
            if (this.selfUpdate.State is LauncherSelfUpdateState.Idle
                or LauncherSelfUpdateState.UpToDate
                or LauncherSelfUpdateState.GatewayError
                or LauncherSelfUpdateState.InvalidManifest
                or LauncherSelfUpdateState.TrustNotConfigured)
            {
                await this.CheckSelfUpdateAsync();
            }

            // 内容：没检查成功的重查；服务器从非 ready 变成 ready 时（例如维护结束，期间可能发布了新内容），已是最新的也重查。
            var current = this.content.State;
            if (current is ContentUpdaterState.Idle
                or ContentUpdaterState.GatewayError
                or ContentUpdaterState.NoRemoteVersion
                or ContentUpdaterState.InvalidManifest
                or ContentUpdaterState.TrustNotConfigured
                || (current == ContentUpdaterState.UpToDate && !wasReady && this.Server == ServerState.Ready))
            {
                await this.RunContentAsync(ContentOperation.Check);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            this.log.Write("refresh_failed");
        }
        catch (OperationCanceledException)
        {
            // The shell is being disposed.
        }
        finally
        {
            Volatile.Write(ref this.refreshing, 0);
        }
    }

    /// <summary>读 <c>Launcher.ini</c> 并把网关指向其 <c>BaseUrl</c>；无效时进入配置错误。</summary>
    private bool ReadConfiguration()
    {
        LauncherConfiguration current;
        try
        {
            current = this.configuration.Read();
        }
        catch (LauncherConfigurationException exception)
        {
            this.log.Write("launcher_configuration_invalid");
            this.serverInfo = null;
            this.RegistrationEnabled = false;
            this.SetServer(ServerState.ConfigError, exception.Message);
            return false;
        }

        this.gateway.Configure(current.BaseUrl);
        return true;
    }

    /// <summary>
    /// 本地自检（游戏目录可读、<c>Launcher.ini</c> 能解析）通过后确认启动，只做一次。不依赖网关：
    /// 离线时也要确认，否则好版本会被引导器误判为启动失败并回退。
    /// </summary>
    private void TryConfirmStartup()
    {
        if (Volatile.Read(ref this.startupConfirmed) != 0 || !IsReadableDirectory(this.gameDirectory))
        {
            return;
        }

        if (Interlocked.Exchange(ref this.startupConfirmed, 1) != 0)
        {
            return;
        }

        try
        {
            var confirmation = this.selfUpdates.ConfirmStartup();
            this.log.Write(confirmation.Status == LauncherStartupConfirmStatus.Confirmed ? "launcher_startup_confirmed" : "launcher_startup_not_confirmed");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            this.log.Write("launcher_startup_confirm_failed");
        }
    }

    private static bool IsReadableDirectory(string path)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            _ = entries.MoveNext();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private async Task CheckStatusAsync(bool showChecking)
    {
        if (Interlocked.CompareExchange(ref this.serverCheck, 1, 0) != 0)
        {
            return;
        }

        if (showChecking)
        {
            this.SetServer(ServerState.Checking, null);
        }

        try
        {
            var status = await this.gateway.GetStatusAsync(this.Lifetime);
            this.ApplyStatus(status);
        }
        catch (OperationCanceledException) when (this.Lifetime.IsCancellationRequested)
        {
        }
        catch
        {
            this.log.Write("status_check_failed");
            this.serverInfo = null;
            this.SetServer(ServerState.Unreachable, UnreachableFallback);
        }
        finally
        {
            Volatile.Write(ref this.serverCheck, 0);
        }
    }

    private void ApplyStatus(GatewayResult<GatewayStatus> result)
    {
        if (!result.Succeeded)
        {
            this.log.Write("status_unreachable");
            this.serverInfo = null;
            this.RegistrationEnabled = false;
            this.SetServer(ServerState.Unreachable, result.Message ?? UnreachableFallback);
            return;
        }

        var status = result.Value!;
        switch (status.Status)
        {
            case GatewayStates.Ready when status.Server is { } server:
                this.serverInfo = server;
                this.RegistrationEnabled = server.Registration;
                this.SetServer(ServerState.Ready, null);
                break;
            case GatewayStates.Maintenance:
                this.SetUnavailable(ServerState.Maintenance, MaintenanceText);
                break;
            case GatewayStates.Unavailable when status.Reason == UnavailableReasons.Pvf:
                this.SetUnavailable(ServerState.PvfMismatch, PvfMismatchText);
                break;
            default:
                this.SetUnavailable(ServerState.Unavailable, UnavailableText);
                break;
        }
    }

    /// <summary>登录、注册被网关以 503 拒绝时，按错误码更新服务器状态并返回提示文字；不是这三种错误码时返回 null。</summary>
    private string? ApplyRejection(string? errorCode)
    {
        switch (errorCode)
        {
            case ApiErrorCodes.Maintenance:
                this.SetUnavailable(ServerState.Maintenance, MaintenanceText);
                return MaintenanceText;
            case ApiErrorCodes.PvfMismatch:
                this.SetUnavailable(ServerState.PvfMismatch, PvfMismatchText);
                return PvfMismatchText;
            case ApiErrorCodes.ServerUnavailable:
                this.SetUnavailable(ServerState.Unavailable, UnavailableText);
                return UnavailableText;
            default:
                return null;
        }
    }

    private void SetUnavailable(ServerState state, string message)
    {
        this.serverInfo = null;
        this.RegistrationEnabled = false;
        this.SetServer(state, message);
    }

    private async Task CheckSelfUpdateAsync()
    {
        LauncherSelfUpdateSnapshot result;
        try
        {
            result = await this.selfUpdates.CheckAsync(this.Lifetime);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        catch (OperationCanceledException) when (this.Lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 检查阶段的失败不阻塞（没有已知的新版本），下次刷新或重试会再查。
            this.log.Write("launcher_update_check_failed");
            result = this.selfUpdate with
            {
                State = LauncherSelfUpdateState.GatewayError,
                Message = LauncherSelfUpdateErrors.UnexpectedErrorMessage,
            };
        }

        this.SetSelfUpdate(result);
        if (result.State == LauncherSelfUpdateState.UpdateRequired)
        {
            this.PauseDownload();
            _ = this.PrepareSelfUpdateAsync();
        }
    }

    private async Task PrepareSelfUpdateAsync()
    {
        try
        {
            this.SetSelfUpdate(await this.selfUpdates.PrepareAsync(this.Lifetime));
        }
        catch (InvalidOperationException)
        {
            // 已在准备或没有待准备的版本。
        }
        catch (OperationCanceledException) when (this.Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            this.log.Write("launcher_update_prepare_failed");
            this.SetSelfUpdate(this.selfUpdate with
            {
                State = LauncherSelfUpdateState.Failed,
                ErrorCode = LauncherSelfUpdateErrors.UnexpectedError,
                Message = LauncherSelfUpdateErrors.UnexpectedErrorMessage,
            });
        }
    }

    /// <summary>
    /// 执行内容操作。<see cref="ContentUpdater"/> 已把失败（含读 <c>installed.json</c> 时的 IO 异常）表示为状态；
    /// 这里再兜一层：忙时的调用忽略，其余意外异常显示为可重试的错误，不让启动器崩溃。
    /// </summary>
    private async Task RunContentAsync(ContentOperation operation)
    {
        try
        {
            var token = this.Lifetime;
            var result = operation switch
            {
                ContentOperation.Update => await this.contentUpdates.UpdateAsync(token),
                ContentOperation.Repair => await this.contentUpdates.RepairAsync(token),
                _ => await this.contentUpdates.CheckAsync(token),
            };
            this.SetContent(result);
        }
        catch (InvalidOperationException)
        {
            // 正在执行其他内容操作，或状态已变（例如计划已被丢弃）。
        }
        catch (OperationCanceledException) when (this.Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            this.log.Write("content_update_failed");
            this.SetContent(new ContentStatus(
                ContentUpdaterState.Failed,
                this.content.InstalledVersion,
                this.content.TargetVersion,
                ErrorCode: ContentUpdaterErrors.UnexpectedError,
                Message: "更新出错，请重试。"));
        }
    }

    private bool UpdatesAllowStart() => this.SelfUpdateAllowsStart && this.content.CanStartGame;

    /// <summary>
    /// 开始游戏前依次重查自更新与内容；需要自更新时照常开始准备（横幅出现）。另一个检查（定时刷新）正在进行时等它结束，
    /// 以它的结果为准。返回能否继续登录。
    /// </summary>
    private async Task<bool> RecheckBeforeStartAsync()
    {
        if (this.selfUpdate.State != LauncherSelfUpdateState.NotApplicable)
        {
            await this.CheckSelfUpdateAsync();
            await this.WaitWhileAsync(() => this.selfUpdate.State == LauncherSelfUpdateState.Checking);
        }

        if (!this.SelfUpdateAllowsStart)
        {
            return false;
        }

        await this.RunContentAsync(ContentOperation.Check);
        await this.WaitWhileAsync(() => this.content.State == ContentUpdaterState.Checking);
        return this.UpdatesAllowStart();
    }

    private async Task WaitWhileAsync(Func<bool> condition)
    {
        var deadline = this.clock.GetTimestamp();
        while (condition() && this.clock.GetElapsedTime(deadline) < TimeSpan.FromSeconds(30) && !this.Lifetime.IsCancellationRequested)
        {
            await Task.Delay(50);
        }
    }

    private PrimaryAction ComputePrimary()
    {
        var current = this.content;
        var blocked = this.SelfUpdateBlocks;
        var idle = this.Run == GameRunState.Idle;
        switch (current.State)
        {
            case ContentUpdaterState.Idle when this.Server != ServerState.ConfigError:
            case ContentUpdaterState.Checking:
            case ContentUpdaterState.Scanning:
                return new(PrimaryActionKind.None, "检查中…", false, false);
            case ContentUpdaterState.UpdateAvailable:
                return new(PrimaryActionKind.Update, "更新", !blocked && idle, true);
            case ContentUpdaterState.Downloading:
                return new(PrimaryActionKind.PauseDownload, "暂停", true, true);
            case ContentUpdaterState.Paused:
                return new(PrimaryActionKind.ResumeDownload, "继续", !blocked && idle, true);
            case ContentUpdaterState.Applying:
                return new(PrimaryActionKind.None, "安装中…", false, false);
            case ContentUpdaterState.NeedsRepair:
                return new(PrimaryActionKind.Repair, "重建版本信息", !blocked && idle, true);
            case ContentUpdaterState.NotGameDirectory:
            case ContentUpdaterState.DownloadTooLarge:
                return new(PrimaryActionKind.None, "无法开始游戏", false, false);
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
            ServerState.Maintenance => MaintenanceText,
            ServerState.Unavailable => UnavailableText,
            ServerState.PvfMismatch => PvfMismatchText,
            ServerState.Unreachable => "无法连接服务器",
            ServerState.ConfigError => "启动器配置有误",
            // 自更新阻塞时登录表单不可用，不提示去登录；横幅已说明。
            _ => this.IsSignedIn || blocked ? null : "请先在右侧登录",
        };
        var enabled = this.Form != AccountForm.ChangePassword && hint is null && current.CanStartGame && this.SelfUpdateAllowsStart && this.serverInfo is not null;
        return new(PrimaryActionKind.StartGame, "开始游戏", enabled, false, hint);
    }

    private void OnContentChanged(ContentStatus status)
    {
        this.content = status;
        this.PostChanged();
    }

    private void OnSelfUpdateChanged(LauncherSelfUpdateSnapshot snapshot)
    {
        this.selfUpdate = snapshot;
        this.PostChanged();
    }

    private void SetContent(ContentStatus status)
    {
        this.content = status;
        this.NotifyChanged();
    }

    private void SetSelfUpdate(LauncherSelfUpdateSnapshot snapshot)
    {
        this.selfUpdate = snapshot;
        this.NotifyChanged();
    }

    private void ApplyAfterLaunch(Task? exited)
    {
        switch (this.AfterLaunch)
        {
            case AfterLaunchBehavior.Close:
                this.window.Close();
                return;
            case AfterLaunchBehavior.Minimize:
                this.window.Minimize();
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
            this.window.Restore();
        }

        this.NotifyChanged();
    }

    private static bool IsCredentialRejection<T>(GatewayResult<T> result)
        where T : class =>
        result.FieldErrors is { Count: > 0 }
        || result.ErrorCode is "invalid_credentials" or ApiErrorCodes.InvalidRequest;

    private void ApplyAccountError<T>(GatewayResult<T> result)
        where T : class
    {
        if (result.FieldErrors is { Count: > 0 })
        {
            this.FieldErrors = result.FieldErrors.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray();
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

    /// <summary>更新子系统的事件在它们的锁内触发：不在那里同步通知界面，改为投递。</summary>
    private void PostChanged() =>
        ThreadPool.UnsafeQueueUserWorkItem(static shell => shell.NotifyChanged(), this, preferLocal: false);

    private void NotifyChanged() => this.Changed?.Invoke();
}
