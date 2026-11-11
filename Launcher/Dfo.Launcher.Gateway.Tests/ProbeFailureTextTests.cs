using System.Net.Http;
using Dfo.Launcher.Gateway.Servers;

namespace Dfo.Launcher.Gateway.Tests;

public sealed class ProbeFailureTextTests
{
    [Theory]
    [InlineData(HttpRequestError.ConnectionError, "无法连接")]
    [InlineData(HttpRequestError.NameResolutionError, "域名解析失败")]
    [InlineData(HttpRequestError.ResponseEnded, "对方未返回响应就断开")]
    [InlineData(HttpRequestError.InvalidResponse, "对方回应的不是 HTTP")]
    [InlineData(HttpRequestError.HttpProtocolError, "对方回应的不是 HTTP")]
    [InlineData(HttpRequestError.SecureConnectionError, "TLS 握手失败")]
    [InlineData(HttpRequestError.VersionNegotiationError, "HTTP 版本协商失败")]
    [InlineData(HttpRequestError.ConfigurationLimitExceeded, "响应超出限制")]
    [InlineData(HttpRequestError.Unknown, "网络错误")]
    [InlineData(HttpRequestError.ProxyTunnelError, "网络错误")]
    public void FailureIsDescribedInChinese(HttpRequestError error, string expected) =>
        Assert.Equal(expected, GameServerClient.DescribeFailure(error));
}
