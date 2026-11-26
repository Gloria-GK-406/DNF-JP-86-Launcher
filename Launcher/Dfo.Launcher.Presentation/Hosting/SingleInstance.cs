using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Dfo.Launcher.Hosting;

/// <summary>
/// 每个游戏目录只运行一个启动器（设计稿第 9.1 节"单实例"）。
/// 带 <c>--from-update</c> 的新实例由"立即重启"拉起，旧实例此时可能还没退出：最多等它 <see cref="FromUpdateWait"/>，
/// 等不到也照常运行——新版本必须启动并确认，不能因为锁被占用就退出，否则会白白计入一次 attempts。
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public static readonly TimeSpan FromUpdateWait = TimeSpan.FromSeconds(10);

    private readonly Mutex mutex;
    private bool owned;

    private SingleInstance(Mutex mutex, bool owned)
    {
        this.mutex = mutex;
        this.owned = owned;
    }

    /// <summary>拿到了锁；为 false 时只可能是 <c>--from-update</c> 等待超时后照常运行。</summary>
    public bool Owned => this.owned;

    /// <summary>每个游戏目录一把锁，路径不区分大小写。</summary>
    public static string GetName(string gameDirectory)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory)).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..32];
        return $@"Local\DfoLauncher-{hash}";
    }

    /// <summary>
    /// 取锁。普通启动时锁被占用返回 null（调用者激活已有窗口后退出）；<paramref name="fromUpdate"/> 时最多等待
    /// <paramref name="wait"/>，等不到也返回一个未持有锁的实例，让启动继续。
    /// </summary>
    public static SingleInstance? Acquire(string name, bool fromUpdate, TimeSpan wait)
    {
        var mutex = new Mutex(false, name);
        bool owned;
        try
        {
            owned = mutex.WaitOne(fromUpdate ? wait : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // 旧实例没有正常释放就退出了：锁已归我们。
            owned = true;
        }

        if (owned || fromUpdate)
        {
            return new SingleInstance(mutex, owned);
        }

        mutex.Dispose();
        return null;
    }

    /// <summary>把同名进程（另一个启动器）的窗口带到前台；尽力而为。</summary>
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
