using System.IO;
using System.Windows;
using Dfo.Launcher.Api;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Content;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Preview;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Dfo.Launcher;

public partial class App : Application
{
    private LauncherShell? shell;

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

        var directory = AppContext.BaseDirectory;
        var preview = PreviewOptions.Parse(e.Args);
        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        var window = new WindowProxy();
        if (preview is null)
        {
            services.AddSingleton<ILauncherContentFeed, EmptyLauncherContentFeed>();
            this.shell = new LauncherShell(
                directory,
                new LauncherConfigurationFileSource(Path.Combine(directory, "Launcher.ini")),
                new LauncherApiClientFactory(),
                new JsonLauncherPreferencesStore(JsonLauncherPreferencesStore.DefaultPath),
                new JsonLauncherSettingsStore(JsonLauncherSettingsStore.DefaultPath),
                new GameLauncher(directory, TimeProvider.System, new SystemGameProcessStarter(), NullLauncherEventLog.Instance),
                new NotConfiguredUpdateService(),
                window,
                NullLauncherEventLog.Instance);
        }
        else
        {
            services.AddSingleton<ILauncherContentFeed, PreviewContentFeed>();
            this.shell = PreviewServices.CreateShell(preview, directory, window);
        }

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
