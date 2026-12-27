using System.Windows.Media;
using Dfo.Launcher.Components;
using Dfo.Launcher.Shell;

namespace Dfo.Launcher.Wpf;

internal sealed class ShellViewState
{
    public ShellViewState(LauncherShell shell, string version, bool home)
    {
        this.ServerLabel = shell.ServerLabel;
        this.ServerMessage = shell.ServerMessage;
        this.ServerColor = shell.Server switch
        {
            ServerState.Ready => Brushes.MediumSpringGreen,
            ServerState.Checking => Brushes.SlateGray,
            ServerState.ConfigError or ServerState.Unreachable => Brushes.LightCoral,
            _ => Brushes.SandyBrown,
        };
        this.IsPasswordChange = shell.Form == AccountForm.ChangePassword;
        this.AccountLocked = this.IsPasswordChange && shell.IsSignedIn;
        this.SignedIn = shell.IsSignedIn && !this.IsPasswordChange;
        this.CanChangePassword = shell.CanChangePassword;
        this.LoginId = shell.LoginId;
        this.RememberStatus = shell.Remember ? "已记住账号和密码" : "仅本次登录有效";
        this.IsRegistration = shell.Form == AccountForm.Register;
        this.RegistrationEnabled = shell.RegistrationEnabled;
        this.CanRegister = shell.CanRegister;
        this.CanSubmit = this.IsPasswordChange ? shell.CanChangePassword : this.IsRegistration ? shell.CanRegister : shell.CanSignIn;
        this.AccountIdle = !shell.IsAccountBusy;
        this.CanSwitchAccount = shell.CanSwitchAccount;
        this.AccountDefault = home && !this.SignedIn;
        this.AccountNotice = shell.AccountNotice;
        this.AccountError = string.Join(Environment.NewLine,
            shell.FieldErrors.Prepend(shell.AccountError).Where(message => !string.IsNullOrEmpty(message)));
        this.CanRepair = shell.CanRepair;
        this.GameDirectory = shell.GameDirectory;
        this.VersionInfo = $"启动器 {version} · 游戏内容 {shell.Content.InstalledVersion ?? "—"}";
        var primary = shell.Primary;
        this.Progress = LauncherProgressPresenter.Describe(shell, version);
        this.PrimaryEnabled = primary.Enabled;
        this.PrimaryText = primary.Text;
        this.AlternatePrimary = primary.Accent;
        this.PrimaryHint = this.Progress.ShowsServer ? null : primary.Hint;
    }

    public string ServerLabel { get; }
    public string? ServerMessage { get; }
    public Brush ServerColor { get; }
    public bool SignedIn { get; }
    public bool ShowAccountForm => !this.SignedIn;
    public string LoginId { get; }
    public string AccountInitial => this.LoginId.Length > 0 ? this.LoginId[..1].ToUpperInvariant() : "?";
    public string RememberStatus { get; }
    public bool IsLogin => !this.NeedsConfirmation;
    public bool NeedsConfirmation => this.IsRegistration || this.IsPasswordChange;
    public bool IsPasswordChange { get; }
    public bool CanChangePassword { get; }
    public bool AccountLocked { get; }
    public string BackLabel => this.AccountLocked ? "返回账号" : "返回登录";
    public string PasswordLabel => this.IsPasswordChange ? "新密码" : "密码";
    public string ConfirmLabel => this.IsPasswordChange ? "确认新密码" : "确认密码";
    public bool IsRegistration { get; }
    public bool RegistrationEnabled { get; }
    public bool CanRegister { get; }
    public bool CanSwitchAccount { get; }
    public bool CanSubmit { get; }
    public bool AccountIdle { get; }
    public bool AccountDefault { get; }
    public string AccountTitle => this.IsPasswordChange ? "修改密码" : this.IsRegistration ? "注册账号" : "账号登录";
    public string AccountAction => this.IsPasswordChange ? (this.AccountIdle ? "确认修改" : "正在修改…")
        : this.IsRegistration ? (this.AccountIdle ? "注册" : "正在注册…") : "登录";
    public bool HasAccountNotice => !string.IsNullOrEmpty(this.AccountNotice);
    public bool HasAccountError => !string.IsNullOrEmpty(this.AccountError);
    public string? AccountNotice { get; }
    public string AccountError { get; }
    public bool CanRepair { get; }
    public string GameDirectory { get; }
    public string VersionInfo { get; }
    public bool PrimaryEnabled { get; }
    public string PrimaryText { get; }
    public bool AlternatePrimary { get; }
    public string? PrimaryHint { get; }
    public LauncherProgress Progress { get; }
    public string ProgressTitle => string.Join("  ·  ", this.Progress.Meta.Prepend(this.Progress.Title));
    public string ProgressDetail => string.Join("  ·  ", new[] { this.Progress.Detail, this.Progress.Extra }.Where(value => value is not null));
    public bool ShowTrack => this.Progress.Track is not null;
    public bool ProgressIndeterminate => this.Progress.Track is < 0;
    public double ProgressValue => Math.Max(0, this.Progress.Track ?? 0);
    public Brush ProgressColor => this.Progress.IsError ? Brushes.LightCoral : Brushes.LightSlateGray;
    public bool CanRetry => this.Progress.Retry is not null;
}
