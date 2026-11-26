using System.IO;
using System.Windows;
using Dfo.Launcher.Hosting;
using Dfo.Launcher.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Dfo.Launcher;

public partial class App : Application
{
    private LauncherSession? session;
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
        this.session = LauncherSession.Create(
            arguments, gameDirectory, window, UpdateTrust.FromAssembly(typeof(App).Assembly), enableSelfUpdate: true);
        services.AddSingleton(this.session.Feed);
        services.AddSingleton(this.session.Shell);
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
        this.session?.Dispose();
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
}
