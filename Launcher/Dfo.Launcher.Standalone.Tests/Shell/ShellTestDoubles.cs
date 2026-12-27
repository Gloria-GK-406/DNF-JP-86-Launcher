using System.Reflection;
using System.Security.Cryptography;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;
using Dfo.Launcher.Standalone.Preferences;
using Dfo.Launcher.Standalone.Shell;

namespace Dfo.Launcher.Standalone.Tests.Shell;

/// <summary>在内存替身上组装 <see cref="StandaloneShell"/>，供测试检查与操控。</summary>
internal sealed class ShellHarness
{
    public const string LoginPrefix = "/api/gate/v1";

    public static readonly Uri BaseUrl = new("http://127.0.0.1:8080/");

    public ShellHarness()
    {
        this.Configuration = new FakeConfigurationSource(Ini(BaseUrl, this.Token));
    }

    /// <summary>本用例的 token，运行时随机生成。</summary>
    public string Token { get; } = TestTokens.Create();

    public FakeConfigurationSource Configuration { get; }

    public FakeGate Gate { get; } = new();

    public MemoryPreferencesStore Preferences { get; } = new();

    public FakeGameLauncher Game { get; } = new();

    public FakeWindow Window { get; } = new();

    public RecordingEventLog Log { get; } = new();

    public ManualTimeProvider Clock { get; } = new();

    public StandaloneShell Create() => new(
        this.Configuration,
        this.Gate,
        this.Preferences,
        this.Game,
        this.Window,
        this.Log,
        this.Clock);

    public static string Ini(Uri baseUrl, string token) => $"[Launcher]\nBaseUrl={baseUrl}\nToken={token}\n";

    public static GameServerStatus Status(string launch = GameLaunchKinds.A21, bool registration = true, string login = LoginPrefix) => new()
    {
        Version = "test",
        State = "running",
        PvfSha256 = new string('a', 64),
        Launch = launch,
        Channel = new ChannelEndpoint("127.0.0.1", 7001),
        Login = login,
        Registration = registration,
    };

    public static LoginResponse ValidLogin() => new(
        "123456",
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
        DateTimeOffset.UtcNow.AddMinutes(3),
        new ChannelEndpoint("127.0.0.1", 7001));

    public static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition was not met in time.");
            await Task.Delay(10);
        }
    }

    /// <summary>Shell 公开给界面的全部文字：所有公开的 string 属性与字符串列表属性。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> VisibleTexts(StandaloneShell shell)
    {
        var texts = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var property in typeof(StandaloneShell).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.PropertyType == typeof(string))
            {
                texts[property.Name] = property.GetValue(shell) is string text ? [text] : [];
            }
            else if (typeof(IEnumerable<string>).IsAssignableFrom(property.PropertyType))
            {
                texts[property.Name] = property.GetValue(shell) is IEnumerable<string> list ? [.. list] : [];
            }
        }

        return texts;
    }
}

/// <summary>
/// 配置来源：与 <see cref="StandaloneConfigurationSource"/> 一样经 <see cref="StandaloneConfigurationParser"/> 解析 ini 文本，
/// 只是文本放在内存里；记录读取次数。
/// </summary>
internal sealed class FakeConfigurationSource(string text) : IStandaloneConfigurationSource
{
    private int reads;

    public string Text { get; set; } = text;

    public int Reads => Volatile.Read(ref this.reads);

    public StandaloneConfiguration Read()
    {
        Interlocked.Increment(ref this.reads);
        return StandaloneConfigurationParser.Parse(this.Text);
    }
}

/// <summary>gate 替身：每个接口按可替换的结果回答并记录调用；未配置时与真实连接一样拒绝调用。</summary>
internal sealed class FakeGate : IGateConnection
{
    private readonly object gate = new();
    private readonly List<StandaloneConfiguration> configured = [];
    private int statusCalls;

    public IReadOnlyList<StandaloneConfiguration> Configured
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.configured];
            }
        }
    }

    public bool IsConfigured => this.Configured.Count > 0;

    public GateResult<GameServerStatus> Status { get; set; } = Ok(ShellHarness.Status());

    /// <summary>
    /// 设置后，status 按发起请求那一刻的配置回答（取代 <see cref="Status"/>），
    /// 与真实连接一样：在途请求用的是发起时的客户端，之后改配置不影响它。
    /// </summary>
    public Func<StandaloneConfiguration, GateResult<GameServerStatus>>? StatusFor { get; set; }

    /// <summary>设置后，status 等它完成才回答。</summary>
    public TaskCompletionSource? StatusGate { get; set; }

    public int StatusCalls => Volatile.Read(ref this.statusCalls);

    public GateResult<RegisterResponse>? Registration { get; set; }

    public GateResult<LoginResponse> Login { get; set; } = Ok(ShellHarness.ValidLogin());

    /// <summary>设置后，login 等它完成才回答。</summary>
    public TaskCompletionSource? LoginGate { get; set; }

    public List<(string Login, CredentialsRequest Request)> Registrations { get; } = [];

    public List<(string Login, CredentialsRequest Request)> Logins { get; } = [];

    /// <summary>三个接口的总调用次数。</summary>
    public int Requests => this.StatusCalls + this.Registrations.Count + this.Logins.Count;

    public static GateResult<T> Ok<T>(T value)
        where T : class => new(GateOutcome.Ok, value, HttpStatus: 200);

    public static GateResult<T> Unreachable<T>(string message = GateClientMessages.NetworkError)
        where T : class => new(GateOutcome.Unreachable, Message: message);

    public static GateResult<T> Outcome<T>(GateOutcome outcome, int status, string? code = null, string? message = null)
        where T : class =>
        new(outcome, Error: code is null ? null : new ApiError(code, message ?? code), HttpStatus: status,
            Message: outcome == GateOutcome.InvalidResponse ? GateClientMessages.InvalidResponse : null);

    public static GateResult<T> Failed<T>(int status, string code, string message, IReadOnlyDictionary<string, string>? fieldErrors = null)
        where T : class => new(GateOutcome.Failed, Error: new ApiError(code, message, fieldErrors), HttpStatus: status);

    public void Configure(StandaloneConfiguration configuration)
    {
        lock (this.gate)
        {
            this.configured.Add(configuration);
        }
    }

    public async Task<GateResult<GameServerStatus>> GetStatusAsync(CancellationToken cancellationToken)
    {
        this.EnsureConfigured();
        var configuration = this.Configured[^1];
        var answer = this.StatusFor;
        Interlocked.Increment(ref this.statusCalls);
        if (this.StatusGate is { } waiting)
        {
            await waiting.Task;
        }

        return answer is null ? this.Status : answer(configuration);
    }

    public GateResult<PasswordChanged> PasswordResult { get; set; } = new(GateOutcome.Ok, new PasswordChanged());

    public PasswordChangeRequest? LastChange { get; private set; }

    public Task<GateResult<PasswordChanged>> ChangePasswordAsync(string login, PasswordChangeRequest request, CancellationToken cancellationToken)
    {
        this.LastChange = request;
        return Task.FromResult(this.PasswordResult);
    }

    public Task<GateResult<RegisterResponse>> RegisterAsync(string login, CredentialsRequest request, CancellationToken cancellationToken)
    {
        this.EnsureConfigured();
        this.Registrations.Add((login, request));
        return Task.FromResult(this.Registration ?? Ok(new RegisterResponse(request.LoginId)));
    }

    public async Task<GateResult<LoginResponse>> LoginAsync(string login, CredentialsRequest request, CancellationToken cancellationToken)
    {
        this.EnsureConfigured();
        this.Logins.Add((login, request));
        if (this.LoginGate is { } waiting)
        {
            await waiting.Task;
        }

        return this.Login;
    }

    public void Dispose() { }

    private void EnsureConfigured()
    {
        if (!this.IsConfigured)
        {
            throw new InvalidOperationException("尚未读取 Launcher.ini，不能调用 gate 接口。");
        }
    }
}

internal sealed class MemoryPreferencesStore : ILauncherPreferencesStore
{
    public LauncherPreferences Loaded { get; set; } = LauncherPreferences.Empty;

    public List<LauncherPreferences> Saved { get; } = [];

    public ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken, bool ignoreReadErrors = true) => ValueTask.FromResult(this.Loaded);

    public ValueTask SaveAsync(LauncherPreferences preferences, CancellationToken cancellationToken)
    {
        this.Saved.Add(preferences);
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeGameLauncher : IGameLauncher
{
    /// <summary>默认启动成功，游戏一直不退出。</summary>
    public GameLaunchResult Result { get; set; } = new(true, Exited: new TaskCompletionSource().Task);

    public List<(string Launch, LoginResponse Login)> Launched { get; } = [];

    public GameLaunchResult Launch(string launch, LoginResponse login)
    {
        this.Launched.Add((launch, login));
        return this.Result;
    }
}

internal sealed class FakeWindow : ILauncherWindow
{
    public int Minimized { get; private set; }

    public int Restored { get; private set; }

    public int Closed { get; private set; }

    public void Minimize() => this.Minimized++;

    public void Restore() => this.Restored++;

    public void Close() => this.Closed++;
}

internal sealed class RecordingEventLog : ILauncherEventLog
{
    private readonly List<string> events = [];

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (this.events)
            {
                return [.. this.events];
            }
        }
    }

    public void Write(string eventCode)
    {
        lock (this.events)
        {
            this.events.Add(eventCode);
        }
    }
}

/// <summary>定时器只在测试调用 <see cref="FireAll"/> 时触发。</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly List<ManualTimer> timers = [];

    public IReadOnlyList<TimeSpan> Periods => this.timers.Select(timer => timer.Period).ToList();

    public IReadOnlyList<TimeSpan> DueTimes => this.timers.Select(timer => timer.DueTime).ToList();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state, dueTime, period);
        this.timers.Add(timer);
        return timer;
    }

    public void FireAll()
    {
        foreach (var timer in this.timers.Where(timer => !timer.Disposed).ToList())
        {
            timer.Fire();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) : ITimer
    {
        public TimeSpan DueTime { get; } = dueTime;

        public TimeSpan Period { get; } = period;

        public bool Disposed { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => this.Disposed = true;

        public ValueTask DisposeAsync()
        {
            this.Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
