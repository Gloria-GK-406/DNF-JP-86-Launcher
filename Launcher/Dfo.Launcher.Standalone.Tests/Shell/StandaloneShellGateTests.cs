using System.Text.Json;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;
using Dfo.Launcher.Standalone.Shell;
using Dfo.Launcher.Standalone.Tests.Gate;
using Microsoft.AspNetCore.Http;

namespace Dfo.Launcher.Standalone.Tests.Shell;

/// <summary>
/// Shell 接真实的 <see cref="StandaloneConfigurationSource"/>（临时游戏目录中的 <c>Launcher.ini</c>）、
/// 真实的 <see cref="GateConnection"/> 与本地 Kestrel 对端：核对状态码到界面文字的映射、只改 token 的重试，
/// 以及界面文字中不出现 token。
/// </summary>
public sealed class StandaloneShellGateTests : IDisposable
{
    private const string StatusPath = "/api/gate/v1/status";
    private const string RegisterPath = "/api/gate/v1/register";
    private const string LoginPath = "/api/gate/v1/login";

    private readonly string gameDirectory = Path.Combine(Path.GetTempPath(), $"dfo-standalone-shell-{Guid.NewGuid():N}");

    public StandaloneShellGateTests() => Directory.CreateDirectory(this.gameDirectory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.gameDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    public static TheoryData<string, ServerState, string, string?> StatusResponses => new()
    {
        { "200", ServerState.Ready, "服务器正常", null },
        { "200-invalid", ServerState.InvalidResponse, "服务器异常", "服务器响应无法识别" },
        { "401", ServerState.TokenRejected, "token 错误", "Launcher.ini 中的 Token 与服务端不一致" },
        { "429", ServerState.TokenRejected, "token 错误", "Launcher.ini 中的 Token 与服务端不一致" },
        { "404", ServerState.GateDisabled, "服务器不可用", "服务端未启用 gate 接口或地址不对" },
        { "503", ServerState.NotReady, "服务器不可用", "服务器暂不可用" },
        { "302", ServerState.InvalidResponse, "服务器异常", "服务器响应无法识别" },
        { "500", ServerState.InvalidResponse, "服务器异常", "服务器响应无法识别" },
        { "418", ServerState.InvalidResponse, "服务器异常", "服务器响应无法识别" },
        { "refused", ServerState.Unreachable, "无法连接", GateClientMessages.NetworkError },
        { "timeout", ServerState.Unreachable, "无法连接", GateClientMessages.Timeout },
    };

    [Theory]
    [MemberData(nameof(StatusResponses))]
    public async Task Status_responses_reach_the_capsule_and_prompt_of_the_spec(string response, ServerState state, string capsule, string? prompt)
    {
        var token = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(response switch
        {
            "200" => ScriptedServer.Respond(200, ScriptedServer.StatusJson()),
            "200-invalid" => ScriptedServer.Respond(200, """{"version":"x"}"""),
            "401" => ScriptedServer.Respond(401, """{"code":"unauthorized","message":"token 缺失或不匹配。"}"""),
            "429" => ScriptedServer.Respond(429, """{"code":"too_many_requests","message":"失败次数过多。"}"""),
            "404" => ScriptedServer.Respond(404),
            "503" => ScriptedServer.Respond(503, """{"code":"service_unavailable","message":"未就绪。"}"""),
            "302" => ScriptedServer.Redirect(302),
            "500" => ScriptedServer.Respond(500, """{"code":"internal_error","message":"服务端给出的原文。"}"""),
            "418" => ScriptedServer.Respond(418),
            "timeout" => ScriptedServer.Hang(),
            _ => ScriptedServer.Respond(200, ScriptedServer.StatusJson()),
        });
        var baseUrl = response == "refused" ? Ports.ClosedLoopback() : server.BaseUri;
        this.WriteIni(baseUrl, token);
        // Windows 上连接被拒要重试约 2 秒才报错，所以只有挂起用例用 1 秒超时。
        var timeout = TimeSpan.FromSeconds(response == "timeout" ? 1 : 5);
        using var connection = new GateConnection(configuration => GateClientFactory.Create(configuration, timeout));
        using var shell = this.CreateShell(connection, new FakeGameLauncher(), out _);

        await shell.InitializeAsync();

        Assert.Equal(state, shell.Server);
        Assert.Equal(capsule, shell.ServerLabel);
        Assert.Equal(prompt, shell.ServerMessage);
        AssertNoToken(shell, token);
    }

    [Fact]
    public async Task Fixing_only_the_token_and_retrying_uses_the_new_token()
    {
        var oldToken = TestTokens.Create();
        var newToken = TestTokens.Create();
        await using var server = await ScriptedServer.StartAsync(context =>
            context.Request.Headers.Authorization.ToString() == "Bearer " + newToken
                ? ScriptedServer.Respond(200, ScriptedServer.StatusJson())(context)
                : ScriptedServer.Respond(401, """{"code":"unauthorized","message":"token 缺失或不匹配。"}""")(context));
        this.WriteIni(server.BaseUri, oldToken);
        using var connection = new GateConnection();
        using var shell = this.CreateShell(connection, new FakeGameLauncher(), out _);

        await shell.InitializeAsync();
        Assert.Equal(ServerState.TokenRejected, shell.Server);

        this.WriteIni(server.BaseUri, newToken);
        await shell.RetryAsync();

        Assert.Equal(ServerState.Ready, shell.Server);
        Assert.Equal(["Bearer " + oldToken, "Bearer " + newToken], server.Requests.Select(request => request.Authorization));
    }

    [Fact]
    public async Task No_text_the_shell_shows_ever_contains_the_token()
    {
        var token = TestTokens.Create();
        var responses = new Dictionary<string, Func<HttpContext, Task>>(StringComparer.Ordinal)
        {
            [StatusPath] = ScriptedServer.Respond(200, ScriptedServer.StatusJson()),
            [RegisterPath] = ScriptedServer.Respond(201, """{"loginId":"newbie"}"""),
            [LoginPath] = ScriptedServer.Respond(200, LoginJson()),
        };
        await using var server = await ScriptedServer.StartAsync(context =>
            responses.TryGetValue(context.Request.Path.Value ?? string.Empty, out var respond)
                ? respond(context)
                : ScriptedServer.Respond(404)(context));
        var game = new FakeGameLauncher();
        using var connection = new GateConnection(configuration => GateClientFactory.Create(configuration, TimeSpan.FromSeconds(5)));

        // 配置错误：ini 中有 token，但缺 BaseUrl。
        File.WriteAllText(this.IniPath, $"[Launcher]\nToken={token}\n");
        using var shell = this.CreateShell(connection, game, out var log);
        await shell.InitializeAsync();
        Assert.Equal(ServerState.ConfigError, shell.Server);
        Check();

        this.WriteIni(server.BaseUri, token);
        foreach (var (status, body, expected) in new (int, string?, ServerState)[]
        {
            (401, """{"code":"unauthorized","message":"token 缺失或不匹配。"}""", ServerState.TokenRejected),
            (404, null, ServerState.GateDisabled),
            (503, """{"code":"service_unavailable","message":"未就绪。"}""", ServerState.NotReady),
            (500, """{"code":"internal_error","message":"内部错误。"}""", ServerState.InvalidResponse),
            (200, ScriptedServer.StatusJson(), ServerState.Ready),
        })
        {
            responses[StatusPath] = ScriptedServer.Respond(status, body);
            await shell.RetryAsync();
            Assert.Equal(expected, shell.Server);
            Check();
        }

        // 注册的各种失败，再成功。
        foreach (var (status, body) in new (int, string)[]
        {
            (409, """{"code":"account_exists","message":"账号已存在。"}"""),
            (400, """{"code":"invalid_request","message":"请求字段无效。","fieldErrors":{"loginId":"账号格式不对。"}}"""),
            (500, """{"code":"internal_error","message":"内部错误。"}"""),
            (401, """{"code":"unauthorized","message":"token 缺失或不匹配。"}"""),
            (201, """{"loginId":"newbie"}"""),
        })
        {
            await shell.RetryAsync();
            shell.ShowRegister();
            Assert.Equal(AccountForm.Register, shell.Form);
            responses[RegisterPath] = ScriptedServer.Respond(status, body);
            await shell.RegisterAsync("newbie", "secret-1", "secret-1");
            Check();
        }

        Assert.Equal("账号注册成功，请登录。", shell.AccountNotice);

        // 登录的各种失败、启动失败，再成功。
        game.Result = new GameLaunchResult(false, "game_not_found", "游戏目录中未找到 DNF.exe。");
        foreach (var (status, body) in new (int, string)[]
        {
            (401, """{"code":"invalid_credentials","message":"账号或密码错误。"}"""),
            (401, """{"code":"unauthorized","message":"token 缺失或不匹配。"}"""),
            (500, """{"code":"internal_error","message":"内部错误。"}"""),
            (200, LoginJson()),
        })
        {
            await shell.RetryAsync();
            shell.SignIn("newbie", "secret-1", remember: true);
            Assert.True(shell.CanStart);
            responses[LoginPath] = ScriptedServer.Respond(status, body);
            await shell.StartGameAsync();
            Check();
        }

        Assert.Equal("游戏目录中未找到 DNF.exe。", shell.LaunchError);
        game.Result = new GameLaunchResult(true, Exited: new TaskCompletionSource().Task);
        await shell.StartGameAsync();
        Assert.Equal(GameRunState.Running, shell.Run);
        Check();

        // 不可达。
        this.WriteIni(Ports.ClosedLoopback(), token);
        await shell.RetryAsync();
        Assert.Equal(ServerState.Unreachable, shell.Server);
        Check();

        void Check()
        {
            AssertNoToken(shell, token);
            Assert.All(log.Events, entry => Assert.DoesNotContain(token, entry, StringComparison.Ordinal));
        }
    }

    private string IniPath => Path.Combine(this.gameDirectory, "Launcher.ini");

    private static void AssertNoToken(StandaloneShell shell, string token)
    {
        var texts = ShellHarness.VisibleTexts(shell);
        Assert.Superset(
            new HashSet<string>(["ServerLabel", "ServerMessage", "LoginId", "AccountNotice", "AccountError", "FieldErrors", "LaunchError"]),
            new HashSet<string>(texts.Keys));
        foreach (var (name, values) in texts)
        {
            Assert.All(values, value => Assert.False(value.Contains(token, StringComparison.Ordinal), $"{name} 含 token。"));
        }
    }

    private static string LoginJson() =>
        JsonSerializer.Serialize(new
        {
            mId = "100001",
            ticket = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)),
            expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(3),
            channel = new { host = "127.0.0.1", port = 7001 },
        });

    private void WriteIni(Uri baseUrl, string token) => File.WriteAllText(this.IniPath, ShellHarness.Ini(baseUrl, token));

    private StandaloneShell CreateShell(IGateConnection connection, IGameLauncher game, out RecordingEventLog log)
    {
        log = new RecordingEventLog();
        return new StandaloneShell(
            StandaloneConfigurationSource.ForGameDirectory(this.gameDirectory),
            connection,
            new MemoryPreferencesStore(),
            game,
            new FakeWindow(),
            log,
            new ManualTimeProvider());
    }
}
