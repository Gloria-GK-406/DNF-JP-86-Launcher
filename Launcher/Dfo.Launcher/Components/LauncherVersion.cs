using System.Reflection;

namespace Dfo.Launcher.Components;

internal static class LauncherVersion
{
    public static string Current { get; } =
        (typeof(LauncherVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(LauncherVersion).Assembly.GetName().Version?.ToString(3)
            ?? "0.0.0").Split('+')[0];
}
