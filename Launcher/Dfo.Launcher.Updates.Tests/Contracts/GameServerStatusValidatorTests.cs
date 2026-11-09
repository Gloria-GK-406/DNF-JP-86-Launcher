using System.Text.Json.Nodes;
using Dfo.Launcher.Contracts.GameServer;

namespace Dfo.Launcher.Updates.Tests.Contracts;

public sealed class GameServerStatusValidatorTests
{
    private const string ValidStatus = """
        {
          "version": "0.2.6",
          "state": "running",
          "pvfSha256": "AB12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab1277c3",
          "online": 214,
          "startedAt": "2026-11-01T02:00:00Z",
          "launch": "a21",
          "channel": { "host": "203.0.113.7", "port": 7001 },
          "gamePorts": [10010, 10011, 10100],
          "login": "/api/launcher/v1",
          "admin": "http://10.0.0.12:7080/gm/",
          "registration": true
        }
        """;

    [Fact]
    public void FullDesignSampleIsValid()
    {
        var result = GameServerStatusValidator.Parse(ValidStatus);

        Assert.True(result.IsValid, string.Join(" ", result.Errors));
        Assert.Empty(result.Errors);
        var status = result.Status!;
        Assert.Equal("0.2.6", status.Version);
        Assert.Equal(214, status.Online);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 2, 0, 0, TimeSpan.Zero), status.StartedAt);
        Assert.Equal("203.0.113.7", status.Channel!.Host);
        Assert.Equal(7001, status.Channel.Port);
        Assert.Equal([10010, 10011, 10100], status.GamePorts!);
        Assert.Equal("http://10.0.0.12:7080/gm/", status.Admin);
        Assert.True(status.Registration);
    }

    [Theory]
    [InlineData("gamePorts")]
    [InlineData("online")]
    [InlineData("startedAt")]
    [InlineData("admin")]
    public void OptionalFieldsMayBeMissing(string field)
    {
        var result = GameServerStatusValidator.Parse(Without(field));

        Assert.True(result.IsValid, string.Join(" ", result.Errors));
    }

    [Fact]
    public void UnknownFieldsAreIgnored()
    {
        var json = Mutate(d => d["futureField"] = new JsonObject { ["x"] = 1 });

        Assert.True(GameServerStatusValidator.Parse(json).IsValid);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("state")]
    [InlineData("pvfSha256")]
    [InlineData("launch")]
    [InlineData("channel")]
    [InlineData("login")]
    [InlineData("registration")]
    public void RequiredFieldsMustBePresent(string field)
    {
        var result = GameServerStatusValidator.Parse(Without(field));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains(field, StringComparison.Ordinal));
    }

    public static TheoryData<string, string> InvalidValues => new()
    {
        { "empty version", Mutate(d => d["version"] = "") },
        { "blank state", Mutate(d => d["state"] = "  ") },
        { "short sha", Mutate(d => d["pvfSha256"] = "ab12") },
        { "non-hex sha", Mutate(d => d["pvfSha256"] = new string('g', 64)) },
        { "65-char sha", Mutate(d => d["pvfSha256"] = new string('a', 65)) },
        { "empty host", Mutate(d => d["channel"]!["host"] = "") },
        { "port zero", Mutate(d => d["channel"]!["port"] = 0) },
        { "port too big", Mutate(d => d["channel"]!["port"] = 65536) },
        { "login no slash", Mutate(d => d["login"] = "api/launcher/v1") },
        { "login protocol-relative", Mutate(d => d["login"] = "//evil.example/api") },
        { "login with query", Mutate(d => d["login"] = "/api?x=1") },
        { "login with backslash", Mutate(d => d["login"] = "/api\\v1") },
        { "negative online", Mutate(d => d["online"] = -1) },
        { "bad game port", Mutate(d => d["gamePorts"]![1] = 70000) },
    };

    [Theory]
    [MemberData(nameof(InvalidValues))]
    public void InvalidValuesAreRejected(string name, string json)
    {
        var result = GameServerStatusValidator.Parse(json);

        Assert.False(result.IsValid, name);
        Assert.NotEmpty(result.Errors);
    }

    public static TheoryData<string?> UnparseableBodies => new()
    {
        null,
        "",
        "<html>not json</html>",
        "[]",
        "null",
        """{ "registration": "yes" }""",
        """{ "channel": { "port": 7001 } }""",
        """{ "channel": { "host": null, "port": 7001 } }""",
        """{ "online": "many" }""",
    };

    [Theory]
    [MemberData(nameof(UnparseableBodies))]
    public void UnparseableBodiesAreInvalidWithoutThrowing(string? json)
    {
        var result = GameServerStatusValidator.Parse(json);

        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void NullStatusIsInvalid()
    {
        Assert.False(GameServerStatusValidator.Validate(null).IsValid);
    }

    [Theory]
    [InlineData("/api/launcher/v1", "/api/launcher/v1/login", "/api/launcher/v1/register")]
    [InlineData("/api/launcher/v1/", "/api/launcher/v1/login", "/api/launcher/v1/register")]
    [InlineData("/", "/login", "/register")]
    public void LoginPrefixBuildsPaths(string login, string loginPath, string registerPath)
    {
        Assert.Equal(loginPath, GameServerRoutes.LoginPath(login));
        Assert.Equal(registerPath, GameServerRoutes.RegisterPath(login));
    }

    private static string Without(string field) => Mutate(d => d.Remove(field));

    private static string Mutate(Action<JsonObject> change)
    {
        var document = JsonNode.Parse(ValidStatus)!.AsObject();
        change(document);
        return document.ToJsonString();
    }
}
