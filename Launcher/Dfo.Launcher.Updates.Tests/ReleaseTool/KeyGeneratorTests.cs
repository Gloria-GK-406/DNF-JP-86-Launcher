using Dfo.Launcher.Contracts.Signing;
using Dfo.ReleaseTool;

namespace Dfo.Launcher.Updates.Tests.ReleaseTool;

public sealed class KeyGeneratorTests
{
    [Fact]
    public void GeneratedKeysSignVerifiableDocuments()
    {
        using var workspace = new ReleaseWorkspace();
        var directory = workspace.PathOf("new-keys");

        var (exitCode, stdout, stderr) = workspace.Run("keygen", "--out", directory);

        Assert.True(exitCode == 0, stderr);
        var privateKey = File.ReadAllText(Path.Combine(directory, KeyGenerator.PrivateKeyFileName)).Trim();
        var publicKey = File.ReadAllText(Path.Combine(directory, KeyGenerator.PublicKeyFileName)).Trim();
        Assert.Equal(32, Convert.FromBase64String(privateKey).Length);
        Assert.Equal(32, Convert.FromBase64String(publicKey).Length);
        Assert.Contains(publicKey, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(privateKey, stdout, StringComparison.Ordinal);

        var signed = new Ed25519Signer(privateKey).Sign("""{"version":"1.0"}""");
        Assert.True(new Ed25519Verifier(publicKey).Verify(signed));
    }

    [Theory]
    [InlineData(KeyGenerator.PrivateKeyFileName)]
    [InlineData(KeyGenerator.PublicKeyFileName)]
    public void ExistingKeyFileIsNotOverwritten(string existing)
    {
        using var workspace = new ReleaseWorkspace();
        var directory = workspace.PathOf("new-keys");
        var path = ReleaseWorkspace.WriteFile(directory, existing, "original"u8.ToArray());

        var result = workspace.Run("keygen", "--out", directory);

        Assert.Equal(ReleaseToolCli.Failure, result.ExitCode);
        Assert.Contains("拒绝覆盖", result.Stderr, StringComparison.Ordinal);
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(directory));
    }
}
