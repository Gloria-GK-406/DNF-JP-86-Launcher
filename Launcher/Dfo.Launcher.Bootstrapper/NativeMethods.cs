using System.Runtime.InteropServices;

namespace Dfo.Launcher.Bootstrapper;

internal static partial class NativeMethods
{
    private const uint MessageBoxOk = 0x0;
    private const uint MessageBoxIconError = 0x10;

    /// <summary>引导器没有窗口，出错时用系统消息框提示。</summary>
    public static void ShowError(string caption, string text) =>
        _ = MessageBoxW(IntPtr.Zero, text, caption, MessageBoxOk | MessageBoxIconError);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
