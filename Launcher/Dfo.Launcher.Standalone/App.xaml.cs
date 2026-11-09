using System.Windows;

namespace Dfo.Launcher.Standalone;

/// <summary>空壳：界面与组装在 TASK-04 接入，现在启动后立即退出。</summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        this.Shutdown(0);
    }
}
