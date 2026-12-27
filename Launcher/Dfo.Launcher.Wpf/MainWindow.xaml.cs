using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Dfo.Launcher.Components;
using Dfo.Launcher.Content;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;

namespace Dfo.Launcher.Wpf;

public partial class MainWindow : Window, ILauncherWindow
{
    private static readonly string LauncherVersion =
        (typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "1.0.0").Split('+')[0];

    private readonly LauncherShell shell;
    private readonly ILauncherContentFeed feed;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer carousel = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly IReadOnlyList<Choice<long>> rates;
    private readonly IReadOnlyList<Choice<AfterLaunchBehavior>> behaviors;
    private IReadOnlyList<NewsItem>? news;
    private NewsItem[] featured = [];
    private NewsItem? openedNews;
    private NewsKind selectedNews = NewsKind.Notice;
    private ShellViewState state = null!;
    private ContentPromptKind? visiblePrompt;
    private IInputElement? overlayReturnFocus;
    private (bool SignedIn, AccountForm Form)? shownAccount;
    private bool shownRemember;
    private int slide;
    private int refreshPosted;
    private bool loadingNews;
    private bool loadingLog;
    private bool loadedLog;
    private bool closed;

    public MainWindow(LauncherShell shell, ILauncherContentFeed feed)
    {
        this.shell = shell;
        this.feed = feed;
        this.InitializeComponent();
        var area = SystemParameters.WorkArea;
        var scale = Math.Clamp(Math.Min((area.Width - 32) / this.Width, (area.Height - 32) / this.Height), .1, 1);
        this.Width *= scale;
        this.Height *= scale;
        this.rates =
        [
            this.AddChoice(this.RateButtons, "不限", 0L, shell.SetDownloadRateLimitAsync),
            this.AddChoice(this.RateButtons, "10 MB/s", 10 * Format.BytesPerMegabyte, shell.SetDownloadRateLimitAsync),
            this.AddChoice(this.RateButtons, "5 MB/s", 5 * Format.BytesPerMegabyte, shell.SetDownloadRateLimitAsync),
            this.AddChoice(this.RateButtons, "2 MB/s", 2 * Format.BytesPerMegabyte, shell.SetDownloadRateLimitAsync),
        ];
        this.behaviors =
        [
            this.AddChoice(this.BehaviorButtons, "最小化启动器", AfterLaunchBehavior.Minimize, shell.SetAfterLaunchAsync),
            this.AddChoice(this.BehaviorButtons, "关闭启动器", AfterLaunchBehavior.Close, shell.SetAfterLaunchAsync),
            this.AddChoice(this.BehaviorButtons, "保持打开", AfterLaunchBehavior.KeepOpen, shell.SetAfterLaunchAsync),
        ];
        this.carousel.Tick += (_, _) => this.ShowSlide((this.slide + 1) % this.featured.Length);
        this.Loaded += this.Initialize;
        this.SourceInitialized += (_, _) =>
        {
            var preference = 2;
            _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref preference, sizeof(int));
        };
        shell.Changed += this.PostRefresh;
        this.Refresh();
        this.MarkSelected(this.HomeTab, this.LogTab, this.SettingsTab);
        this.MarkSelected(this.DownloadTab, this.GameTab, this.AboutTab);
        this.MarkSelected(this.NoticeTab, this.EventTab);
    }

    private async void Initialize(object sender, RoutedEventArgs e)
    {
        this.Loaded -= this.Initialize;
        try
        {
            await this.shell.InitializeAsync(this.lifetime.Token);
            if (!this.closed)
            {
                await this.LoadNewsAsync();
            }
        }
        catch (OperationCanceledException) when (this.closed)
        {
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        this.closed = true;
        this.shell.Changed -= this.PostRefresh;
        this.carousel.Stop();
        this.lifetime.Cancel();
        this.lifetime.Dispose();
        base.OnClosed(e);
    }

    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref this.refreshPosted, 1) == 0)
        {
            _ = this.Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref this.refreshPosted, 0);
                if (!this.closed)
                {
                    this.Refresh();
                }
            }), DispatcherPriority.Background);
        }
    }

    private void Refresh()
    {
        this.state = new ShellViewState(this.shell, LauncherVersion, this.HomePage.IsVisible);
        this.DataContext = this.state;
        var account = (this.shell.IsSignedIn, this.shell.Form);
        if (this.shownAccount != account)
        {
            this.shownAccount = account;
            this.OldPassword.Clear();
            this.AccountId.Text = this.shell.LoginId;
            this.Password.Clear();
            this.ConfirmPassword.Clear();
            this.RememberAccount.IsChecked = this.shell.Remember;
        }
        else if (!this.shownRemember && this.shell.Remember && account == (false, AccountForm.Login))
        {
            // 切换账号后只保留账号。异步读取偏好时仍在同一张登录卡，只回填尚未编辑的表单。
            using var password = this.Password.SecurePassword;
            if (this.AccountId.Text.Length == 0 && password.Length == 0)
            {
                this.AccountId.Text = this.shell.LoginId;
                this.RememberAccount.IsChecked = true;
            }
        }

        this.shownRemember = this.shell.Remember;

        var rate = this.rates.FirstOrDefault(choice => choice.Value == this.shell.DownloadRateLimit);
        var behavior = this.behaviors.FirstOrDefault(choice => choice.Value == this.shell.AfterLaunch);
        this.MarkSelected(rate?.Button, this.rates.Select(choice => choice.Button));
        this.MarkSelected(behavior?.Button, this.behaviors.Select(choice => choice.Button));
        if (this.visiblePrompt != this.shell.Prompt)
        {
            this.RenderOverlay();
        }
    }

    public void Minimize() => this.Dispatcher.Invoke(() => this.WindowState = WindowState.Minimized);

    public void Restore() => this.Dispatcher.Invoke(() =>
    {
        this.WindowState = WindowState.Normal;
        this.Activate();
    });

    void ILauncherWindow.Close() => this.Dispatcher.BeginInvoke(new Action(this.Close));

    public void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
        }
    }

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            this.DragMove();
        }
    }

    private void MinimizeClicked(object sender, RoutedEventArgs e) => this.Minimize();
    private void CloseClicked(object sender, RoutedEventArgs e) => this.Close();
    private void ShowPasswordChange(object sender, RoutedEventArgs e) => this.shell.ShowPasswordChange(this.AccountId.Text);
    private void ShowRegistration(object sender, RoutedEventArgs e) => this.shell.ShowRegister();
    private void ShowLogin(object sender, RoutedEventArgs e) => this.shell.ShowLogin();
    private async void SwitchAccount(object sender, RoutedEventArgs e) => await this.shell.SwitchAccountAsync();

    private async void SubmitAccount(object sender, RoutedEventArgs e)
    {
        if (this.shell.Form == AccountForm.ChangePassword)
        {
            var change = this.shell.ChangePasswordAsync(this.AccountId.Text, this.OldPassword.Password,
                this.Password.Password, this.ConfirmPassword.Password, this.lifetime.Token);
            if (this.Password.Password == this.ConfirmPassword.Password)
            {
                this.OldPassword.Clear();
                this.Password.Clear();
            }

            this.ConfirmPassword.Clear();
            await change;
        }
        else if (this.shell.Form == AccountForm.Register)
        {
            var registration = this.shell.RegisterAsync(this.AccountId.Text, this.Password.Password, this.ConfirmPassword.Password);
            this.Password.Clear();
            this.ConfirmPassword.Clear();
            await registration;
        }
        else
        {
            this.shell.SignIn(this.AccountId.Text, this.Password.Password, this.RememberAccount.IsChecked == true);
            this.Password.Clear();
        }
    }

    private async void RunPrimary(object sender, RoutedEventArgs e)
    {
        switch (this.shell.Primary.Kind)
        {
            case PrimaryActionKind.StartGame:
                await this.shell.StartGameAsync();
                break;
            case PrimaryActionKind.Update:
            case PrimaryActionKind.ResumeDownload:
                await this.shell.UpdateContentAsync();
                break;
            case PrimaryActionKind.PauseDownload:
                this.shell.PauseDownload();
                break;
            case PrimaryActionKind.Repair:
                await this.shell.RepairAsync();
                break;
        }
    }

    private async void Repair(object sender, RoutedEventArgs e) => await this.shell.RepairAsync();

    private async void RetryProgress(object sender, RoutedEventArgs e)
    {
        if (this.state.Progress.Retry is { } retry)
        {
            await retry();
        }
    }

    private void OpenMoreMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = this.MoreButton, Placement = PlacementMode.Top };
        var repair = new MenuItem { Header = "检查并修复游戏文件", IsEnabled = this.shell.CanRepair };
        repair.Click += this.Repair;
        var directory = new MenuItem { Header = "打开游戏目录" };
        directory.Click += (_, _) => this.shell.OpenGameDirectory();
        var log = new MenuItem { Header = "查看更新日志" };
        log.Click += this.ShowLog;
        menu.Items.Add(repair);
        menu.Items.Add(directory);
        menu.Items.Add(log);
        menu.Items.Add(new MenuItem { Header = "导出诊断日志（未启用）", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void ShowHome(object sender, RoutedEventArgs e) => this.ShowPage(this.HomePage, this.HomeTab);
    private void ShowSettings(object sender, RoutedEventArgs e) => this.ShowPage(this.SettingsPage, this.SettingsTab);

    private async void ShowLog(object sender, RoutedEventArgs e)
    {
        this.ShowPage(this.LogPage, this.LogTab);
        if (!this.loadedLog)
        {
            await this.LoadLogAsync();
        }
    }

    private void ShowPage(FrameworkElement page, Button tab)
    {
        this.HomePage.Visibility = Show(this.HomePage == page);
        this.LogPage.Visibility = Show(this.LogPage == page);
        this.SettingsPage.Visibility = Show(this.SettingsPage == page);
        this.MarkSelected(tab, this.HomeTab, this.LogTab, this.SettingsTab);
        this.Refresh();
    }

    private void SelectSettings(object sender, RoutedEventArgs e)
    {
        var tab = (Button)sender;
        this.DownloadSettings.Visibility = Show(tab == this.DownloadTab);
        this.GameSettings.Visibility = Show(tab == this.GameTab);
        this.AboutSettings.Visibility = Show(tab == this.AboutTab);
        this.MarkSelected(tab, this.DownloadTab, this.GameTab, this.AboutTab);
    }

    private Choice<T> AddChoice<T>(Panel panel, string label, T value, Func<T, CancellationToken, Task> apply)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 7, 0) };
        button.Click += async (_, _) => await apply(value, CancellationToken.None);
        panel.Children.Add(button);
        return new Choice<T>(value, button);
    }

    private void MarkSelected(Button? selected, params Button[] options) => this.MarkSelected(selected, (IEnumerable<Button>)options);

    private void MarkSelected(Button? selected, IEnumerable<Button> options)
    {
        foreach (var button in options)
        {
            if (button == selected)
            {
                button.BorderBrush = (Brush)this.FindResource("Gold");
                button.Foreground = (Brush)this.FindResource("BrightGold");
            }
            else
            {
                button.ClearValue(BorderBrushProperty);
                button.ClearValue(ForegroundProperty);
            }
        }
    }

    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private sealed record Choice<T>(T Value, Button Button);
}
