using Dfo.Launcher.Contracts;

namespace Dfo.Launcher.Updates.Tests.Contracts;

public sealed class ReleaseVersionTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("1.4")]
    [InlineData("0.2.14")]
    [InlineData("1.4.0.7")]
    [InlineData("2147483647.0")]
    public void ValidVersionsParseAndKeepText(string text)
    {
        Assert.True(ReleaseVersion.TryParse(text, out var version));
        Assert.Equal(text, version.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("1.")]
    [InlineData(".1")]
    [InlineData("1..2")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.3-beta")]
    [InlineData("v1.2")]
    [InlineData(" 1.2")]
    [InlineData("1.2 ")]
    [InlineData("-1.2")]
    [InlineData("+1.2")]
    [InlineData("1.02")]
    [InlineData("01.2")]
    [InlineData("2147483648")]
    [InlineData("１.2")]
    public void InvalidVersionsAreRejected(string? text)
    {
        Assert.False(ReleaseVersion.TryParse(text, out var version));
        Assert.Null(version);
    }

    [Fact]
    public void ParseThrowsOnInvalid()
    {
        Assert.Throws<FormatException>(() => ReleaseVersion.Parse("1.x"));
    }

    [Theory]
    [InlineData("1.4", "1.4.0", 0)]
    [InlineData("1.4.0.0", "1.4", 0)]
    [InlineData("0.2.9", "0.2.10", -1)]
    [InlineData("0.2.14", "0.2.13", 1)]
    [InlineData("1.0", "0.99.99.99", 1)]
    [InlineData("1.4.0.1", "1.4", 1)]
    [InlineData("0", "0.0.0.1", -1)]
    public void ComparesBySegment(string left, string right, int expected)
    {
        var a = ReleaseVersion.Parse(left);
        var b = ReleaseVersion.Parse(right);

        Assert.Equal(expected, Math.Sign(a.CompareTo(b)));
        Assert.Equal(-expected, Math.Sign(b.CompareTo(a)));
        Assert.Equal(expected == 0, a == b);
        Assert.Equal(expected != 0, a != b);
        Assert.Equal(expected < 0, a < b);
        Assert.Equal(expected <= 0, a <= b);
        Assert.Equal(expected > 0, a > b);
        Assert.Equal(expected >= 0, a >= b);
        if (expected == 0)
        {
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
            Assert.True(a.Equals((object)b));
        }
    }

    [Fact]
    public void NullOrdering()
    {
        var version = ReleaseVersion.Parse("1.0");

        Assert.True(version > null);
        Assert.True(null < version);
        Assert.False(version == null);
        Assert.Equal(1, version.CompareTo(null));
    }

    [Fact]
    public void SortsInVersionOrder()
    {
        var sorted = new[] { "0.2.10", "0.2.9", "1.4", "0.10", "0.2.14" }
            .Select(ReleaseVersion.Parse)
            .Order()
            .Select(v => v.ToString());

        Assert.Equal(["0.2.9", "0.2.10", "0.2.14", "0.10", "1.4"], sorted);
    }
}
