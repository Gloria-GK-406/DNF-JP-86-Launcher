using System.Text.Json;
using System.Text.Json.Nodes;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Tests.Contracts;

public sealed class ContractJsonTests
{
    [Fact]
    public void ReadyStatusMatchesDesign()
    {
        var status = GatewayStatus.Ready(new ServerInfo
        {
            Launch = "a21",
            Channel = new ChannelEndpoint("203.0.113.7", 7001),
            Registration = true,
        });

        var json = Serialize(status);

        Assert.Equal(["status", "server"], Keys(json));
        Assert.Equal("ready", (string)json["status"]!);
        Assert.Equal(["launch", "channel", "registration"], Keys(json["server"]!.AsObject()));
        Assert.Equal(["host", "port"], Keys(json["server"]!["channel"]!.AsObject()));
    }

    [Fact]
    public void MaintenanceStatusHasOnlyStatus()
    {
        var json = Serialize(GatewayStatus.Maintenance());

        Assert.Equal(["status"], Keys(json));
        Assert.Equal("maintenance", (string)json["status"]!);
    }

    [Theory]
    [InlineData(UnavailableReasons.Server, "server")]
    [InlineData(UnavailableReasons.Pvf, "pvf")]
    public void UnavailableStatusHasReason(string reason, string expected)
    {
        var json = Serialize(GatewayStatus.Unavailable(reason));

        Assert.Equal(["status", "reason"], Keys(json));
        Assert.Equal("unavailable", (string)json["status"]!);
        Assert.Equal(expected, (string)json["reason"]!);
    }

    [Fact]
    public void DesignStatusSamplesDeserialize()
    {
        var ready = Deserialize<GatewayStatus>(
            """{ "status": "ready", "server": { "launch": "a21", "channel": { "host": "203.0.113.7", "port": 7001 }, "registration": true } }""");
        var pvf = Deserialize<GatewayStatus>("""{ "status": "unavailable", "reason": "pvf" }""");

        Assert.Equal(GatewayStates.Ready, ready.Status);
        Assert.Equal(7001, ready.Server!.Channel.Port);
        Assert.Equal(GatewayStates.Unavailable, pvf.Status);
        Assert.Equal(UnavailableReasons.Pvf, pvf.Reason);
        Assert.Null(pvf.Server);
    }

    [Fact]
    public void CredentialsRequestMatchesV1()
    {
        var json = Serialize(new CredentialsRequest("player1", "secret"));

        Assert.Equal(["loginId", "password"], Keys(json));
    }

    [Fact]
    public void RegisterResponseMatchesV1()
    {
        Assert.Equal(["loginId"], Keys(Serialize(new RegisterResponse("player1"))));
        Assert.Equal("player1", Deserialize<RegisterResponse>("""{"loginId":"player1"}""").LoginId);
    }

    [Fact]
    public void LoginResponseMatchesV1()
    {
        var json = Serialize(new LoginResponse(
            "1001",
            "ticket",
            new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero),
            new ChannelEndpoint("127.0.0.1", 7001)));

        Assert.Equal(["mId", "ticket", "expiresAtUtc", "channel"], Keys(json));
        Assert.Equal(["host", "port"], Keys(json["channel"]!.AsObject()));

        // v1 服务端写出的响应形状。
        var parsed = Deserialize<LoginResponse>(
            """{"mId":"1001","ticket":"t","expiresAtUtc":"2026-11-08T00:05:00+00:00","channel":{"host":"203.0.113.7","port":7001}}""");
        Assert.Equal("1001", parsed.MId);
        Assert.Equal("203.0.113.7", parsed.Channel.Host);
    }

    [Fact]
    public void ApiErrorMatchesV1()
    {
        Assert.Equal(["code", "message"], Keys(Serialize(new ApiError(ApiErrorCodes.Maintenance, "服务器维护中"))));
        var withFields = Serialize(new ApiError(
            ApiErrorCodes.InvalidRequest,
            "请求字段无效。",
            new Dictionary<string, string> { ["loginId"] = "too_short" }));
        Assert.Equal(["code", "message", "fieldErrors"], Keys(withFields));
        Assert.Equal("too_short", (string)withFields["fieldErrors"]!["loginId"]!);

        // v1 服务端在没有字段错误时写出 "fieldErrors": null。
        var parsed = Deserialize<ApiError>("""{"code":"invalid_credentials","message":"账号或密码错误。","fieldErrors":null}""");
        Assert.Equal("invalid_credentials", parsed.Code);
        Assert.Null(parsed.FieldErrors);
    }

    [Fact]
    public void ErrorCodesMatchPlan()
    {
        Assert.Equal("maintenance", ApiErrorCodes.Maintenance);
        Assert.Equal("server_unavailable", ApiErrorCodes.ServerUnavailable);
        Assert.Equal("pvf_mismatch", ApiErrorCodes.PvfMismatch);
        Assert.Equal("no_version", ApiErrorCodes.NoVersion);
    }

    [Fact]
    public void NoticeAndEventFieldNames()
    {
        var notice = Serialize(new NoticeItem
        {
            Id = 1,
            Title = "维护公告",
            Body = "正文",
            PublishedAt = DateTimeOffset.UnixEpoch,
        });
        var evt = Serialize(new EventItem
        {
            Id = 2,
            Name = "活动",
            Summary = "简介",
            StartsAt = DateTimeOffset.UnixEpoch,
            EndsAt = DateTimeOffset.UnixEpoch.AddDays(1),
            Carousel = true,
        });
        var openEnded = Serialize(new EventItem { Id = 3, Name = "常驻", Summary = "", Carousel = false });

        Assert.Equal(["id", "title", "body", "publishedAt"], Keys(notice));
        Assert.Equal(["id", "name", "summary", "startsAt", "endsAt", "carousel"], Keys(evt));
        Assert.Equal(["id", "name", "summary", "carousel"], Keys(openEnded));
    }

    [Fact]
    public void ChangelogFieldNames()
    {
        var page = Serialize(new ChangelogPage
        {
            Items =
            [
                new ChangelogEntry
                {
                    Kind = ChangelogKinds.Launcher,
                    Version = "1.4.0",
                    AddedAt = DateTimeOffset.UnixEpoch,
                    Notes = "修复",
                },
            ],
            Page = 1,
            PageSize = 20,
            Total = 1,
        });

        Assert.Equal(["items", "page", "pageSize", "total"], Keys(page));
        Assert.Equal(["kind", "version", "addedAt", "notes"], Keys(page["items"]![0]!.AsObject()));
        Assert.Equal("launcher", (string)page["items"]![0]!["kind"]!);
        Assert.Equal("content", ChangelogKinds.Content);
    }

    [Fact]
    public void ManifestFieldNamesMatchDesign()
    {
        var manifest = Serialize(new ContentManifest
        {
            Schema = 1,
            Version = "0.2.13",
            CreatedAt = DateTimeOffset.UnixEpoch,
            ObjectBase = "https://cdn.example.com/objects/",
            Files =
            [
                new ManifestFile { Path = "Script.pvf", Size = 1, Sha256 = new string('a', 64), Zsize = 1 },
                new ManifestFile { Path = "DNF.exe", Size = 1, Sha256 = new string('b', 64) },
            ],
            Protect = ["Launcher.ini"],
        });
        var launcher = Serialize(new LauncherManifest
        {
            Version = "1.4.1",
            Url = "https://cdn.example.com/launcher/x.zip",
            Sha256 = new string('c', 64),
            Size = 10,
            Signature = "sig",
        });

        Assert.Equal(["schema", "version", "createdAt", "objectBase", "files", "protect"], Keys(manifest));
        Assert.Equal(["path", "size", "sha256", "zsize"], Keys(manifest["files"]![0]!.AsObject()));
        Assert.Equal(["path", "size", "sha256"], Keys(manifest["files"]![1]!.AsObject()));
        Assert.Equal(["version", "url", "sha256", "size", "signature"], Keys(launcher));
    }

    [Fact]
    public void FindFileIgnoresCaseAndSeparator()
    {
        var manifest = new ContentManifest
        {
            Schema = 1,
            Version = "1",
            CreatedAt = DateTimeOffset.UnixEpoch,
            ObjectBase = "https://cdn.example.com/objects/",
            Files =
            [
                new ManifestFile { Path = "ImagePacks2/A.NPK", Size = 1, Sha256 = new string('a', 64) },
                new ManifestFile { Path = "Script.pvf", Size = 2, Sha256 = new string('b', 64) },
            ],
        };

        Assert.Equal(1, manifest.FindFile("imagepacks2\\a.npk")!.Size);
        Assert.Equal(2, manifest.FindPvf()!.Size);
        Assert.Null(manifest.FindFile("missing"));
        Assert.Null((manifest with { Files = [] }).FindPvf());
        Assert.Empty(manifest.Protect);
    }

    [Fact]
    public void UnknownFieldsAreIgnoredAndMissingRequiredFieldsFail()
    {
        var parsed = Deserialize<NoticeItem>(
            """{"id":1,"title":"t","body":"b","publishedAt":"2026-11-08T00:00:00Z","future":42}""");
        Assert.Equal(1, parsed.Id);

        Assert.Throws<JsonException>(() => Deserialize<NoticeItem>("""{"id":1,"title":"t"}"""));
        Assert.Throws<JsonException>(() => Deserialize<LoginResponse>("""{"mId":"1","ticket":"t"}"""));
    }

    [Fact]
    public void RoutesMatchPlan()
    {
        Assert.Equal("api/launcher/v2/status", GatewayRoutes.Status);
        Assert.Equal("api/launcher/v2/notices", GatewayRoutes.Notices);
        Assert.Equal("api/launcher/v2/events", GatewayRoutes.Events);
        Assert.Equal("api/launcher/v2/content", GatewayRoutes.Content);
        Assert.Equal("api/launcher/v2/launcher", GatewayRoutes.Launcher);
        Assert.Equal("api/launcher/v2/changelog", GatewayRoutes.Changelog);
        Assert.Equal("api/launcher/v2/changelog?page=2&pageSize=20", GatewayRoutes.ChangelogPage(2, 20));
        Assert.Equal("api/launcher/v2/register", GatewayRoutes.Register);
        Assert.Equal("api/launcher/v2/login", GatewayRoutes.Login);
        Assert.Equal("internal/v1/status", Dfo.Launcher.Contracts.GameServer.GameServerRoutes.Status);
    }

    private static JsonObject Serialize<T>(T value) =>
        JsonSerializer.SerializeToNode(value, ContractJson.Options)!.AsObject();

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, ContractJson.Options)!;

    private static string[] Keys(JsonObject json) => json.Select(p => p.Key).ToArray();
}
