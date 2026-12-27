using System.Security.Cryptography;
using System.Text.Json;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Dfo.Launcher.Mocks;

/// <summary>mock 游戏服务端对状态接口的表现。</summary>
public enum MockGameServerMode
{
    /// <summary>200，返回完整合法的状态。</summary>
    Healthy,

    /// <summary>不论 token 是否正确，一律 401（模拟服务端换了 token）。注册、登录同样 401。</summary>
    Unauthorized,

    /// <summary>200，但状态内容不合法（缺 <c>pvfSha256</c>）。注册、登录不受影响。</summary>
    Invalid,

    /// <summary>中止连接，对方看到连接失败。注册、登录同样中止；<c>/mock/*</c> 控制接口不受影响。</summary>
    Down,

    /// <summary>一律 429 <c>too_many_requests</c>（模拟该来源 token 失败过多被限流）。注册、登录同样 429。</summary>
    RateLimited,

    /// <summary>token 正确时 503 <c>service_unavailable</c>（模拟服务端未就绪；与服务端一样先认证，token 错误仍为 401）。注册、登录同样。</summary>
    NotReady,

    /// <summary>三个 gate 端点一律 404 <c>not_found</c>（模拟服务端未配置 gate token）。</summary>
    GateDisabled,
}

public sealed record MockGameServerOptions
{
    /// <summary>网关应带的 Bearer token。</summary>
    public required string Token { get; init; }

    /// <summary>状态接口报告的 PVF sha256。</summary>
    public required string PvfSha256 { get; init; }

    public ChannelEndpoint Channel { get; init; } = new("127.0.0.1", 7001);

    public string Launch { get; init; } = "a21";

    public bool Registration { get; init; } = true;

    public string Version { get; init; } = "mock";

    /// <summary>0 表示随机端口。</summary>
    public int Port { get; init; }

    /// <summary>是否暴露 <c>POST /mock/control</c> 与 <c>GET /mock/requests</c>（独立运行时开启，不要求 token）。</summary>
    public bool ControlEndpoints { get; init; }
}

/// <summary>一次注册或登录调用的记录。<paramref name="StatusCode"/> 为 null 表示连接被中止（<see cref="MockGameServerMode.Down"/>）。</summary>
public sealed record MockGameServerRequest(
    string Path,
    string? LoginId,
    string? ForwardedFor,
    bool AuthorizationValid,
    int? StatusCode,
    DateTimeOffset ReceivedAt);

/// <summary><c>POST /mock/control</c> 的请求体，字段为 null 表示不改。</summary>
public sealed record MockGameServerControl(string? Mode, string? PvfSha256, bool? Registration);

/// <summary>mock 游戏服务端当前状态，<c>POST /mock/control</c> 的响应体。</summary>
public sealed record MockGameServerState(string Mode, string PvfSha256, bool Registration);

/// <summary>
/// 按 <c>Document/GameServer-Interface.md</c> 实现的 mock 游戏服务端：状态接口、注册、登录，
/// 账号存在内存里。运行时可切换模式、PVF 与注册开关，并记录注册/登录请求。
/// </summary>
public sealed class MockGameServer : IAsyncDisposable
{
    /// <summary>状态响应中的 <c>login</c> 前缀。</summary>
    public const string LoginPrefix = "/api/gate/v1";

    public const string ControlPath = "/mock/control";

    public const string RequestsPath = "/mock/requests";

    private static readonly IReadOnlyList<int> GamePorts = [10010, 10011, 10100];

    private static readonly JsonSerializerOptions LenientJson = new(JsonSerializerDefaults.Web);

    private static readonly ApiError UnauthorizedError = new("unauthorized", "token 缺失或不匹配。");

    private static readonly ApiError NotReadyError = new("service_unavailable", "服务暂不可用，请稍后重试。");

    private readonly object gate = new();
    private readonly List<MockGameServerRequest> requests = [];
    private readonly Dictionary<string, Account> accounts = new(StringComparer.Ordinal);
    private readonly MockGameServerOptions options;
    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;
    private WebApplication? app;
    private MockGameServerMode mode = MockGameServerMode.Healthy;
    private string pvfSha256;
    private bool registration;
    private long nextMId = 100001;
    private int statusRequestCount;

    private MockGameServer(MockGameServerOptions options)
    {
        this.options = options;
        this.pvfSha256 = options.PvfSha256;
        this.registration = options.Registration;
    }

    /// <summary>实际监听地址，形如 <c>http://127.0.0.1:54321/</c>，即网关的"绑定地址"。</summary>
    public Uri BaseUri { get; private set; } = null!;

    public string Token => this.options.Token;

    public MockGameServerMode Mode
    {
        get
        {
            lock (this.gate)
            {
                return this.mode;
            }
        }
    }

    public string PvfSha256
    {
        get
        {
            lock (this.gate)
            {
                return this.pvfSha256;
            }
        }
    }

    public bool Registration
    {
        get
        {
            lock (this.gate)
            {
                return this.registration;
            }
        }
    }

    /// <summary>注册与登录调用的记录（快照）。</summary>
    public IReadOnlyList<MockGameServerRequest> Requests
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.requests];
            }
        }
    }

    /// <summary>状态接口被调用的次数（含 401 与中止的调用）。</summary>
    public int StatusRequestCount => Volatile.Read(ref this.statusRequestCount);

    public static async Task<MockGameServer> StartAsync(MockGameServerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(options.Token);
        ArgumentException.ThrowIfNullOrEmpty(options.PvfSha256);

        var server = new MockGameServer(options);
        var app = MockHost.CreateBuilder(options.Port).Build();
        server.MapEndpoints(app);
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        server.app = app;
        server.BaseUri = MockHost.GetBaseUri(app);
        return server;
    }

    public void SetMode(MockGameServerMode value)
    {
        lock (this.gate)
        {
            this.mode = value;
        }
    }

    public void SetPvf(string sha256)
    {
        ArgumentException.ThrowIfNullOrEmpty(sha256);
        lock (this.gate)
        {
            this.pvfSha256 = sha256;
        }
    }

    /// <summary>只改变状态接口报告的 <c>registration</c>；注册接口本身照常工作（接口约定未规定关闭注册时的错误）。</summary>
    public void SetRegistration(bool value)
    {
        lock (this.gate)
        {
            this.registration = value;
        }
    }

    /// <summary>直接放入一个账号，免得测试先走一次注册。</summary>
    public void AddAccount(string loginId, string password)
    {
        lock (this.gate)
        {
            this.accounts[loginId] = new Account(password, this.nextMId++.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public void ClearRequests()
    {
        lock (this.gate)
        {
            this.requests.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (this.app is { } running)
        {
            this.app = null;
            await running.StopAsync().ConfigureAwait(false);
            await running.DisposeAsync().ConfigureAwait(false);
        }
    }

    private MockGameServerState Snapshot()
    {
        lock (this.gate)
        {
            return new MockGameServerState(this.mode.ToString().ToLowerInvariant(), this.pvfSha256, this.registration);
        }
    }

    private void MapEndpoints(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/" + GameServerRoutes.Status, this.HandleStatusAsync);
        routes.MapPost(GameServerRoutes.RegisterPath(LoginPrefix), this.HandleRegisterAsync);
        routes.MapPost(GameServerRoutes.PasswordPath(LoginPrefix), this.HandlePasswordAsync);
        routes.MapPost(GameServerRoutes.LoginPath(LoginPrefix), this.HandleLoginAsync);
        if (this.options.ControlEndpoints)
        {
            routes.MapPost(ControlPath, this.HandleControlAsync);
            routes.MapGet(RequestsPath, context => WriteMockJsonAsync(context, StatusCodes.Status200OK, this.Requests));
        }
    }

    private Task HandleStatusAsync(HttpContext context)
    {
        Interlocked.Increment(ref this.statusRequestCount);
        GameServerStatus status;
        MockGameServerMode current;
        lock (this.gate)
        {
            current = this.mode;
            status = new GameServerStatus
            {
                Version = this.options.Version,
                State = "running",
                PvfSha256 = current == MockGameServerMode.Invalid ? null : this.pvfSha256,
                Online = 0,
                StartedAt = this.startedAt,
                Launch = this.options.Launch,
                Channel = this.options.Channel,
                GamePorts = GamePorts,
                Login = LoginPrefix,
                Registration = this.registration,
            };
        }

        if (current == MockGameServerMode.Down)
        {
            context.Abort();
            return Task.CompletedTask;
        }

        if (ModeRefusal(current) is { } refused)
        {
            return WriteJsonAsync(context, refused.StatusCode, refused.Error);
        }

        if (current == MockGameServerMode.Unauthorized || !this.IsAuthorized(context))
        {
            return WriteUnauthorizedAsync(context);
        }

        if (current == MockGameServerMode.NotReady)
        {
            return WriteJsonAsync(context, StatusCodes.Status503ServiceUnavailable, NotReadyError);
        }

        return WriteJsonAsync(context, StatusCodes.Status200OK, status);
    }

    private async Task HandleRegisterAsync(HttpContext context)
    {
        var (body, malformed) = await ReadCredentialsAsync(context).ConfigureAwait(false);
        var (statusCode, response) = this.Register(context, body, malformed);
        await this.RespondAsync(context, body, statusCode, response).ConfigureAwait(false);
    }

    private async Task HandlePasswordAsync(HttpContext context)
    {
        var (body, malformed) = await ReadCredentialsAsync(context).ConfigureAwait(false);
        var (statusCode, response) = this.ChangePassword(context, body, malformed);
        await this.RespondAsync(context, body, statusCode, response).ConfigureAwait(false);
    }

    private (int? StatusCode, object? Body) ChangePassword(HttpContext context, CredentialsBody? body, bool malformed)
    {
        if (this.Reject(context, body, malformed, changePassword: true) is { } rejected)
        {
            return rejected;
        }

        lock (this.gate)
        {
            if (!this.accounts.TryGetValue(body!.LoginId!, out var account) || account.Password != body.OldPassword)
            {
                return (StatusCodes.Status401Unauthorized, new ApiError("invalid_credentials", "账号或密码错误。"));
            }

            this.accounts[body.LoginId!] = account with { Password = body.NewPassword! };
            return (StatusCodes.Status204NoContent, null);
        }
    }

    private async Task HandleLoginAsync(HttpContext context)
    {
        var (body, malformed) = await ReadCredentialsAsync(context).ConfigureAwait(false);
        var (statusCode, response) = this.Login(context, body, malformed);
        await this.RespondAsync(context, body, statusCode, response).ConfigureAwait(false);
    }

    private (int? StatusCode, object? Body) Register(HttpContext context, CredentialsBody? body, bool malformed)
    {
        if (this.Reject(context, body, malformed) is { } rejected)
        {
            return rejected;
        }

        lock (this.gate)
        {
            if (this.accounts.ContainsKey(body!.LoginId!))
            {
                return (StatusCodes.Status409Conflict, new ApiError("account_exists", "账号已存在。"));
            }

            this.accounts[body.LoginId!] = new Account(
                body.Password!,
                this.nextMId++.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return (StatusCodes.Status201Created, new RegisterResponse(body.LoginId!));
    }

    private (int? StatusCode, object? Body) Login(HttpContext context, CredentialsBody? body, bool malformed)
    {
        if (this.Reject(context, body, malformed) is { } rejected)
        {
            return rejected;
        }

        Account? account;
        lock (this.gate)
        {
            this.accounts.TryGetValue(body!.LoginId!, out account);
        }

        if (account is null || !string.Equals(account.Password, body.Password, StringComparison.Ordinal))
        {
            return (StatusCodes.Status401Unauthorized, new ApiError("invalid_credentials", "账号或密码错误。"));
        }

        // 与真实服务端一致：32 位大写十六进制（A21 启动参数只接受这种形式）。
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return (StatusCodes.Status200OK, new LoginResponse(
            account.MId,
            ticket,
            DateTimeOffset.UtcNow.AddSeconds(180),
            this.options.Channel));
    }

    /// <summary>注册与登录共同的前置检查：模式、token、请求体。返回 null 表示通过。</summary>
    private (int? StatusCode, object? Body)? Reject(HttpContext context, CredentialsBody? body, bool malformed, bool changePassword = false)
    {
        var current = this.Mode;
        if (current == MockGameServerMode.Down)
        {
            return (null, null);
        }

        if (ModeRefusal(current) is { } refused)
        {
            return (refused.StatusCode, refused.Error);
        }

        if (current == MockGameServerMode.Unauthorized || !this.IsAuthorized(context))
        {
            return (StatusCodes.Status401Unauthorized, UnauthorizedError);
        }

        if (current == MockGameServerMode.NotReady)
        {
            return (StatusCodes.Status503ServiceUnavailable, NotReadyError);
        }

        if (malformed || body is null)
        {
            return (StatusCodes.Status400BadRequest, new ApiError(ApiErrorCodes.InvalidRequest, "请求体不是合法的 JSON。"));
        }

        var fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(body.LoginId))
        {
            fieldErrors["loginId"] = "账号不能为空。";
        }

        if (changePassword)
        {
            if (string.IsNullOrEmpty(body.OldPassword))
            {
                fieldErrors["oldPassword"] = "旧密码不能为空。";
            }

            if (body.NewPassword is null || body.NewPassword.EnumerateRunes().Count() is < 8 or > 128 || body.NewPassword.Contains('\0'))
            {
                fieldErrors["newPassword"] = "密码须为 8 至 128 个有效字符且不得含 NUL。";
            }
        }
        else if (string.IsNullOrEmpty(body.Password))
        {
            fieldErrors["password"] = "密码不能为空。";
        }

        return fieldErrors.Count > 0
            ? (StatusCodes.Status400BadRequest, new ApiError(ApiErrorCodes.InvalidRequest, "请求字段无效。", fieldErrors))
            : null;
    }

    private async Task RespondAsync(HttpContext context, CredentialsBody? body, int? statusCode, object? response)
    {
        var forwardedFor = context.Request.Headers["X-Forwarded-For"].ToString();
        var entry = new MockGameServerRequest(
            context.Request.Path.Value ?? string.Empty,
            body?.LoginId,
            forwardedFor.Length == 0 ? null : forwardedFor,
            this.IsAuthorized(context),
            statusCode,
            DateTimeOffset.UtcNow);
        lock (this.gate)
        {
            this.requests.Add(entry);
        }

        if (statusCode is null)
        {
            context.Abort();
            return;
        }

        if (statusCode == StatusCodes.Status204NoContent)
        {
            context.Response.StatusCode = statusCode.Value;
            return;
        }

        await WriteJsonAsync(context, statusCode.Value, response).ConfigureAwait(false);
    }

    private async Task HandleControlAsync(HttpContext context)
    {
        MockGameServerControl? control;
        try
        {
            control = await JsonSerializer.DeserializeAsync<MockGameServerControl>(
                context.Request.Body, LenientJson, context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            control = null;
        }

        if (control is null)
        {
            await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new ApiError(ApiErrorCodes.InvalidRequest, "请求体不是合法的 JSON。")).ConfigureAwait(false);
            return;
        }

        MockGameServerMode? newMode = null;
        if (control.Mode is not null)
        {
            if (!Enum.TryParse<MockGameServerMode>(control.Mode, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed)
                || int.TryParse(control.Mode, out _))
            {
                await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new ApiError(
                    ApiErrorCodes.InvalidRequest,
                    "mode 只能是 healthy、unauthorized、invalid、down。")).ConfigureAwait(false);
                return;
            }

            newMode = parsed;
        }

        if (control.PvfSha256 is { Length: 0 })
        {
            await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new ApiError(ApiErrorCodes.InvalidRequest, "pvfSha256 不能为空。")).ConfigureAwait(false);
            return;
        }

        lock (this.gate)
        {
            this.mode = newMode ?? this.mode;
            this.pvfSha256 = control.PvfSha256 ?? this.pvfSha256;
            this.registration = control.Registration ?? this.registration;
        }

        await WriteMockJsonAsync(context, StatusCodes.Status200OK, this.Snapshot()).ConfigureAwait(false);
    }

    private bool IsAuthorized(HttpContext context) =>
        string.Equals(context.Request.Headers.Authorization.ToString(), "Bearer " + this.options.Token, StringComparison.Ordinal);

    /// <summary>
    /// 在认证之前就回应的模式：<see cref="MockGameServerMode.RateLimited"/>、<see cref="MockGameServerMode.GateDisabled"/>，与服务端 gate 约定一致。
    /// <see cref="MockGameServerMode.NotReady"/> 与服务端一样在认证通过之后才回应，见 <see cref="NotReadyError"/>。
    /// </summary>
    private static (int StatusCode, ApiError Error)? ModeRefusal(MockGameServerMode mode) => mode switch
    {
        MockGameServerMode.RateLimited => (StatusCodes.Status429TooManyRequests, new ApiError("too_many_requests", "授权失败次数过多，请稍后重试。")),
        MockGameServerMode.GateDisabled => (StatusCodes.Status404NotFound, new ApiError("not_found", "接口不存在。")),
        _ => null,
    };

    private static Task WriteUnauthorizedAsync(HttpContext context) =>
        WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedError);

    private static async Task<(CredentialsBody? Body, bool Malformed)> ReadCredentialsAsync(HttpContext context)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<CredentialsBody>(
                context.Request.Body, LenientJson, context.RequestAborted).ConfigureAwait(false);
            return (body, body is null);
        }
        catch (JsonException)
        {
            return (null, true);
        }
    }

    /// <summary>接口约定内的响应用 <see cref="ContractJson.Options"/>（省略 null）。</summary>
    internal static Task WriteJsonAsync<T>(HttpContext context, int statusCode, T value) =>
        WriteJsonAsync(context, statusCode, value, ContractJson.Options);

    /// <summary><c>/mock/*</c> 控制接口的响应保留 null 字段，便于外部脚本读取。</summary>
    internal static Task WriteMockJsonAsync<T>(HttpContext context, int statusCode, T value) =>
        WriteJsonAsync(context, statusCode, value, LenientJson);

    private static Task WriteJsonAsync<T>(HttpContext context, int statusCode, T value, JsonSerializerOptions options)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(value, options, context.RequestAborted);
    }

    private sealed record CredentialsBody(string? LoginId, string? Password, string? OldPassword, string? NewPassword);

    private sealed record Account(string Password, string MId);
}
