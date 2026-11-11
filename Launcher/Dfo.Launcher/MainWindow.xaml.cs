using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Dfo.Launcher.Components;
using Dfo.Launcher.Shell;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Wpf;

namespace Dfo.Launcher;

/// <summary>
/// WPF only hosts: a frameless window, its native chrome and the BlazorWebView. All UI is Razor
/// (Document/LauncherV2-Design.md section 9.1).
/// </summary>
public partial class MainWindow : Window, ILauncherWindow
{
    /// <summary>The page is laid out for this logical size and zoomed down to fit smaller screens.</summary>
    private const double DesignWidth = 1280;
    private const double DesignHeight = 720;

    private readonly double scale;

    public MainWindow(IServiceProvider services, string webViewDataFolder)
    {
        this.InitializeComponent();
        var area = SystemParameters.WorkArea;
        this.scale = Math.Min(1, Math.Min((area.Width - 32) / DesignWidth, (area.Height - 32) / DesignHeight));
        this.Width = DesignWidth * this.scale;
        this.Height = DesignHeight * this.scale;

        this.WebView.Services = services;
        this.WebView.RootComponents.Add(new RootComponent
        {
            Selector = "#app",
            ComponentType = typeof(LauncherApp),
        });
        this.WebView.BlazorWebViewInitializing += (_, e) => e.UserDataFolder = webViewDataFolder;
        this.WebView.BlazorWebViewInitialized += this.OnWebViewInitialized;
        this.SourceInitialized += (_, _) => UseRoundedCorners(new WindowInteropHelper(this).Handle);
    }

    public void Minimize() => this.Dispatcher.Invoke(() => this.WindowState = WindowState.Minimized);

    public void Restore() => this.Dispatcher.Invoke(() =>
    {
        this.WindowState = WindowState.Normal;
        this.Activate();
    });

    void ILauncherWindow.Close() => this.Dispatcher.BeginInvoke(this.Close);

    public void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
        }
    }

    private void OnWebViewInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
        var settings = e.WebView.CoreWebView2.Settings;
        // CSS app-region: drag on the top bar moves the frameless window.
        settings.IsNonClientRegionSupportEnabled = true;
        settings.IsZoomControlEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsPinchZoomEnabled = false;
#if !DEBUG
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDevToolsEnabled = false;
#endif
        e.WebView.ZoomFactor = this.scale;
    }

    private static void UseRoundedCorners(IntPtr handle)
    {
        const int DwmwaWindowCornerPreference = 33;
        var round = 2;
        // Windows 10 has no such attribute; the call fails harmlessly there.
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref round, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
