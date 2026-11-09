using Bunit;
using Dfo.Launcher.Standalone.Components;
using Dfo.Launcher.Standalone.Hosting;
using Dfo.Launcher.Standalone.Preview;
using Dfo.Launcher.Standalone.Shell;
using Dfo.Launcher.Standalone.Tests.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Launcher.Standalone.Tests.Preview;

/// <summary><c>--preview</c> 的每个场景都用真实界面渲染：能起来、显示该场景的状态、没有 RQ-009 排除的内容。</summary>
public sealed class PreviewScenarioTests
{
    [Fact]
    public void The_scenarios_are_ready_token_offline_and_config()
    {
        Assert.Equal(["ready", "token", "offline", "config"], StandalonePreview.Scenarios);
    }

    [Theory]
    [InlineData("")]
    [InlineData("update")]
    [InlineData("READY")]
    public void An_unknown_scenario_is_rejected(string scenario)
    {
        Assert.Throws<ArgumentException>(() => StandalonePreview.Create(scenario));
    }

    [Theory]
    [InlineData("ready", "服务器正常", "ok", null, true)]
    [InlineData("token", "token 错误", "bad", "Launcher.ini 中的 Token 与服务端不一致", false)]
    [InlineData("offline", "无法连接", "warn", "无法连接服务器，请检查网络后重试。", false)]
    [InlineData("config", "配置错误", "bad", "Launcher.ini 缺少 Token。", false)]
    public void Every_scenario_renders_its_state(string scenario, string capsule, string css, string? prompt, bool canStart)
    {
        using var shell = StandalonePreview.Create(scenario);
        using var context = new BunitContext();
        context.Services.AddSingleton(shell);
        var app = context.Render<LauncherApp>();

        PreviewAssert.Rendered(app, scenario, capsule, css, prompt, canStart);
    }
}

/// <summary>预览不读写游戏目录中的 <c>Launcher.ini</c> 与偏好文件，也不在那里新建文件。</summary>
[Collection(GameDirectoryCollection.Name)]
public sealed class PreviewFileIsolationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dfo-standalone-preview-" + Guid.NewGuid().ToString("N"));

    public PreviewFileIsolationTests()
    {
        Directory.CreateDirectory(this.directory);
    }

    public void Dispose()
    {
        Directory.Delete(this.directory, recursive: true);
    }

    [Fact]
    public async Task Preview_neither_reads_nor_writes_the_configuration_and_preferences_files()
    {
        var ini = Path.Combine(this.directory, StandaloneIdentity.ConfigurationFileName);
        var preferences = Path.Combine(this.directory, StandaloneIdentity.PreferencesFileName);
        File.WriteAllText(ini, $"[Launcher]\nBaseUrl=http://127.0.0.1:1/\nToken={TestTokens.Create()}\n");
        File.WriteAllText(preferences, """{"loginId":"someone-else","password":"kept-secret","remember":true}""");
        var before = Snapshot(this.directory);
        var programIni = Path.Combine(AppContext.BaseDirectory, StandaloneIdentity.ConfigurationFileName);
        var programPreferences = Path.Combine(AppContext.BaseDirectory, StandaloneIdentity.PreferencesFileName);
        Assert.False(File.Exists(programIni));
        Assert.False(File.Exists(programPreferences));
        var workingDirectory = Environment.CurrentDirectory;

        // 相对路径会落到这个目录；两个文件独占打开，预览若去读或写，必然失败并改变界面（配置错误、账号不是预览账号）。
        Environment.CurrentDirectory = this.directory;
        try
        {
            using var iniLock = new FileStream(ini, FileMode.Open, FileAccess.Read, FileShare.None);
            using var preferencesLock = new FileStream(preferences, FileMode.Open, FileAccess.Read, FileShare.None);
            foreach (var (scenario, capsule, css, prompt, canStart) in new (string, string, string, string?, bool)[]
            {
                ("ready", "服务器正常", "ok", null, true),
                ("token", "token 错误", "bad", "Launcher.ini 中的 Token 与服务端不一致", false),
                ("offline", "无法连接", "warn", "无法连接服务器，请检查网络后重试。", false),
                ("config", "配置错误", "bad", "Launcher.ini 缺少 Token。", false),
            })
            {
                using var shell = StandalonePreview.Create(scenario);
                using var context = new BunitContext();
                context.Services.AddSingleton(shell);
                var app = context.Render<LauncherApp>();

                PreviewAssert.Rendered(app, scenario, capsule, css, prompt, canStart);
                if (scenario == "ready")
                {
                    // 开始游戏会保存偏好：也只写在内存里。
                    await app.InvokeAsync(() => app.Find(".primary").Click());
                    app.WaitForAssertion(() => Assert.Equal("游戏运行中", app.Find(".pl b").TextContent), TimeSpan.FromSeconds(10));
                }
            }
        }
        finally
        {
            Environment.CurrentDirectory = workingDirectory;
        }

        Assert.Equal(before, Snapshot(this.directory));
        Assert.False(File.Exists(programIni));
        Assert.False(File.Exists(programPreferences));
    }

    /// <summary>目录中每个文件的名称、内容哈希、创建与修改时间。</summary>
    private static IReadOnlyList<string> Snapshot(string path) =>
        Directory.EnumerateFiles(path)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(file => string.Join(
                '|',
                Path.GetFileName(file),
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))),
                File.GetCreationTimeUtc(file).Ticks,
                File.GetLastWriteTimeUtc(file).Ticks))
            .ToList();
}

/// <summary>改动进程当前目录的用例不与其他用例并行。</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GameDirectoryCollection
{
    public const string Name = "Game directory";
}

internal static class PreviewAssert
{
    /// <summary>预览的假实现有延迟，各组件分别重绘：整组断言一起等到成立。</summary>
    public static void Rendered(IRenderedComponent<LauncherApp> app, string scenario, string capsule, string css, string? prompt, bool canStart)
    {
        app.WaitForAssertion(
            () =>
            {
                Assert.Equal(capsule, app.Find(".srv span").TextContent);
                Assert.Equal(css, app.Find(".srv").GetAttribute("data-s"));
                Assert.Equal(capsule, app.Find(".pl b").TextContent);
                Assert.Equal(prompt, app.FindAll(".sub span").SingleOrDefault()?.TextContent);
                Assert.Equal(prompt is null ? 0 : 1, app.FindAll(".sub button").Count);
                var primary = app.Find(".primary");
                Assert.Equal("开始游戏", primary.TextContent);
                Assert.Equal(!canStart, primary.HasAttribute("disabled"));
                if (scenario == "ready")
                {
                    Assert.Equal("player", app.Find(".who b").TextContent);
                    Assert.Equal("已记住账号和密码", app.Find(".who small").TextContent);
                }
                else
                {
                    Assert.Equal("账号登录", app.Find(".acct h2").TextContent);
                }
            },
            TimeSpan.FromSeconds(10));

        Excluded.AssertNone(app);
    }
}
