using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Tests.Contracts;

public sealed class ObjectUriTests
{
    private const string Sha = "ab0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcd";

    [Theory]
    [InlineData("https://cdn.example.com/objects/")]
    [InlineData("https://cdn.example.com/objects")]
    public void ObjectUriIsBasePlusPrefixAndHash(string objectBase)
    {
        var manifest = Manifest(objectBase);

        var uri = manifest.GetObjectUri(manifest.Files[0]);

        Assert.Equal($"https://cdn.example.com/objects/ab/{Sha}", uri.AbsoluteUri);
    }

    [Fact]
    public void ObjectUriIsLowercase()
    {
        var manifest = Manifest("https://cdn.example.com/game/objects/") with
        {
            Files = [new ManifestFile { Path = "a.bin", Size = 1, Sha256 = Sha.ToUpperInvariant() }],
        };

        var uri = manifest.GetObjectUri(manifest.Files[0]);

        Assert.Equal($"https://cdn.example.com/game/objects/ab/{Sha}", uri.AbsoluteUri);
    }

    [Fact]
    public void ObjectKeyIsPrefixSlashHash()
    {
        Assert.Equal($"ab/{Sha}", ContentManifest.GetObjectKey(Sha));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("zz0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcd")]
    [InlineData("../123456789abcdef0123456789abcdef0123456789abcdef0123456789abcd")]
    public void ObjectKeyRejectsNonHash(string sha256)
    {
        Assert.ThrowsAny<ArgumentException>(() => ContentManifest.GetObjectKey(sha256));
    }

    private static ContentManifest Manifest(string objectBase) => new()
    {
        Schema = ContentManifest.CurrentSchema,
        Version = "1.0",
        CreatedAt = DateTimeOffset.UnixEpoch,
        ObjectBase = objectBase,
        Files = [new ManifestFile { Path = "Script.pvf", Size = 1, Sha256 = Sha }],
    };
}
