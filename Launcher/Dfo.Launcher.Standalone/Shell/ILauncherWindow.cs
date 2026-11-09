namespace Dfo.Launcher.Standalone.Shell;

/// <summary>Shell 需要的宿主窗口操作，由 WPF 窗口实现。</summary>
public interface ILauncherWindow
{
    void Minimize();

    void Restore();

    void Close();
}
