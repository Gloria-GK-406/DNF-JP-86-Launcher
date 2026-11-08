using Dfo.Launcher.Api;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Content;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;

namespace Dfo.Launcher.Preview;

/// <summary>
/// <c>--preview[=scenario]</c>: runs the real UI against in-memory fakes and sample content, so the
/// layout can be reviewed without a server. Nothing is read from or written to disk, and no game starts.
/// Scenarios: <c>ready</c> (default), <c>update</c>, <c>downloading</c>, <c>offline</c>, <c>banner</c>.
/// </summary>
public sealed record PreviewOptions(string Scenario)
{
    private const string Prefix = "--preview";

    public static PreviewOptions? Parse(IEnumerable<string> arguments)
    {
        foreach (var argument in arguments)
        {
            if (string.Equals(argument, Prefix, StringComparison.OrdinalIgnoreCase))
            {
                return new("ready");
            }

            if (argument.StartsWith(Prefix + "=", StringComparison.OrdinalIgnoreCase))
            {
                return new(argument[(Prefix.Length + 1)..].Trim().ToLowerInvariant());
            }
        }

        return null;
    }
}

public static class PreviewServices
{
    public static LauncherShell CreateShell(PreviewOptions options, string directory, ILauncherWindow window) =>
        new(
            directory,
            new FixedConfigurationSource(),
            new PreviewApiClientFactory(options.Scenario != "offline"),
            new MemoryPreferencesStore(),
            new MemorySettingsStore(),
            new PreviewGameLauncher(),
            new PreviewUpdateService(options.Scenario),
            window,
            NullLauncherEventLog.Instance);

    private sealed class FixedConfigurationSource : ILauncherConfigurationSource
    {
        public LauncherConfiguration Read() => new(new Uri("http://127.0.0.1:8080/"));
    }

    private sealed class PreviewApiClientFactory(bool online) : ILauncherApiClientFactory
    {
        public ILauncherApiClient Create(Uri baseUrl) => new PreviewApiClient(online);
    }

    private sealed class PreviewApiClient(bool online) : ILauncherApiClient
    {
        public async Task<LauncherApiResult<LauncherBootstrap>> GetBootstrapAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(600, cancellationToken);
            return online
                ? new(new LauncherBootstrap("1", "ready", true))
                : new(null, "network_error", "无法连接服务器，请检查网络后重试。");
        }

        public async Task<LauncherApiResult<string>> RegisterAsync(
            string loginId, string password, CancellationToken cancellationToken)
        {
            await Task.Delay(500, cancellationToken);
            return loginId.Length < 4
                ? new(null, "invalid_request", "请求字段无效。",
                    new Dictionary<string, string> { ["loginId"] = "账号至少 4 个字符。" })
                : new(loginId);
        }

        public async Task<LauncherApiResult<LauncherLogin>> LoginAsync(
            string loginId, string password, CancellationToken cancellationToken)
        {
            await Task.Delay(500, cancellationToken);
            return password == "wrong"
                ? new(null, "invalid_credentials", "账号或密码错误。")
                : new(new LauncherLogin(
                    "100000",
                    new string('0', 32),
                    DateTimeOffset.UtcNow.AddMinutes(3),
                    new LauncherChannelEndpoint("127.0.0.1", 7001)));
        }

        public void Dispose() { }
    }

    /// <summary>Pretends the game runs for five seconds.</summary>
    private sealed class PreviewGameLauncher : IGameLauncher
    {
        public GameLaunchResult Launch(LauncherLogin login) => new(true, Exited: Task.Delay(5000));
    }

    private sealed class PreviewUpdateService(string scenario) : IUpdateService
    {
        public async ValueTask<UpdateSnapshot> CheckAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(300, cancellationToken);
            const long total = 412_600_000;
            return scenario switch
            {
                "update" => new(new(ContentUpdateKind.UpdateAvailable, "0.2.12", "0.2.13", total, TotalFiles: 37)),
                "downloading" => new(new(
                    ContentUpdateKind.Downloading, "0.2.12", "0.2.13", total, 152_700_000, 37, 13, 18_400_000,
                    "ImagePacks2/sprite_character_swordman.NPK")),
                "banner" => new(new(ContentUpdateKind.UpToDate, "0.2.13"), "1.4.0"),
                _ => new(new(ContentUpdateKind.UpToDate, "0.2.13")),
            };
        }
    }

    private sealed class MemoryPreferencesStore : ILauncherPreferencesStore
    {
        private LauncherPreferences saved = LauncherPreferences.Empty;

        public ValueTask<LauncherPreferences> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.saved);

        public ValueTask SaveAsync(LauncherPreferences preferences, CancellationToken cancellationToken)
        {
            this.saved = preferences;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MemorySettingsStore : ILauncherSettingsStore
    {
        private LauncherSettings saved = new(AfterLaunchBehavior.KeepOpen);

        public ValueTask<LauncherSettings> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(this.saved);

        public ValueTask SaveAsync(LauncherSettings settings, CancellationToken cancellationToken)
        {
            this.saved = settings;
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Sample announcements and changelog, clearly marked as samples.</summary>
public sealed class PreviewContentFeed : ILauncherContentFeed
{
    public ValueTask<IReadOnlyList<NewsItem>> GetNewsAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<NewsItem>>(
        [
            new(NewsKind.Update, "【示例】0.2.13 组队修正与掉落活动", "循环任务队员绑定修复，掉落倍率支持按地下城配置。", new(2026, 11, 12), true),
            new(NewsKind.Event, "【示例】周末掉落双倍", "11/15 – 11/16 全地下城史诗掉率 ×2。", new(2026, 11, 8), true),
            new(NewsKind.Maintenance, "【示例】11/12 例行维护", "10:00 – 12:00（JST），维护期间可预下载更新。", new(2026, 11, 10), true),
            new(NewsKind.Notice, "【示例】启动器 1.4.0 支持自动更新与文件修复", null, new(2026, 11, 6)),
        ]);

    public ValueTask<IReadOnlyList<ChangelogEntry>> GetChangelogAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<ChangelogEntry>>(
        [
            new("0.2.13", new(2026, 11, 12), ChangelogKind.Server, "【示例】组队修正与掉落活动",
            [
                new("新增", ["掉落活动支持按地下城配置抽取倍率", "维护期间启动器可预下载下一版本"]),
                new("修复", ["循环任务中队员无法绑定任务进度", "队长离开后队伍成员状态未刷新"]),
            ]),
            new("1.4.0", new(2026, 11, 10), ChangelogKind.Launcher, "【示例】启动器自动更新",
            [
                new("新增", ["启动器自更新：后台下载，重启生效", "游戏内容增量更新与断点续传"]),
                new("调整", ["全新界面布局：整窗主视觉、底部操作栏"]),
            ]),
            new("0.2.11-c", new(2026, 10, 28), ChangelogKind.Client, "【示例】客户端资源更新",
            [
                new("调整", ["替换部分界面贴图"]),
                new("修复", ["Script.pvf 中两件装备描述错字"]),
            ]),
        ]);
}
