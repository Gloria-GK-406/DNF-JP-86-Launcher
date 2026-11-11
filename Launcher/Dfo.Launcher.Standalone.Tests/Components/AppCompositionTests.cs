using System.Text.RegularExpressions;

namespace Dfo.Launcher.Standalone.Tests.Components;

/// <summary>
/// AC-002 的代码检查：<c>App</c> 只经 <c>StandaloneIdentity</c> 取得与联网版隔离的标识，
/// 源码里没有锁名、WebView2 目录、偏好文件名的字面量拼接。
/// </summary>
public sealed partial class AppCompositionTests
{
    private static readonly string Source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Launcher", "Dfo.Launcher.Standalone", "App.xaml.cs"));

    [Fact]
    public void App_takes_the_mutex_name_and_the_WebView2_folder_from_StandaloneIdentity()
    {
        Assert.Contains("StandaloneIdentity.MutexName(gameDirectory)", Source, StringComparison.Ordinal);
        Assert.Contains("StandaloneIdentity.WebView2DataDirectory(", Source, StringComparison.Ordinal);
        Assert.Contains("SingleInstance.Acquire(StandaloneIdentity.MutexName(", Source, StringComparison.Ordinal);
    }

    [Fact]
    public void App_takes_the_preferences_and_configuration_files_from_the_identity_backed_factories()
    {
        // 这两个工厂按 StandaloneIdentity.PreferencesFileName / ConfigurationFileName 组成路径。
        Assert.Contains("JsonLauncherPreferencesStore.ForGameDirectory(gameDirectory)", Source, StringComparison.Ordinal);
        Assert.Contains("StandaloneConfigurationSource.ForGameDirectory(gameDirectory)", Source, StringComparison.Ordinal);
    }

    [Fact]
    public void App_spells_out_no_identity_names_or_paths()
    {
        var literals = StringLiteral().Matches(Source).Select(match => match.Value).ToList();

        Assert.NotEmpty(literals);
        Assert.DoesNotContain("\"WebView2\"", literals);
        Assert.DoesNotContain("\"DfoLauncherLocal\"", literals);
        foreach (var literal in literals)
        {
            Assert.DoesNotContain("DfoLauncher", literal, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("preferences", literal, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Launcher.ini", literal, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"Local\", literal, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Path.Combine", Source, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DNF-JP-86-Launcher.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("找不到仓库根目录。");
    }

    [GeneratedRegex("@?\"(?:[^\"\\\\]|\\\\.)*\"")]
    private static partial Regex StringLiteral();
}
