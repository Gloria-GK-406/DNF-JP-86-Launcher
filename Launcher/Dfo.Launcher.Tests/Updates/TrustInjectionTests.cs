using System.Reflection;
using Dfo.Launcher.Shell;
using Dfo.Launcher.Updates;

namespace Dfo.Launcher.Tests.Updates;

public sealed class TrustInjectionTests
{
    /// <summary>
    /// 启动器程序集总带有 <c>LauncherSigningPublicKey</c> 元数据（构建属性，默认空）；启动器只从这里取信任根。
    /// 仓库里不写公钥，所以不传 <c>-p:LauncherSigningPublicKey=</c> 的构建一律未配置，更新被拒绝。
    /// </summary>
    [Fact]
    public void The_launcher_assembly_carries_the_build_time_trust_root_and_an_empty_one_is_not_configured()
    {
        var assembly = typeof(LauncherShell).Assembly;
        var metadata = Assert.Single(
            assembly.GetCustomAttributes<AssemblyMetadataAttribute>(),
            attribute => attribute.Key == UpdateTrust.MetadataKey);

        var trust = UpdateTrust.FromAssembly(assembly);

        Assert.Equal(!string.IsNullOrWhiteSpace(metadata.Value), trust.IsConfigured);
    }
}
