using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Services;

namespace Dfo.Launcher.Gateway.Tests;

public sealed class ServerAddressTests
{
    [Theory]
    [InlineData("127.0.0.1:7080", "http://127.0.0.1:7080/")]
    [InlineData("10.0.0.12:7080/", "http://10.0.0.12:7080/")]
    [InlineData("game.example.com", "http://game.example.com/")]
    [InlineData("localhost:7080", "http://localhost:7080/")]
    [InlineData("http://10.0.0.12:7080", "http://10.0.0.12:7080/")]
    [InlineData("https://game.example.com/", "https://game.example.com/")]
    [InlineData("HTTP://Game.Example.com:8443", "http://game.example.com:8443/")]
    [InlineData("  [::1]:7080  ", "http://[::1]:7080/")]
    public void NormalizesToBaseAddress(string input, string expected)
    {
        Assert.Equal(expected, ServerAddress.Normalize(input).AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://host")]
    [InlineData("http://host/path")]
    [InlineData("http://host/?a=1")]
    [InlineData("http://host/#x")]
    [InlineData("http://user:pass@host/")]
    [InlineData("host:notaport")]
    public void RejectsInvalidAddresses(string input)
    {
        var error = Assert.Throws<GatewayValidationException>(() => ServerAddress.Normalize(input));

        Assert.Contains("address", error.FieldErrors!.Keys);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("line\nbreak")]
    [InlineData("中文")]
    public void RejectsInvalidTokens(string token)
    {
        Assert.Throws<GatewayValidationException>(() => ServerAddress.ValidateToken(token));
    }

    [Theory]
    [InlineData("abcdefgh1234", "••••1234")]
    [InlineData("abcd1234", "••••1234")]
    [InlineData("abc1234", "••••")]
    [InlineData("", "••••")]
    public void MasksToken(string token, string expected)
    {
        Assert.Equal(expected, ServerAddress.MaskToken(token));
    }
}
