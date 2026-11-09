using Dfo.Launcher.Standalone.Configuration;

namespace Dfo.Launcher.Standalone.Tests.Configuration;

public sealed class StandaloneConfigurationParserTests
{
    private const string StructureMessage = "Launcher.ini 只能包含 [Launcher] 下的 BaseUrl 与 Token。";
    private const string BaseUrlInvalid = "Launcher.ini 中的 BaseUrl 无效。";
    private const string TokenInvalid = "Launcher.ini 中的 Token 无效。";

    [Theory]
    [InlineData("https://game.example.test", "https://game.example.test/")]
    [InlineData("https://game.example.test/", "https://game.example.test/")]
    [InlineData("https://Game.Example.Test:8443/", "https://game.example.test:8443/")]
    [InlineData("https://203.0.113.7:443", "https://203.0.113.7/")]
    [InlineData("http://localhost:8080/", "http://localhost:8080/")]
    [InlineData("http://LOCALHOST:8080", "http://localhost:8080/")]
    [InlineData("http://127.0.0.1:8080/", "http://127.0.0.1:8080/")]
    [InlineData("http://127.0.0.1", "http://127.0.0.1/")]
    [InlineData("http://[::1]:8080/", "http://[::1]:8080/")]
    public void Accepts_https_anywhere_and_http_on_loopback_and_normalizes_to_the_root(string baseUrl, string expected)
    {
        var token = TestTokens.Create();

        var configuration = StandaloneConfigurationParser.Parse(Ini(baseUrl, token));

        Assert.Equal(new Uri(expected), configuration.BaseUrl);
        Assert.Equal(expected, configuration.BaseUrl.AbsoluteUri);
        Assert.Equal(token, configuration.Token);
    }

    [Theory]
    [InlineData("http://192.168.1.2:8080/")]
    [InlineData("http://game.example.test/")]
    [InlineData("http://0.0.0.0:8080/")]
    [InlineData("https://game.example.test/api")]
    [InlineData("https://game.example.test/api/")]
    [InlineData("http://127.0.0.1:8080/api/gate/v1/")]
    [InlineData("http://127.0.0.1:8080//")]
    [InlineData("https://game.example.test/?a=1")]
    [InlineData("https://game.example.test/?")]
    [InlineData("https://game.example.test/#top")]
    [InlineData("https://game.example.test/#")]
    [InlineData("https://user:pass@game.example.test/")]
    [InlineData("http://user@127.0.0.1/")]
    [InlineData("ftp://127.0.0.1/")]
    [InlineData("file:///C:/Games/DNF/")]
    [InlineData("ws://127.0.0.1:8080/")]
    [InlineData("127.0.0.1:8080")]
    [InlineData("//127.0.0.1:8080/")]
    [InlineData("/api/gate/v1")]
    [InlineData("not a url")]
    public void Rejects_an_unsafe_or_non_root_BaseUrl_naming_the_key_without_echoing_values(string baseUrl)
    {
        var token = TestTokens.Create();

        var exception = Assert.Throws<LauncherConfigurationException>(
            () => StandaloneConfigurationParser.Parse(Ini(baseUrl, token)));

        Assert.Equal(BaseUrlInvalid, exception.Message);
        Assert.DoesNotContain(token, exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_32_character_token_is_the_shortest_accepted_and_surrounding_spaces_are_trimmed()
    {
        var token = TestTokens.Create()[..32];

        var configuration = StandaloneConfigurationParser.Parse(Ini("http://127.0.0.1:8080/", "  " + token + "\t"));

        Assert.Equal(token, configuration.Token);
    }

    [Fact]
    public void A_token_may_contain_equals_signs_and_any_visible_ascii()
    {
        var token = "=" + TestTokens.Create() + "=!~\"[]";

        var configuration = StandaloneConfigurationParser.Parse(Ini("http://127.0.0.1:8080/", token));

        Assert.Equal(token, configuration.Token);
    }

    public static TheoryData<string> InvalidTokens()
    {
        var random = TestTokens.Create();
        return new TheoryData<string>
        {
            random[..31],
            "too-short",
            random[..20] + " " + random[20..],
            random[..20] + "\t" + random[20..],
            random + "é",
            random + "密",
            random + "\u007f",
        };
    }

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public void Rejects_a_short_or_non_visible_ascii_token_without_echoing_it(string token)
    {
        var exception = Assert.Throws<LauncherConfigurationException>(
            () => StandaloneConfigurationParser.Parse(Ini("http://127.0.0.1:8080/", token)));

        Assert.Equal(TokenInvalid, exception.Message);
        Assert.DoesNotContain(token.Trim(), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_or_empty_keys_name_the_key()
    {
        var token = TestTokens.Create();

        AssertError("Launcher.ini 缺少 Token。", "[Launcher]\nBaseUrl=http://127.0.0.1:8080/\n");
        AssertError("Launcher.ini 缺少 BaseUrl。", $"[Launcher]\nToken={token}\n");
        AssertError("Launcher.ini 中的 Token 为空。", "[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken=\n");
        AssertError("Launcher.ini 中的 Token 为空。", "[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken=   \n");
        AssertError("Launcher.ini 中的 BaseUrl 为空。", $"[Launcher]\nBaseUrl=\nToken={token}\n");
        AssertError("Launcher.ini 缺少 [Launcher] 节。", string.Empty);
        AssertError("Launcher.ini 缺少 [Launcher] 节。", "; 只有注释\n");
    }

    [Fact]
    public void Duplicate_keys_name_the_key()
    {
        var token = TestTokens.Create();

        AssertError(
            "Launcher.ini 中的 BaseUrl 重复。",
            $"[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={token}\nBaseUrl=http://127.0.0.1:8080/\n");
        AssertError(
            "Launcher.ini 中的 Token 重复。",
            $"[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={token}\nToken={token}\n",
            token);
    }

    [Theory]
    [InlineData("[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={0}\nTimeout=10\n")]
    [InlineData("[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={0}\n[Launcher]\n")]
    [InlineData("[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={0}\n[Other]\n")]
    [InlineData("[Other]\nBaseUrl=http://127.0.0.1:8080/\nToken={0}\n")]
    [InlineData("BaseUrl=http://127.0.0.1:8080/\n[Launcher]\nToken={0}\n")]
    [InlineData("[launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={0}\n")]
    [InlineData("[Launcher]\nbaseurl=http://127.0.0.1:8080/\nToken={0}\n")]
    [InlineData("[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={0}\nstray line\n")]
    [InlineData("[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={0}\n=value\n")]
    public void Unknown_keys_extra_sections_and_stray_lines_are_rejected(string template)
    {
        var token = TestTokens.Create();

        AssertError(StructureMessage, string.Format(System.Globalization.CultureInfo.InvariantCulture, template, token), token);
    }

    [Fact]
    public void Comment_and_blank_lines_are_ignored()
    {
        var token = TestTokens.Create();
        var text = $"; 单机启动器\r\n# Token=commented-out-value\r\n\r\n[Launcher]\r\n  ; BaseUrl=https://ignored.example.test/\r\nBaseUrl = http://127.0.0.1:8080/ \r\n# Unknown=1\r\nToken = {token}\r\n";

        var configuration = StandaloneConfigurationParser.Parse(text);

        Assert.Equal(new Uri("http://127.0.0.1:8080/"), configuration.BaseUrl);
        Assert.Equal(token, configuration.Token);
    }

    [Fact]
    public void ToString_and_interpolation_never_show_the_token()
    {
        var token = TestTokens.Create();
        var configuration = StandaloneConfigurationParser.Parse(Ini("http://127.0.0.1:8080/", token));

        var text = configuration.ToString();
        var interpolated = $"{configuration}";

        Assert.DoesNotContain(token, text, StringComparison.Ordinal);
        Assert.DoesNotContain(token, interpolated, StringComparison.Ordinal);
        Assert.Contains("http://127.0.0.1:8080/", text, StringComparison.Ordinal);
        Assert.Contains("***", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_shipped_example_leaves_the_token_commented_out_and_is_rejected_as_is()
    {
        var example = Path.Combine(AppContext.BaseDirectory, "Launcher.ini.example");
        Assert.True(File.Exists(example), "Launcher.ini.example 应复制到输出目录。");

        var exception = Assert.Throws<LauncherConfigurationException>(
            () => StandaloneConfigurationParser.Parse(File.ReadAllText(example)));

        Assert.Equal("Launcher.ini 缺少 Token。", exception.Message);
    }

    private static string Ini(string baseUrl, string token) =>
        $"[Launcher]\nBaseUrl={baseUrl}\nToken={token}\n";

    private static void AssertError(string expected, string text, string? secret = null)
    {
        var exception = Assert.Throws<LauncherConfigurationException>(() => StandaloneConfigurationParser.Parse(text));
        Assert.Equal(expected, exception.Message);
        if (secret is not null)
        {
            Assert.DoesNotContain(secret, exception.ToString(), StringComparison.Ordinal);
        }
    }
}

public sealed class StandaloneConfigurationSourceTests
{
    [Fact]
    public void Reads_Launcher_ini_from_the_game_directory_every_time()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"dfo-standalone-ini-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var source = StandaloneConfigurationSource.ForGameDirectory(directory);
            var path = Path.Combine(directory, "Launcher.ini");
            var first = TestTokens.Create();
            var second = TestTokens.Create();

            File.WriteAllText(path, $"[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={first}\n");
            Assert.Equal(first, source.Read().Token);
            File.WriteAllText(path, $"[Launcher]\nBaseUrl=http://127.0.0.1:8080/\nToken={second}\n");
            Assert.Equal(second, source.Read().Token);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void A_missing_file_is_a_configuration_error()
    {
        var source = new StandaloneConfigurationSource(
            Path.Combine(Path.GetTempPath(), $"dfo-standalone-missing-{Guid.NewGuid():N}", "Launcher.ini"));

        var exception = Assert.Throws<LauncherConfigurationException>(source.Read);

        Assert.Equal(StandaloneConfigurationSource.ReadFailedMessage, exception.Message);
    }
}
