using System.Text.Json.Nodes;
using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>
/// RQ-036、AC-035 的路径防护部分：签名有效但不合规则的版本文件整份被拒（<see cref="ContentCheckStatus.InvalidManifest"/>），
/// 游戏目录无任何改动。
/// </summary>
public sealed class PathGuardTests : IDisposable
{
    private readonly GameFixture game = new();

    public PathGuardTests()
    {
        this.game.WriteFiles(Files());
        this.game.WriteFile("Launcher.ini", GameFixture.Bytes("[Launcher]"));
        this.game.WriteInstalled(this.game.Manifest("1.0", Files()));
    }

    public static TheoryData<string> Cases => [.. Mutations.Keys];

    private static Dictionary<string, Action<JsonObject>> Mutations { get; } = new()
    {
        ["dotdot"] = node => SetPath(node, "../evil.dll"),
        ["dotdot-inner"] = node => SetPath(node, "ImagePacks2/../../evil.dll"),
        ["absolute"] = node => SetPath(node, "/Windows/evil.dll"),
        ["drive"] = node => SetPath(node, "C:/Windows/evil.dll"),
        ["drive-relative"] = node => SetPath(node, "C:evil.dll"),
        ["backslash"] = node => SetPath(node, "ImagePacks2\\evil.dll"),
        ["empty-segment"] = node => SetPath(node, "ImagePacks2//evil.dll"),
        ["protected"] = node => SetPath(node, "Launcher.ini"),
        ["protected-directory"] = node => SetPath(node, ".dnfupdate/installed.json"),
        ["protected-trailing-dot"] = node => SetPath(node, "Launcher.ini."),
        ["launcher-settings"] = node => SetPath(node, "Launcher.settings.json"),
        ["launcher-preferences"] = node => SetPath(node, "LAUNCHER.PREFERENCES.JSON"),
        ["launcher-ini-unprotected"] = node =>
        {
            SetPath(node, "launcher.ini");
            node["protect"] = new JsonArray();
        },
        ["duplicate-case"] = node => node["files"]!.AsArray().Add(new JsonObject
        {
            ["path"] = "dnf.EXE",
            ["size"] = 1,
            ["sha256"] = new string('a', 64),
        }),
        ["null-entry"] = node => node["files"]!.AsArray().Add((JsonNode?)null),
        ["schema"] = node => node["schema"] = 2,
        ["http-object-base"] = node => node["objectBase"] = "http://cdn.example.com/objects/",
    };

    public void Dispose() => this.game.Dispose();

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task InvalidManifestIsRejectedWithoutTouchingGameDirectory(string name)
    {
        var node = GameFixture.ManifestNode("1.1", Files());
        Mutations[name](node);
        var signed = this.game.Sign(node);
        var before = this.game.Snapshot();
        var handler = StubGatewayHandler.ServingContent(signed);
        using var client = handler.CreateClient();

        var result = await new ContentUpdateChecker(client, this.game.Trust).CheckAsync(this.game.GameDirectory, CancellationToken.None);

        Assert.Equal(ContentCheckStatus.InvalidManifest, result.Status);
        Assert.Equal(ContentCheckResult.InvalidManifestCode, result.ErrorCode);
        Assert.NotEmpty(result.Errors);

        // 玩家看到的只有一句短话；逐条原因（含规则说明）只留在 Errors 里（N-6）。
        Assert.Equal(ContentCheckResult.InvalidManifestMessage, result.Message);
        Assert.DoesNotContain(result.Errors, error => error == result.Message);
        Assert.Null(result.Target);
        Assert.Null(result.Plan);
        Assert.False(result.AllowsGameStart);
        Assert.Equal(before, this.game.Snapshot());
    }

    /// <summary>
    /// N-6：e2e A-11.2 的情形（冒牌网关下发路径越界的版本文件）。界面消息是固定短句，
    /// 带规则说明的原因只在 <see cref="ContentCheckResult.Errors"/>。
    /// </summary>
    [Fact]
    public async Task OutOfBoundsPathShowsShortMessageAndKeepsDetailInErrors()
    {
        var node = GameFixture.ManifestNode("1.1", Files());
        SetPath(node, "../evil.txt");
        using var client = StubGatewayHandler.ServingContent(this.game.Sign(node)).CreateClient();

        var result = await new ContentUpdateChecker(client, this.game.Trust).CheckAsync(this.game.GameDirectory, CancellationToken.None);

        Assert.Equal("更新文件无效。", result.Message);
        var detail = Assert.Single(result.Errors);
        Assert.Contains("../evil.txt", detail, StringComparison.Ordinal);
        Assert.Contains("必须是以 / 分隔的相对路径", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public void LoopbackHttpObjectBaseIsAccepted()
    {
        var node = GameFixture.ManifestNode("1.1", Files());
        node["objectBase"] = "http://127.0.0.1:5000/objects/";

        var verification = ContentManifestVerifier.Verify(this.game.Sign(node), this.game.Trust, this.game.GameDirectory);

        Assert.True(verification.Succeeded, string.Join("；", verification.Errors));
    }

    [Theory]
    [InlineData("a.dat", true)]
    [InlineData("ImagePacks2/sub/b.NPK", true)]
    [InlineData("../a.dat", false)]
    [InlineData("a/../../b", false)]
    [InlineData("/a.dat", false)]
    [InlineData("C:/a.dat", false)]
    [InlineData("a\\b", false)]
    [InlineData("", false)]
    public void ResolvedPathStaysUnderGameDirectory(string relative, bool expected)
    {
        var resolved = ManifestValidator.TryResolvePath(this.game.GameDirectory, relative, out var fullPath);

        Assert.Equal(expected, resolved);
        if (expected)
        {
            Assert.StartsWith(Path.GetFullPath(this.game.GameDirectory), fullPath!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(this.game.PathOf(relative), fullPath);
        }
        else
        {
            Assert.Null(fullPath);
            Assert.Throws<InvalidOperationException>(() => ManifestValidator.ResolvePath(this.game.GameDirectory, relative));
        }
    }

    private static Dictionary<string, byte[]> Files() => new()
    {
        ["Script.pvf"] = GameFixture.Bytes("pvf"),
        ["DNF.exe"] = GameFixture.Bytes("exe"),
    };

    private static void SetPath(JsonObject node, string path) => node["files"]!.AsArray()[1]!["path"] = path;

    [Fact]
    public void DriveRootGameDirectoryResolvesInside()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.True(Dfo.Launcher.Updates.Content.ManifestValidator.TryResolvePath(root, "ImagePacks2/a.NPK", out var full));
        Assert.Equal(Path.Combine(root, "ImagePacks2", "a.NPK"), full);
    }
}
