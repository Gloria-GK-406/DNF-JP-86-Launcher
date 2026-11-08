using System.Net;
using System.Text.RegularExpressions;
using Dfo.Launcher.Gateway.Admin;
using Dfo.Launcher.Gateway.Tests.Infrastructure;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>托管运营后台静态页的冒烟测试：<c>/admin</c>、<c>/admin/</c> 返回页面，资源可下载且不引用外部地址，管理 API 不受影响。</summary>
public sealed partial class AdminPageTests : IAsyncLifetime
{
    private GatewayTestHost host = null!;

    public async Task InitializeAsync() => this.host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await this.host.DisposeAsync();

    [Theory]
    [InlineData("/admin/")]
    [InlineData("/admin")]
    public async Task AdminPathServesIndexWithoutLogin(string path)
    {
        using var response = await this.host.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith("/admin/", response.RequestMessage!.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("/admin/admin.js", html, StringComparison.Ordinal);
        Assert.Contains("/admin/admin.css", html, StringComparison.Ordinal);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal(AdminPage.ContentSecurityPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("/admin/admin.css", "text/css")]
    [InlineData("/admin/admin.js", "text/javascript")]
    public async Task AssetsAreServedAndLocal(string path, string mediaType)
    {
        using var response = await this.host.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotMatch(ExternalReference(), text);
    }

    [Fact]
    public async Task IndexHasNoExternalReferences()
    {
        var html = await this.host.Client.GetStringAsync("/admin/");

        Assert.DoesNotMatch(ExternalReference(), html);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManagementApiStillAnswersJson()
    {
        using var session = await this.host.Client.GetAsync("/admin/api/session");
        using var overview = await this.host.Client.GetAsync("/admin/api/overview");
        using var missing = await this.host.Client.GetAsync("/admin/nope.js");

        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.Equal("application/json", session.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Unauthorized, overview.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    // src/href/url()/@import 指向 http(s) 或协议相对地址都算外部引用（不加 CDN 脚本、外部字体）。
    [GeneratedRegex(@"(src|href)\s*=\s*[""']?(https?:)?//|url\(\s*[""']?(https?:)?//|@import", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalReference();
}
