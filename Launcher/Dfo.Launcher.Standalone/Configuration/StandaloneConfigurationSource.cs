using System.IO;
using Dfo.Launcher.Standalone.Hosting;

namespace Dfo.Launcher.Standalone.Configuration;

public interface IStandaloneConfigurationSource
{
    /// <summary>每次调用都重新读取；不合规时抛出 <see cref="LauncherConfigurationException"/>。</summary>
    StandaloneConfiguration Read();
}

/// <summary>从文件读取 <c>Launcher.ini</c>。</summary>
public sealed class StandaloneConfigurationSource(string path) : IStandaloneConfigurationSource
{
    public const string ReadFailedMessage = "无法读取 Launcher.ini，请检查文件和权限。";

    /// <summary>游戏目录下的 <see cref="StandaloneIdentity.ConfigurationFileName"/>。</summary>
    public static StandaloneConfigurationSource ForGameDirectory(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        return new StandaloneConfigurationSource(Path.Combine(gameDirectory, StandaloneIdentity.ConfigurationFileName));
    }

    public StandaloneConfiguration Read()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new LauncherConfigurationException(ReadFailedMessage);
        }

        return StandaloneConfigurationParser.Parse(text);
    }
}
