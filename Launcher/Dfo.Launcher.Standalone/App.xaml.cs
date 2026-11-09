using System.Windows;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;
using Dfo.Launcher.Standalone.Hosting;
using Dfo.Launcher.Standalone.Preferences;
using Dfo.Launcher.Standalone.Preview;
using Dfo.Launcher.Standalone.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Dfo.Launcher.Standalone;

/// <summary>
/// 组装根。与联网版隔离的标识（单实例锁、WebView2 用户数据目录、偏好文件、配置文件）只经
/// <see cref="StandaloneIdentity"/> 取得，这里不拼接任何名称或路径。
/// </summary>
public partial class App : Application
{
    private readonly List<IDisposable> resources = [];
    private StandaloneShell? shell;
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

        var arguments = StandaloneArguments.Parse(e.Args);
        // 游戏目录就是程序所在目录：DNF.exe、Launcher.ini 与偏好文件都在这里。
        var gameDirectory = StandaloneArguments.GameDirectory;
        if (!arguments.IsPreview)
        {
            this.instance = SingleInstance.Acquire(StandaloneIdentity.MutexName(gameDirectory));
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
        if (arguments.PreviewScenario is { } scenario)
        {
            try
            {
                this.shell = StandalonePreview.Create(scenario, window);
            }
            catch (ArgumentException exception)
            {
                MessageBox.Show(exception.Message, "DNF Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
                this.Shutdown(1);
                return;
            }
        }
        else
        {
            var gate = new GateConnection();
            this.resources.Add(gate);
            this.shell = new StandaloneShell(
                StandaloneConfigurationSource.ForGameDirectory(gameDirectory),
                gate,
                JsonLauncherPreferencesStore.ForGameDirectory(gameDirectory),
                new GameLauncher(gameDirectory, TimeProvider.System, new SystemGameProcessStarter(), NullLauncherEventLog.Instance),
                window,
                NullLauncherEventLog.Instance);
        }

        services.AddSingleton(this.shell);
        var dataFolder = StandaloneIdentity.WebView2DataDirectory(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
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
    }
}
