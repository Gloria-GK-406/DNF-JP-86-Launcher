using System.IO;
using System.Net.Http;
using System.Windows;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Content;
using Dfo.Launcher.Gateway;
using Dfo.Launcher.Hosting;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Preview;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.SelfUpdate;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Dfo.Launcher;

public partial class App : Application
{
    private readonly List<IDisposable> resources = [];
    private LauncherShell? shell;
    private SingleInstance? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!HasWebView2Runtime())
        {
            MessageBox.Show(
                "启动器需要 Microsoft Edge WebView2 运行时。\n请安装后重新打开启动器：\nhttps://developer.microsoft.com/microsoft-edge/webview2/",
                "DNF Launcher",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            this.Shutdown(1);
            return;
        }

        var arguments = LauncherArguments.Parse(e.Args);
        // 经引导器启动时程序在 launcher/app-<v>/ 下，Launcher.ini、DNF.exe、.dnfupdate/ 与设置文件都在游戏目录。
        var gameDirectory = arguments.ResolveGameDirectory(AppContext.BaseDirectory);
        if (arguments.Preview is null)
        {
            this.instance = SingleInstance.Acquire(
                SingleInstance.GetName(gameDirectory),
                arguments.FromUpdate,
                SingleInstance.FromUpdateWait);
            if (this.instance is null)
            {
                SingleInstance.ActivateOtherInstance();
                this.Shutdown(0);
                return;
            }
        }

        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        var window = new WindowProxy();
        ILauncherContentFeed feed;
        if (arguments.Preview is { } preview)
        {
            var environment = PreviewServices.Create(preview, gameDirectory, window);
            this.resources.Add(environment.Resources);
            this.shell = environment.Shell;
            feed = environment.Feed;
        }
        else
        {
            var configuration = new LauncherConfigurationFileSource(Path.Combine(gameDirectory, "Launcher.ini"));
            var gateway = new GatewayConnection(configuration, baseUrl => GatewayClient.Create(baseUrl));
            // 对象按原始字节校验与续传：不开启自动解压。
            var cdn = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.None });
            this.resources.Add(gateway);
            this.resources.Add(cdn);
            var trust = UpdateTrust.FromAssembly(typeof(App).Assembly);
            feed = new GatewayContentFeed(gateway);
            this.shell = new LauncherShell(
                gameDirectory,
                configuration,
                gateway,
                new ContentUpdates(new ContentUpdater(gameDirectory, gateway, trust, cdn)),
                new SelfUpdates(new LauncherSelfUpdater(gateway, trust, gameDirectory, cdn)),
                new JsonLauncherPreferencesStore(Path.Combine(gameDirectory, JsonLauncherPreferencesStore.FileName)),
                new JsonLauncherSettingsStore(Path.Combine(gameDirectory, JsonLauncherSettingsStore.FileName)),
                new GameLauncher(gameDirectory, TimeProvider.System, new SystemGameProcessStarter(), NullLauncherEventLog.Instance),
                window,
                NullLauncherEventLog.Instance);
        }

        services.AddSingleton(feed);
        services.AddSingleton(this.shell);
        var dataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DfoLauncher",
            "WebView2");
        var main = new MainWindow(services.BuildServiceProvider(), dataFolder);
        window.Target = main;
        this.MainWindow = main;
        main.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        this.shell?.Dispose();
        foreach (var resource in this.resources)
        {
            resource.Dispose();
        }

        this.instance?.Dispose();
        base.OnExit(e);
    }

    private static bool HasWebView2Runtime()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Lets the shell be built before the window that implements its window operations.</summary>
    private sealed class WindowProxy : ILauncherWindow
    {
        public ILauncherWindow? Target { get; set; }

        public void Minimize() => this.Target?.Minimize();

        public void Restore() => this.Target?.Restore();

        public void Close() => this.Target?.Close();

        public void OpenFolder(string path) => this.Target?.OpenFolder(path);
    }
}
