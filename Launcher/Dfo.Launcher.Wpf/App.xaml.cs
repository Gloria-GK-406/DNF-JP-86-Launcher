using System.IO;
using System.Windows;
using Dfo.Launcher.Hosting;
using Dfo.Launcher.Updates;

namespace Dfo.Launcher.Wpf;

public partial class App : Application
{
    private LauncherSession? session;
    private SingleInstance? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var arguments = LauncherArguments.Parse(e.Args);
        var appDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var defaultGameDirectory = appDirectory.Name.Equals("wpf-compat", StringComparison.OrdinalIgnoreCase)
            && appDirectory.Parent is { Parent: { } root } parent
            && parent.Name.Equals("launcher", StringComparison.OrdinalIgnoreCase)
            ? root.FullName
            : appDirectory.FullName;
        var gameDirectory = arguments.ResolveGameDirectory(defaultGameDirectory);
        if (arguments.Preview is null)
        {
            this.instance = SingleInstance.Acquire(SingleInstance.GetName(gameDirectory), false, TimeSpan.Zero);
            if (this.instance is null)
            {
                MessageBox.Show("此游戏目录的登录器已在运行。", "DNF Launcher",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                this.Shutdown();
                return;
            }
        }

        var window = new WindowProxy();
        this.session = LauncherSession.Create(
            arguments, gameDirectory, window, UpdateTrust.FromAssembly(typeof(App).Assembly), enableSelfUpdate: false);
        var main = new MainWindow(this.session.Shell, this.session.Feed);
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
}
