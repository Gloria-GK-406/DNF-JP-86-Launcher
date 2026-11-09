using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Dfo.Launcher.Standalone.Hosting;

/// <summary>每个游戏目录只运行一个单机启动器；锁名见 <see cref="StandaloneIdentity.MutexName"/>。</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private bool owned = true;

    private SingleInstance(Mutex mutex)
    {
        this.mutex = mutex;
    }

    /// <summary>取锁；锁被占用时返回 null（调用者激活已有窗口后退出）。</summary>
    public static SingleInstance? Acquire(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var mutex = new Mutex(false, name);
        bool owned;
        try
        {
            owned = mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // 旧实例没有正常释放就退出了：锁已归我们。
            owned = true;
        }

        if (owned)
        {
            return new SingleInstance(mutex);
        }

        mutex.Dispose();
        return null;
    }

    /// <summary>把同名进程（另一个单机启动器）的窗口带到前台；尽力而为。</summary>
    public static void ActivateOtherInstance()
    {
        using var current = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                if (process.Id == current.Id || process.MainWindowHandle == IntPtr.Zero)
                {
                    continue;
                }

                const int SwRestore = 9;
                _ = ShowWindow(process.MainWindowHandle, SwRestore);
                _ = SetForegroundWindow(process.MainWindowHandle);
                return;
            }
        }
    }

    /// <summary>必须在取锁的线程上调用（互斥体归线程所有）。</summary>
    public void Dispose()
    {
        if (this.owned)
        {
            this.owned = false;
            this.mutex.ReleaseMutex();
        }

        this.mutex.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
