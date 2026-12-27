using System.IO;
using System.Net.Http;
using Dfo.Launcher.Configuration;
using Dfo.Launcher.Content;
using Dfo.Launcher.Gateway;
using Dfo.Launcher.Launching;
using Dfo.Launcher.Preferences;
using Dfo.Launcher.Preview;
using Dfo.Launcher.Settings;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Gateway;
using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Hosting;

public sealed class LauncherSession : IDisposable
{
    private readonly IReadOnlyList<IDisposable> resources;

    private LauncherSession(LauncherShell shell, ILauncherContentFeed feed, IReadOnlyList<IDisposable> resources)
    {
        this.Shell = shell;
        this.Feed = feed;
        this.resources = resources;
    }

    public LauncherShell Shell { get; }
    public ILauncherContentFeed Feed { get; }

    public static LauncherSession Create(
        LauncherArguments arguments, string gameDirectory, ILauncherWindow window, UpdateTrust trust, bool enableSelfUpdate)
    {
        ILauncherContentFeed feed;
        LauncherShell shell;
        var resources = new List<IDisposable>();
        if (arguments.Preview is { } preview)
        {
            var environment = PreviewServices.Create(preview, gameDirectory, window, enableSelfUpdate);
            resources.Add(environment.Resources);
            shell = environment.Shell;
            feed = environment.Feed;
        }
        else
        {
            var configuration = new LauncherConfigurationFileSource(Path.Combine(gameDirectory, "Launcher.ini"));
            var gateway = new GatewayConnection(configuration, baseUrl => GatewayClient.Create(baseUrl));
            // 对象按原始字节校验与续传：不开启自动解压。
            var cdn = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.None });
            resources.Add(gateway);
            resources.Add(cdn);
            feed = new GatewayContentFeed(gateway);
            shell = new LauncherShell(
                gameDirectory,
                configuration,
                gateway,
                new ContentUpdates(new ContentUpdater(gameDirectory, gateway, trust, cdn)),
                enableSelfUpdate
                    ? new SelfUpdates(new LauncherSelfUpdater(gateway, trust, gameDirectory, cdn))
                    : NoSelfUpdates.Instance,
                new JsonLauncherPreferencesStore(Path.Combine(gameDirectory, JsonLauncherPreferencesStore.FileName)),
                new JsonLauncherSettingsStore(Path.Combine(gameDirectory, JsonLauncherSettingsStore.FileName)),
                new GameLauncher(gameDirectory, TimeProvider.System, new SystemGameProcessStarter(), NullLauncherEventLog.Instance),
                window,
                NullLauncherEventLog.Instance);
        }

        return new LauncherSession(shell, feed, resources);
    }

    public void Dispose()
    {
        this.Shell.Dispose();
        foreach (var resource in this.resources)
        {
            resource.Dispose();
        }
    }
}

/// <summary>Allows the shell to be created before the host window.</summary>
public sealed class WindowProxy : ILauncherWindow
{
    public ILauncherWindow? Target { get; set; }

    public void Minimize() => this.Target?.Minimize();

    public void Restore() => this.Target?.Restore();

    public void Close() => this.Target?.Close();

    public void OpenFolder(string path) => this.Target?.OpenFolder(path);
}
