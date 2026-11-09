using System.Reflection;
using System.Reflection.Emit;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>RQ-040、BD-002：信任根来自程序集元数据，缺失或无效时失败即关闭。</summary>
public sealed class UpdateTrustTests
{
    [Fact]
    public void AssemblyWithoutMetadataIsNotConfigured()
    {
        var trust = UpdateTrust.FromAssembly(typeof(UpdateTrustTests).Assembly);

        Assert.False(trust.IsConfigured);
        Assert.Null(trust.PublicKey);
        Assert.Null(trust.Verifier);
    }

    [Fact]
    public void AssemblyMetadataProvidesPublicKey()
    {
        var keys = Ed25519KeyPair.Generate();

        var trust = UpdateTrust.FromAssembly(AssemblyWithMetadata(keys.PublicKey));

        Assert.True(trust.IsConfigured);
        Assert.Equal(keys.PublicKey, trust.PublicKey);
        var signed = new Ed25519Signer(keys.PrivateKey).Sign("""{"version":"1.0"}""");
        Assert.True(trust.Verifier!.Verify(signed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    public void EmptyOrInvalidMetadataIsNotConfigured(string value)
    {
        Assert.False(UpdateTrust.FromAssembly(AssemblyWithMetadata(value)).IsConfigured);
    }

    [Fact]
    public void InvalidPublicKeyIsRejectedWhenConstructedDirectly()
    {
        Assert.ThrowsAny<ArgumentException>(() => UpdateTrust.FromPublicKey("AAAA"));
        Assert.False(UpdateTrust.NotConfigured.IsConfigured);
    }

    private static AssemblyBuilder AssemblyWithMetadata(string value)
    {
        var constructor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
        return AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("TrustProbe" + Guid.NewGuid().ToString("N")),
            AssemblyBuilderAccess.Run,
            [new CustomAttributeBuilder(constructor, [UpdateTrust.MetadataKey, value])]);
    }
}
