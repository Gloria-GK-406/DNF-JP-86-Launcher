using System.Text;

namespace Dfo.Launcher.Standalone.Configuration;

/// <summary>
/// <c>Launcher.ini</c> 的内容：服务端根地址（<c>scheme://host:port/</c>）与 gate token。
/// token 等同凭据：<see cref="ToString"/> 只输出地址，token 显示为 <c>***</c>。
/// </summary>
public sealed record StandaloneConfiguration(Uri BaseUrl, string Token)
{
    public override string ToString()
    {
        var builder = new StringBuilder();
        builder.Append(nameof(StandaloneConfiguration)).Append(" { ");
        if (this.PrintMembers(builder))
        {
            builder.Append(' ');
        }

        return builder.Append('}').ToString();
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(nameof(this.BaseUrl)).Append(" = ").Append(this.BaseUrl)
            .Append(", ").Append(nameof(this.Token)).Append(" = ***");
        return true;
    }
}

/// <summary><c>Launcher.ini</c> 无法读取或内容不合规；消息为中文，只指出键名，不带任何值。</summary>
public sealed class LauncherConfigurationException(string message) : Exception(message);
