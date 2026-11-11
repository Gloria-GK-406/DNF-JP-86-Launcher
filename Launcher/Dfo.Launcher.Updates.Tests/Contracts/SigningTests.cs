using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;

namespace Dfo.Launcher.Updates.Tests.Contracts;

public sealed class SigningTests
{
    private const string UnsignedManifest = """
        {
          "schema": 1,
          "version": "0.2.13",
          "createdAt": "2026-11-12T03:00:00Z",
          "objectBase": "https://cdn.example.com/objects/",
          "files": [
            { "path": "Script.pvf", "size": 58312704, "sha256": "ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12", "zsize": 21004311 },
            { "path": "ImagePacks2/sprite_character_swordman.NPK", "size": 412233101, "sha256": "9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e9f0e" },
            { "path": "DNF.exe", "size": 22118400, "sha256": "77c377c377c377c377c377c377c377c377c377c377c377c377c377c377c377c3", "zsize": 9120044 }
          ],
          "protect": ["Launcher.ini", "launcher/**", ".dnfupdate/**", "screenshot/**", "*.ini.user"]
        }
        """;

    private static readonly Ed25519KeyPair Keys = Ed25519KeyPair.Generate();

    private static string SignedManifest => new Ed25519Signer(Keys.PrivateKey).Sign(UnsignedManifest);

    private static Ed25519Verifier Verifier => new(Keys.PublicKey);

    [Fact]
    public void GeneratedKeysAreThirtyTwoBytes()
    {
        Assert.Equal(32, Convert.FromBase64String(Keys.PrivateKey).Length);
        Assert.Equal(32, Convert.FromBase64String(Keys.PublicKey).Length);
        Assert.Equal(Keys.PublicKey, new Ed25519Signer(Keys.PrivateKey).PublicKey);
    }

    [Fact]
    public void SignedContentManifestRoundTrips()
    {
        var signed = SignedManifest;

        Assert.True(Verifier.Verify(signed));
        var result = SignedDocument.Parse<ContentManifest>(signed, Verifier);
        Assert.Equal(SignedDocumentStatus.Valid, result.Status);
        Assert.True(result.Succeeded);
        var manifest = result.Value!;
        Assert.Equal("0.2.13", manifest.Version);
        Assert.Equal(3, manifest.Files.Count);
        Assert.Equal(21004311L, manifest.FindPvf()!.Zsize);
        Assert.Null(manifest.FindFile("ImagePacks2/sprite_character_swordman.NPK")!.Zsize);
        Assert.Equal(64, Convert.FromBase64String(manifest.Signature!).Length);
    }

    [Fact]
    public void SignedLauncherManifestRoundTrips()
    {
        var unsigned = """
            { "version": "1.4.1", "url": "https://cdn.example.com/launcher/Dfo.Launcher-1.4.1-win-x64.zip",
              "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "size": 81234567 }
            """;
        var signed = new Ed25519Signer(Keys.PrivateKey).Sign(unsigned);

        var result = SignedDocument.Parse<LauncherManifest>(signed, Verifier);

        Assert.True(result.Succeeded);
        Assert.Equal("1.4.1", result.Value!.Version);
        Assert.Equal(81234567L, result.Value.Size);
    }

    [Theory]
    [InlineData("url", "https://evil.example.com/launcher/Dfo.Launcher-1.4.1-win-x64.zip")]
    [InlineData("sha256", "1123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("size", "81234568")]
    [InlineData("version", "1.4.2")]
    public void TamperingLauncherManifestFailsVerification(string field, string value)
    {
        var unsigned = """
            { "version": "1.4.1", "url": "https://cdn.example.com/launcher/Dfo.Launcher-1.4.1-win-x64.zip",
              "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "size": 81234567 }
            """;
        var document = JsonNode.Parse(new Ed25519Signer(Keys.PrivateKey).Sign(unsigned))!.AsObject();
        document[field] = field == "size" ? JsonValue.Create(long.Parse(value, System.Globalization.CultureInfo.InvariantCulture)) : JsonValue.Create(value);

        var result = SignedDocument.Parse<LauncherManifest>(document.ToJsonString(), Verifier);

        Assert.Equal(SignedDocumentStatus.InvalidSignature, result.Status);
    }

    [Fact]
    public void SigningReplacesExistingSignatureAndPutsItLast()
    {
        var resigned = new Ed25519Signer(Keys.PrivateKey).Sign(SignedManifest);

        Assert.True(Verifier.Verify(resigned));
        var properties = JsonNode.Parse(resigned)!.AsObject().Select(p => p.Key).ToList();
        Assert.Equal("signature", properties[^1]);
        Assert.Single(properties, p => p == "signature");
    }

    public static TheoryData<string, Func<JsonObject, JsonObject>> Tamperings => new()
    {
        { "version", d => Set(d, x => x["version"] = "0.2.14") },
        { "file sha256", d => Set(d, x => x["files"]![1]!["sha256"] = new string('0', 64)) },
        { "file size", d => Set(d, x => x["files"]![0]!["size"] = 58312705) },
        { "protect item", d => Set(d, x => x["protect"]![0] = "Other.ini") },
        { "protect removed", d => Set(d, x => x["protect"]!.AsArray().RemoveAt(4)) },
        { "file removed", d => Set(d, x => x["files"]!.AsArray().RemoveAt(2)) },
        { "added top-level field", d => Set(d, x => x["extra"] = true) },
        { "zsize removed", d => Set(d, x => x["files"]![0]!.AsObject().Remove("zsize")) },
        { "signature removed", d => Set(d, x => x.Remove("signature")) },
        { "signature null", d => Set(d, x => x["signature"] = null) },
        { "signature not base64", d => Set(d, x => x["signature"] = "@@not-base64@@") },
        { "signature wrong length", d => Set(d, x => x["signature"] = Convert.ToBase64String(new byte[63])) },
        { "signature corrupted", d => Set(d, x => x["signature"] = FlipFirstByte((string)x["signature"]!)) },
        { "signature is number", d => Set(d, x => x["signature"] = 1) },
    };

    [Theory]
    [MemberData(nameof(Tamperings))]
    public void TamperingFailsVerification(string name, Func<JsonObject, JsonObject> tamper)
    {
        var tampered = tamper(JsonNode.Parse(SignedManifest)!.AsObject()).ToJsonString();

        Assert.False(Verifier.Verify(tampered), name);
        Assert.Equal(
            SignedDocumentStatus.InvalidSignature,
            SignedDocument.Parse<ContentManifest>(tampered, Verifier).Status);
    }

    [Fact]
    public void SignatureFromAnotherKeyFails()
    {
        var otherSigned = new Ed25519Signer(Ed25519KeyPair.Generate().PrivateKey).Sign(UnsignedManifest);

        Assert.False(Verifier.Verify(otherSigned));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("{\"a\":1,")]
    [InlineData(null)]
    public void InvalidJsonFailsWithoutThrowing(string? json)
    {
        Assert.False(Verifier.Verify(json));
        Assert.Equal(SignedDocumentStatus.InvalidSignature, SignedDocument.Parse<ContentManifest>(json, Verifier).Status);
    }

    [Fact]
    public void DuplicatePropertyFails()
    {
        var signed = SignedManifest;
        var duplicated = signed.Replace("\"version\": \"0.2.13\",", "\"version\": \"0.2.13\", \"version\": \"9.9.9\",", StringComparison.Ordinal);
        Assert.NotEqual(signed, duplicated);

        Assert.False(Verifier.Verify(duplicated));
    }

    [Fact]
    public void WhitespaceAndIndentationDoNotMatter()
    {
        var signed = SignedManifest;
        var compact = JsonNode.Parse(signed)!.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        var crlfWide = signed.Replace("\n", "\r\n\t  ", StringComparison.Ordinal).Replace(": ", " :   ", StringComparison.Ordinal);
        var escaped = signed.Replace("\"Script.pvf\"", "\"Script\\u002Epvf\"", StringComparison.Ordinal);
        Assert.NotEqual(signed, escaped);

        Assert.True(Verifier.Verify(compact));
        Assert.True(Verifier.Verify(crlfWide));
        Assert.True(Verifier.Verify(escaped));
    }

    [Fact]
    public void NumberTextIsPreservedInSigningInput()
    {
        const string json = """{ "size": 9007199254740993, "ratio": 1.50, "exp": 1e3, "signature": "x" }""";

        var bytes = Encoding.UTF8.GetString(ManifestCanonicalizer.GetSigningBytes(json));

        Assert.Equal("""{"size":9007199254740993,"ratio":1.50,"exp":1e3}""", bytes);
    }

    [Fact]
    public void ChangingNumberRepresentationFails()
    {
        var signed = SignedManifest;
        var rewritten = signed.Replace("58312704", "5.8312704e7", StringComparison.Ordinal);
        Assert.NotEqual(signed, rewritten);

        Assert.False(Verifier.Verify(rewritten));
    }

    [Fact]
    public void OnlyTopLevelSignatureIsExcluded()
    {
        const string json = """{ "a": { "signature": "inner" }, "signature": "outer" }""";

        var bytes = Encoding.UTF8.GetString(ManifestCanonicalizer.GetSigningBytes(json));

        Assert.Equal("""{"a":{"signature":"inner"}}""", bytes);
    }

    [Fact]
    public void NonAsciiTextIsReadableAndVerifies()
    {
        var unsigned = UnsignedManifest.Replace("DNF.exe", "說明/中文.txt", StringComparison.Ordinal);

        var signed = new Ed25519Signer(Keys.PrivateKey).Sign(unsigned);

        Assert.Contains("說明/中文.txt", signed, StringComparison.Ordinal);
        Assert.True(Verifier.Verify(signed));
    }

    [Fact]
    public void ValidSignatureWithWrongShapeIsInvalidContent()
    {
        var signed = new Ed25519Signer(Keys.PrivateKey).Sign("""{ "version": "0.2.13" }""");

        var result = SignedDocument.Parse<ContentManifest>(signed, Verifier);

        Assert.Equal(SignedDocumentStatus.InvalidContent, result.Status);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public void SignerRejectsNonObject()
    {
        Assert.ThrowsAny<JsonException>(() => new Ed25519Signer(Keys.PrivateKey).Sign("[]"));
    }

    [Theory]
    [InlineData("not base64")]
    [InlineData("AAAA")]
    public void BadKeysAreRejected(string key)
    {
        Assert.Throws<ArgumentException>(() => new Ed25519Signer(key));
        Assert.Throws<ArgumentException>(() => new Ed25519Verifier(key));
    }

    private static JsonObject Set(JsonObject document, Action<JsonObject> change)
    {
        change(document);
        return document;
    }

    private static string FlipFirstByte(string base64)
    {
        var bytes = Convert.FromBase64String(base64);
        bytes[0] ^= 0x01;
        return Convert.ToBase64String(bytes);
    }
}
