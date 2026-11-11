using Dfo.Launcher.Gateway.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace Dfo.Launcher.Gateway.Admin;

/// <summary>
/// 会话 Cookie 的 Data Protection 密钥放在数据库同目录的 <c>keys/</c> 下，网关重启后已登录的会话仍然有效；
/// 应用名固定，挪动安装目录也不影响。密钥文件与数据库同等敏感，按数据库目录的权限保护。
/// </summary>
public static class AdminDataProtection
{
    public const string ApplicationName = "Dfo.Launcher.Gateway";
    public const string KeysDirectoryName = "keys";

    public static IServiceCollection AddAdminDataProtection(this IServiceCollection services)
    {
        services.AddDataProtection().SetApplicationName(ApplicationName);
        services.AddOptions<KeyManagementOptions>()
            .Configure<GatewayDatabase, ILoggerFactory>((options, database, loggers) =>
                options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(KeysDirectory(database)), loggers));
        return services;
    }

    /// <summary>密钥目录：数据库文件所在目录下的 <c>keys</c>。</summary>
    public static string KeysDirectory(GatewayDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        var directory = Path.GetDirectoryName(database.FilePath) ?? throw new InvalidOperationException($"无法取得数据库 {database.FilePath} 所在的目录。");
        return Path.Combine(directory, KeysDirectoryName);
    }
}
