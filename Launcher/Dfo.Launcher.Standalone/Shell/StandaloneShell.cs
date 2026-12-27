using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;
using Dfo.Launcher.Standalone.Preferences;

namespace Dfo.Launcher.Standalone.Shell;

/// <summary>服务器状态，来自 gate status 的分类（Spec RQ-006）。</summary>
public enum ServerState
{
    Checking,
    Ready,

    /// <summary>401、429：<c>Launcher.ini</c> 的 token 与服务端不一致。</summary>
    TokenRejected,

    /// <summary>404：服务端未启用 gate 接口或地址不对。</summary>
    GateDisabled,

    /// <summary>503：服务端未就绪。</summary>
    NotReady,

    /// <summary>连接失败或超时。</summary>
    Unreachable,

    /// <summary>200 但内容不合法、3xx、其他状态码。</summary>
    InvalidResponse,

    /// <summary><c>Launcher.ini</c> 无法读取或不合规。</summary>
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

    /// <summary>游戏已启动，窗口已请求关闭；不等待游戏退出。</summary>
    Running,
}

/// <summary>
/// 单机版的全部界面状态，与界面技术无关：Razor 组件渲染它、调用它的方法，<see cref="Changed"/> 通知重绘。
/// </summary>
/// <remarks>
/// <para>登录是本地的：账号卡只保存账号和密码。按"开始游戏"时才调用 gate login，因为票据有时效且只能兑换一次。</para>
/// <para>界面文字一律按 <see cref="GateOutcome"/> 映射为 Spec RQ-006、RQ-007 的文案，不显示
/// <see cref="GateResult{T}.Message"/>；只有不可达时的提示是客户端的连接错误文字。
/// 账号类错误（<see cref="GateOutcome.Failed"/>）显示服务端给出的消息。</para>
/// <para>配置只经 <see cref="IStandaloneConfigurationSource.Read"/> 进入；配置错误时不调用 gate。</para>
/// </remarks>
public sealed class StandaloneShell : IDisposable
{
    /// <summary>除启动、重试之外，每隔这么久自动刷新一次服务器状态。</summary>
    public static readonly TimeSpan StatusRefreshInterval = TimeSpan.FromSeconds(60);

    public const string TokenRejectedPrompt = "Launcher.ini 中的 Token 与服务端不一致";
    public const string GateDisabledPrompt = "服务端未启用 gate 接口或地址不对";
    public const string NotReadyPrompt = "服务器暂不可用";
    public const string InvalidResponsePrompt = "服务器响应无法识别";
    public const string GenericFailure = "操作失败，请重试。";

    private const string PasswordMismatch = "两次输入的密码不一致。";
    private const string Registered = "账号注册成功，请登录。";
    private const string MissingCredentials = "请输入账号和密码。";
    private const string Canceled = "操作已取消，可以重试。";
    private const string LaunchFallback = "无法启动游戏。";

    private readonly IStandaloneConfigurationSource configuration;
    private readonly IGateConnection gate;
    private readonly ILauncherPreferencesStore preferences;
    private readonly IGameLauncher gameLauncher;
    private readonly ILauncherWindow window;
    private readonly ILauncherEventLog log;
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource lifetime = new();

    private volatile ServerInfo? serverInfo;
    private ITimer? refreshTimer;
    private string password = string.Empty;
    private string? launchError;
    private bool accountErrorFromServer;
    private int accountOperation;
    private int checking;
    private int retryPending;
    private int initialized;
    private int disposed;

    public StandaloneShell(
        IStandaloneConfigurationSource configuration,
        IGateConnection gate,
        ILauncherPreferencesStore preferences,
        IGameLauncher gameLauncher,
        ILauncherWindow window,
        ILauncherEventLog log,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(gameLauncher);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(log);
        this.configuration = configuration;
        this.gate = gate;
        this.preferences = preferences;
        this.gameLauncher = gameLauncher;
        this.window = window;
        this.log = log;
        this.clock = clock ?? TimeProvider.System;
    }

    public event Action? Changed;

    public ServerState Server { get; private set; } = ServerState.Checking;

    /// <summary>进度区的提示：Spec RQ-006 的固定文字；不可达时为客户端的连接错误文字；配置错误时为配置错误文字。</summary>
    public string? ServerMessage { get; private set; }

    /// <summary>顶栏状态胶囊的文字，也是进度区的标题。</summary>
    public string ServerLabel => this.Server switch
    {
        ServerState.Ready => "服务器正常",
        ServerState.TokenRejected => "token 错误",
        ServerState.GateDisabled or ServerState.NotReady => "服务器不可用",
        ServerState.Unreachable => "无法连接",
        ServerState.InvalidResponse => "服务器异常",
        ServerState.ConfigError => "配置错误",
        _ => "正在连接服务器…",
    };

    /// <summary>服务器就绪且 status 的 <c>registration</c> 为 true。</summary>
    public bool RegistrationEnabled { get; private set; }

    public bool IsSignedIn { get; private set; }

    public AccountForm Form { get; private set; } = AccountForm.Login;

    public string LoginId { get; private set; } = string.Empty;

    public bool Remember { get; private set; }

    /// <summary>账号区的非错误消息，例如注册成功。</summary>
    public string? AccountNotice { get; private set; }

    /// <summary>账号区的错误：账号类错误为服务端消息；服务端拒绝（token、未启用、未就绪、不可达）时为对应的服务器提示。</summary>
    public string? AccountError { get; private set; }

    public IReadOnlyList<string> FieldErrors { get; private set; } = [];

    public bool IsAccountBusy => Volatile.Read(ref this.accountOperation) != 0;

    public GameRunState Run { get; private set; } = GameRunState.Idle;

    /// <summary>
    /// 开始游戏失败的提示：共享库的启动错误，或响应无效时的通用文案。
    /// 只在服务器就绪时有值：服务器不就绪时进度区让给服务器状态与"重试"；服务器状态一变就丢掉，恢复后不再显示过时的启动错误。
    /// </summary>
    public string? LaunchError
    {
        get => this.Server == ServerState.Ready ? this.launchError : null;
        private set => this.launchError = value;
    }

    public bool CanSignIn => !this.IsAccountBusy;

    public bool CanChangePassword => this.Server == ServerState.Ready && this.Run == GameRunState.Idle && this.CanSignIn;

    public bool CanRegister => this.Server == ServerState.Ready && this.RegistrationEnabled && !this.IsAccountBusy;

    public bool CanSwitchAccount => this.IsSignedIn && this.Form == AccountForm.Login && this.Run == GameRunState.Idle && !this.IsAccountBusy;

    /// <summary>服务器就绪、已在本地登录、没有正在启动（Spec RQ-008）。</summary>
    public bool CanStart =>
        this.Server == ServerState.Ready
        && this.serverInfo is not null
        && this.IsSignedIn
        && this.Form == AccountForm.Login
        && this.Run == GameRunState.Idle
        && !this.IsAccountBusy;

    /// <summary>启动顺序：读配置（错误时不发请求）→ 指向配置的地址与 token → 检查服务器状态 → 恢复记住的账号 → 每 60 秒自动刷新。</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref this.initialized, 1) != 0)
        {
            return;
        }

        this.SetServer(ServerState.Checking, null);
        await this.RunChecksAsync(async () =>
        {
            if (this.ReadConfiguration())
            {
                await this.CheckStatusAsync();
            }
        });

        var saved = await this.preferences.LoadAsync(cancellationToken);
        if (saved.Remember && !string.IsNullOrEmpty(saved.LoginId) && !this.IsSignedIn)
        {
            this.LoginId = saved.LoginId;
            this.Remember = true;
            if (!string.IsNullOrEmpty(saved.Password))
            {
                this.password = saved.Password;
                this.IsSignedIn = true;
            }

            this.NotifyChanged();
        }

        if (Volatile.Read(ref this.disposed) == 0)
        {
            this.refreshTimer = this.clock.CreateTimer(
                static state => ((StandaloneShell)state!).OnRefreshTimer(),
                this,
                StatusRefreshInterval,
                StatusRefreshInterval);
        }
    }

    /// <summary>
    /// "重试"：胶囊先回到"正在连接"，重新读配置，再检查服务器状态。
    /// 已有检查在途（初始检查或自动刷新）时只记下待重试，在途检查结束后立即补查一次；多次点击合并为一次。
    /// </summary>
    public Task RetryAsync(CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref this.retryPending, 1);
        return this.RunChecksAsync(first: null);
    }

    /// <summary>只在本地记下账号和密码，不发请求。</summary>
    public void SignIn(string loginId, string enteredPassword, bool remember)
    {
        if (!this.CanSignIn || this.IsSignedIn)
        {
            return;
        }

        this.ClearAccountMessages();
        loginId = (loginId ?? string.Empty).Trim();
        this.LoginId = loginId;
        if (loginId.Length == 0 || string.IsNullOrEmpty(enteredPassword))
        {
            this.AccountError = MissingCredentials;
            this.NotifyChanged();
            return;
        }

        this.password = enteredPassword;
        this.Remember = remember;
        this.IsSignedIn = true;
        this.LaunchError = null;
        this.NotifyChanged();
    }

    /// <summary>"切换账号"：忘掉密码；记住账号时只留下账号。</summary>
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
        if (this.Form != AccountForm.ChangePassword || !this.CanChangePassword || this.serverInfo is not { } server)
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
            var result = await this.gate.ChangePasswordAsync(server.Login, request, cancellationToken);
            if (result.Outcome != GateOutcome.Ok)
            {
                if (result.Error?.Code == "invalid_credentials")
                {
                    this.AccountError = "账号或旧密码错误。";
                }
                else if (result.Error?.FieldErrors?.ContainsKey("newPassword") == true)
                {
                    this.AccountError = "新密码须为 8–128 个字符，不能含 NUL。";
                }
                else if (!this.ApplyServerRejection(result))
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

    /// <summary>两次密码先在本地比对，一致才调用 gate register；成功后回到登录表单。</summary>
    public async Task RegisterAsync(
        string loginId,
        string enteredPassword,
        string confirmation,
        CancellationToken cancellationToken = default)
    {
        if (this.Form != AccountForm.Register || !this.CanRegister || this.serverInfo is not { } server)
        {
            return;
        }

        this.ClearAccountMessages();
        loginId = (loginId ?? string.Empty).Trim();
        if (!string.Equals(enteredPassword, confirmation, StringComparison.Ordinal))
        {
            this.FieldErrors = [PasswordMismatch];
            this.NotifyChanged();
            return;
        }

        if (!this.TryBeginAccountOperation())
        {
            return;
        }

        try
        {
            var result = await this.gate.RegisterAsync(server.Login, new CredentialsRequest(loginId, enteredPassword ?? string.Empty), cancellationToken);
            if (result is { Outcome: GateOutcome.Ok, Value: { } registered })
            {
                this.log.Write("registration_succeeded");
                this.LoginId = registered.LoginId;
                this.Form = AccountForm.Login;
                this.AccountNotice = Registered;
                return;
            }

            this.log.Write("api_operation_rejected");
            if (!this.ApplyServerRejection(result))
            {
                this.ApplyAccountError(result);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.AccountError = Canceled;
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
    /// gate login → 按"记住账号和密码"保存或清除偏好 → 共享库按 status 的 <c>launch</c> 启动 <c>DNF.exe</c> → 关闭窗口。
    /// 不认识的 <c>launch</c> 在登录前就报错，不浪费票据。
    /// </summary>
    public async Task StartGameAsync(CancellationToken cancellationToken = default)
    {
        if (!this.CanStart || this.serverInfo is not { } server || !this.TryBeginAccountOperation())
        {
            return;
        }

        var launched = false;
        try
        {
            this.LaunchError = null;
            this.ClearAccountMessages();
            if (!GameLaunchKinds.IsSupported(server.Launch))
            {
                this.log.Write("game_launch_unsupported");
                this.LaunchError = GameLauncher.UnsupportedLaunchMessage;
                return;
            }

            this.Run = GameRunState.Starting;
            this.NotifyChanged();

            var login = await this.gate.LoginAsync(server.Login, new CredentialsRequest(this.LoginId, this.password), cancellationToken);
            if (login is not { Outcome: GateOutcome.Ok, Value: { } ticket })
            {
                this.log.Write("api_operation_rejected");
                this.Run = GameRunState.Idle;
                if (this.ApplyServerRejection(login))
                {
                    return;
                }

                if (login.Outcome == GateOutcome.Failed)
                {
                    // 账号类错误：退回登录表单重新输入。
                    this.password = string.Empty;
                    this.IsSignedIn = false;
                    this.Form = AccountForm.Login;
                    this.ApplyAccountError(login);
                }
                else
                {
                    this.LaunchError = GenericFailure;
                }

                return;
            }

            await this.preferences.SaveAsync(
                this.Remember
                    ? new LauncherPreferences(this.LoginId, this.password, true)
                    : LauncherPreferences.Empty,
                cancellationToken);

            var result = this.gameLauncher.Launch(server.Launch, ticket);
            if (!result.Succeeded)
            {
                this.Run = GameRunState.Idle;
                this.LaunchError = result.Message ?? LaunchFallback;
                return;
            }

            this.log.Write("login_and_launch_succeeded");
            this.Run = GameRunState.Running;
            launched = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.Run = GameRunState.Idle;
            this.LaunchError = Canceled;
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

        if (launched)
        {
            // 与旧版单机一致：游戏启动后关闭启动器，不等待游戏退出。
            this.window.Close();
        }
    }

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
        this.lifetime.Cancel();
        this.lifetime.Dispose();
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

    /// <summary>自动刷新：已有检查在途时跳过这一次。</summary>
    private void OnRefreshTimer() => _ = this.RunChecksAsync(() => this.RefreshAsync(manual: false));

    /// <summary>
    /// 服务器检查（初始检查、自动刷新、重试）一次只跑一个。拿到执行权的调用者先跑 <paramref name="first"/>，
    /// 再把期间记下的待重试逐个补完才交出执行权；交出后若又有新的待重试（与交出交错），重新争取执行权。
    /// 没拿到执行权时直接返回：自动刷新就此跳过，重试由持有者补查。
    /// </summary>
    private async Task RunChecksAsync(Func<Task>? first)
    {
        while (Volatile.Read(ref this.disposed) == 0 && Interlocked.CompareExchange(ref this.checking, 1, 0) == 0)
        {
            try
            {
                if (first is { } run)
                {
                    first = null;
                    await run();
                }

                while (Volatile.Read(ref this.disposed) == 0 && Interlocked.Exchange(ref this.retryPending, 0) != 0)
                {
                    await this.RefreshAsync(manual: true);
                }
            }
            finally
            {
                Interlocked.Exchange(ref this.checking, 0);
            }

            if (Volatile.Read(ref this.retryPending) == 0)
            {
                return;
            }
        }
    }

    /// <summary>重新读配置并检查状态。手动重试时胶囊先回到"正在连接"，自动刷新不闪烁。只在 <see cref="RunChecksAsync"/> 中调用。</summary>
    private async Task RefreshAsync(bool manual)
    {
        try
        {
            if (manual)
            {
                this.LaunchError = null;
                this.SetServer(ServerState.Checking, null);
            }

            if (this.ReadConfiguration())
            {
                await this.CheckStatusAsync();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            this.log.Write("refresh_failed");
        }
        catch (OperationCanceledException)
        {
            // Shell 正在释放。
        }
    }

    /// <summary>读 <c>Launcher.ini</c> 并让连接指向它；不合规时进入配置错误，不调用 gate。</summary>
    private bool ReadConfiguration()
    {
        StandaloneConfiguration current;
        try
        {
            current = this.configuration.Read();
        }
        catch (LauncherConfigurationException exception)
        {
            this.log.Write("launcher_configuration_invalid");
            this.SetUnavailable(ServerState.ConfigError, exception.Message);
            return false;
        }

        this.gate.Configure(current);
        return true;
    }

    /// <summary>只在 <see cref="RunChecksAsync"/> 持有执行权时调用，不会并发。</summary>
    private async Task CheckStatusAsync()
    {
        try
        {
            this.ApplyStatus(await this.gate.GetStatusAsync(this.Lifetime));
        }
        catch (OperationCanceledException) when (this.Lifetime.IsCancellationRequested)
        {
        }
        catch
        {
            this.log.Write("status_check_failed");
            this.SetUnavailable(ServerState.Unreachable, GateClientMessages.NetworkError);
        }
    }

    private void ApplyStatus(GateResult<GameServerStatus> result)
    {
        if (result is { Outcome: GateOutcome.Ok, Value: { Launch: { } launch, Login: { } login, Registration: { } registration } })
        {
            this.serverInfo = new ServerInfo(launch, login);
            this.RegistrationEnabled = registration;
            this.SetServer(ServerState.Ready, null);
            return;
        }

        this.log.Write("status_not_ready");
        var state = StateOf(result.Outcome) ?? ServerState.InvalidResponse;
        this.SetUnavailable(state, PromptOf(state, result.Message));
    }

    /// <summary>
    /// register/login 被服务端拒绝（token、未启用、未就绪、不可达）时，改服务器状态并在账号区给出同一句提示，返回 true；
    /// 其余结果返回 false，由调用者按账号错误或通用失败处理。
    /// </summary>
    private bool ApplyServerRejection<T>(GateResult<T> result)
        where T : class
    {
        if (StateOf(result.Outcome) is not { } state)
        {
            return false;
        }

        var prompt = PromptOf(state, result.Message);
        this.SetUnavailable(state, prompt);
        this.AccountError = prompt;
        this.accountErrorFromServer = true;
        return true;
    }

    /// <summary>
    /// 账号类错误（<see cref="GateOutcome.Failed"/>）显示服务端的消息，带 fieldErrors 时按键序列出；
    /// 响应无效等其余结果一律显示 <see cref="GenericFailure"/>，即使服务端给了消息也不显示。
    /// </summary>
    private void ApplyAccountError<T>(GateResult<T> result)
        where T : class
    {
        if (result is not { Outcome: GateOutcome.Failed, Error: { } error })
        {
            this.AccountError = GenericFailure;
            return;
        }

        if (error.FieldErrors is { Count: > 0 } fields)
        {
            this.FieldErrors = fields.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray();
            this.AccountError = null;
        }
        else
        {
            this.AccountError = error.Message;
        }
    }

    private static ServerState? StateOf(GateOutcome outcome) => outcome switch
    {
        GateOutcome.TokenRejected => ServerState.TokenRejected,
        GateOutcome.GateDisabled => ServerState.GateDisabled,
        GateOutcome.NotReady => ServerState.NotReady,
        GateOutcome.Unreachable => ServerState.Unreachable,
        _ => null,
    };

    /// <summary>非就绪状态的提示；只有不可达时用客户端的连接错误文字。</summary>
    private static string PromptOf(ServerState state, string? clientMessage) => state switch
    {
        ServerState.TokenRejected => TokenRejectedPrompt,
        ServerState.GateDisabled => GateDisabledPrompt,
        ServerState.NotReady => NotReadyPrompt,
        ServerState.Unreachable => clientMessage is GateClientMessages.NetworkError or GateClientMessages.Timeout
            ? clientMessage
            : GateClientMessages.NetworkError,
        _ => InvalidResponsePrompt,
    };

    private void SetUnavailable(ServerState state, string message)
    {
        this.serverInfo = null;
        this.RegistrationEnabled = false;
        this.SetServer(state, message);
    }

    private void SetServer(ServerState state, string? message)
    {
        if (state != this.Server)
        {
            // 启动错误只属于出错时的那段就绪期：服务器状态一变就丢掉。
            this.launchError = null;
        }

        this.Server = state;
        this.ServerMessage = message;
        if (state == ServerState.Ready && this.accountErrorFromServer)
        {
            // 服务器恢复后，账号区不再留着上一次的服务器提示。
            this.AccountError = null;
            this.accountErrorFromServer = false;
        }

        this.NotifyChanged();
    }

    private void ClearAccountMessages()
    {
        this.AccountNotice = null;
        this.AccountError = null;
        this.accountErrorFromServer = false;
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

    /// <summary>就绪时从 status 保存的启动方式与注册、登录路径前缀。</summary>
    private sealed record ServerInfo(string Launch, string Login);
}
