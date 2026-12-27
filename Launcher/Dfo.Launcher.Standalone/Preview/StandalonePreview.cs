using System.Security.Cryptography;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;
using Dfo.Launcher.Standalone.Preferences;
using Dfo.Launcher.Standalone.Shell;

namespace Dfo.Launcher.Standalone.Preview;

/// <summary>
/// <c>--preview[=场景]</c>：真实界面接内存假实现，不连服务端检查界面。不发网络请求，不读写游戏目录中的
/// <c>Launcher.ini</c> 与偏好文件（工厂不接收目录，也不构造任何文件型存储），不启动游戏，不取单实例锁。
/// 场景：<c>ready</c>（就绪并已登录，默认）、<c>token</c>（token 错误）、<c>offline</c>（无法连接）、<c>config</c>（配置错误）。
/// </summary>
public static class StandalonePreview
{
    public static IReadOnlyList<string> Scenarios { get; } = ["ready", "token", "offline", "config"];

    private const string PreviewLoginId = "player";

    /// <param name="scenario">场景名，小写；不在 <see cref="Scenarios"/> 中时抛出 <see cref="ArgumentException"/>。</param>
    /// <param name="window">宿主窗口；为 null 时最小化、关闭什么也不做。</param>
    public static StandaloneShell Create(string scenario, ILauncherWindow? window = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (!Scenarios.Contains(scenario, StringComparer.Ordinal))
        {
            throw new ArgumentException($"--preview={scenario}：{string.Join(", ", Scenarios)}", nameof(scenario));
        }

        // 运行时生成：预览的 token 与密码只在内存中，从不发出。
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var ini = scenario == "config"
            ? "[Launcher]\nBaseUrl=http://127.0.0.1:8080/\n"
            : $"[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={token}\n";
        var saved = scenario == "ready"
            ? new LauncherPreferences(PreviewLoginId, Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), true)
            : LauncherPreferences.Empty;
        return new StandaloneShell(
            new MemoryConfigurationSource(ini),
            new PreviewGate(scenario),
            new MemoryPreferencesStore(saved),
            new PreviewGameLauncher(),
            window ?? new NoWindow(),
            NullLauncherEventLog.Instance);
    }

    /// <summary>内存中的 ini 文本，经真实解析器得到配置或配置错误。</summary>
    private sealed class MemoryConfigurationSource(string text) : IStandaloneConfigurationSource
    {
        public StandaloneConfiguration Read() => StandaloneConfigurationParser.Parse(text);
    }

    /// <summary>gate 的假实现：status 按场景返回；注册、登录总是成功。</summary>
    private sealed class PreviewGate(string scenario) : IGateConnection
    {
        public bool IsConfigured { get; private set; }

        public void Configure(StandaloneConfiguration configuration) => this.IsConfigured = true;

        public async Task<GateResult<GameServerStatus>> GetStatusAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(600, cancellationToken);
            return scenario switch
            {
                "token" => new(GateOutcome.TokenRejected, HttpStatus: 401),
                "offline" => new(GateOutcome.Unreachable, Message: GateClientMessages.NetworkError),
                _ => new(GateOutcome.Ok, new GameServerStatus
                {
                    Version = "preview",
                    State = "running",
                    PvfSha256 = new string('0', 64),
                    Launch = GameLaunchKinds.A21,
                    Channel = new ChannelEndpoint("127.0.0.1", 7001),
                    Login = "/api/gate/v1",
                    Registration = true,
                }, HttpStatus: 200),
            };
        }

        public Task<GateResult<PasswordChanged>> ChangePasswordAsync(string login, PasswordChangeRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new GateResult<PasswordChanged>(GateOutcome.Ok, new PasswordChanged()));

        public async Task<GateResult<RegisterResponse>> RegisterAsync(string login, CredentialsRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(500, cancellationToken);
            return new(GateOutcome.Ok, new RegisterResponse(request.LoginId), HttpStatus: 201);
        }

        public async Task<GateResult<LoginResponse>> LoginAsync(string login, CredentialsRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(500, cancellationToken);
            return new(
                GateOutcome.Ok,
                new LoginResponse("100000", Convert.ToHexString(RandomNumberGenerator.GetBytes(16)), DateTimeOffset.UtcNow.AddMinutes(3), new ChannelEndpoint("127.0.0.1", 7001)),
                HttpStatus: 200);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>不启动任何进程，直接报告成功。</summary>
    private sealed class PreviewGameLauncher : IGameLauncher
    {
        public GameLaunchResult Launch(string launch, LoginResponse login) => new(true, Exited: Task.CompletedTask);
    }

    private sealed class MemoryPreferencesStore(LauncherPreferences initial) : ILauncherPreferencesStore
    {
        private LauncherPreferences saved = initial;

        public ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken, bool ignoreReadErrors = true) => ValueTask.FromResult(this.saved);

        public ValueTask SaveAsync(LauncherPreferences preferences, CancellationToken cancellationToken)
        {
            this.saved = preferences;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NoWindow : ILauncherWindow
    {
        public void Minimize()
        {
        }

        public void Restore()
        {
        }

        public void Close()
        {
        }
    }
}
