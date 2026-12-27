using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Tests.Shell;

namespace Dfo.Launcher.Tests.Components;

public sealed class WpfAccountCardTests
{
    [Fact]
    public async Task Remembered_id_prefills_the_existing_login_form_only_once()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown,
                    Resources = new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/DfoLauncherWpf;component/Theme.xaml"),
                    },
                };
                app.Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await CheckFormAsync(editBeforeLoad: false);
                        await CheckFormAsync(editBeforeLoad: true);
                        done.SetResult();
                    }
                    catch (Exception error)
                    {
                        done.SetException(error);
                    }
                    finally
                    {
                        app.Shutdown();
                    }
                });
                app.Run();
            }
            catch (Exception error)
            {
                done.TrySetException(error);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static async Task CheckFormAsync(bool editBeforeLoad)
    {
        var harness = new ShellHarness();
        harness.Preferences.Loaded = new LauncherPreferences("remembered", null, true);
        using var shell = harness.Create();
        var window = new Wpf.MainWindow(shell, new FixedContentFeed());
        var id = (TextBox)window.FindName("AccountId");
        var remember = (CheckBox)window.FindName("RememberAccount");
        var password = (PasswordBox)window.FindName("Password");

        if (editBeforeLoad)
        {
            id.Text = "typing";
        }

        await shell.InitializeAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.False(shell.IsSignedIn);
        Assert.Equal(editBeforeLoad ? "typing" : "remembered", id.Text);
        Assert.Equal(!editBeforeLoad, remember.IsChecked);
        Assert.Empty(password.Password);

        id.Text = "another";
        remember.IsChecked = false;
        password.Password = "draft";
        await shell.RetryAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("another", id.Text);
        Assert.False(remember.IsChecked);
        Assert.Equal("draft", password.Password);
        window.Close();
    }
}
