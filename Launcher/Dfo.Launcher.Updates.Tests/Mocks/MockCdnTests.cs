using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Updates.Tests.Mocks;

public sealed class MockCdnTests : IAsyncLifetime
{
    private const string ObjectPath = "objects/ab/ab12cd34";

    private readonly TempDirectory root = new("dfo-mockcdn-tests");
    private readonly byte[] content = RandomNumberGenerator.GetBytes(64 * 1024);
    private MockCdn cdn = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        this.root.WriteFile(ObjectPath, this.content);
        this.root.WriteFile("manifests/content-1.0.0.json", "{}"u8.ToArray());
        this.root.WriteFile(".well-known/hidden.dat", [1, 2, 3]);
        this.cdn = await MockCdn.StartAsync(this.root.Path);
        this.client = new HttpClient { BaseAddress = this.cdn.BaseUri };
    }

    public async Task DisposeAsync()
    {
        this.client.Dispose();
        await this.cdn.DisposeAsync();
        this.root.Dispose();
    }

    [Fact]
    public async Task ServesExtensionlessObjectsAsOctetStream()
    {
        using var response = await this.client.GetAsync(ObjectPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(this.content, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("bytes", Assert.Single(response.Headers.AcceptRanges));
    }

    [Fact]
    public async Task ServesDotDirectories()
    {
        using var response = await this.client.GetAsync(".well-known/hidden.dat");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([1, 2, 3], await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task RangeRequestReturnsPartialContent()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ObjectPath);
        request.Headers.Range = new RangeHeaderValue(1000, null);

        using var response = await this.client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(this.content[1000..], await response.Content.ReadAsByteArrayAsync());
        var contentRange = response.Content.Headers.ContentRange!;
        Assert.Equal(1000, contentRange.From);
        Assert.Equal(this.content.Length - 1, contentRange.To);
        Assert.Equal(this.content.Length, contentRange.Length);

        var entry = Assert.Single(this.cdn.Requests);
        Assert.Equal("GET", entry.Method);
        Assert.Equal("/" + ObjectPath, entry.Path);
        Assert.Equal("bytes=1000-", entry.Range);
        Assert.Equal(206, entry.StatusCode);
    }

    [Fact]
    public async Task DeletedFileReturnsNotFound()
    {
        using (var before = await this.client.GetAsync(ObjectPath))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        File.Delete(this.root.PathOf(ObjectPath));
        using var after = await this.client.GetAsync(ObjectPath);

        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
        Assert.Equal(new int?[] { 200, 404 }, this.cdn.Requests.Select(request => request.StatusCode));
        Assert.All(this.cdn.Requests, request => Assert.Null(request.Range));
    }

    [Fact]
    public async Task FileCanBeDeletedWhileAResponseIsStillSendingIt()
    {
        // 客户端不读响应体时服务端写不完，文件一直被这个响应打开着；删除仍应成功，之后的请求得到 404。
        const string LargePath = "objects/la/large";
        var large = RandomNumberGenerator.GetBytes(32 * 1024 * 1024);
        this.root.WriteFile(LargePath, large);

        using var slowResponse = await this.client.GetAsync(LargePath, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, slowResponse.StatusCode);

        File.Delete(this.root.PathOf(LargePath));
        using (var after = await this.client.GetAsync(LargePath))
        {
            Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
        }

        // 已开始的响应照常读完删除前的内容。
        Assert.Equal(large, await slowResponse.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task RequestsAreRecordedInArrivalOrderWhileStillInProgress()
    {
        // 32 MiB 远大于本机套接字与 Kestrel 的缓冲：客户端不读响应体时，服务端写不完，第一个请求一直处理中。
        const string LargePath = "objects/la/large";
        using (var stream = new FileStream(this.root.WriteFile(LargePath, []), FileMode.Open))
        {
            stream.SetLength(32L * 1024 * 1024);
        }

        using var slow = new HttpRequestMessage(HttpMethod.Get, LargePath);
        slow.Headers.Range = new RangeHeaderValue(4096, null);
        using var slowResponse = await this.client.SendAsync(slow, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.PartialContent, slowResponse.StatusCode);

        // 收到响应头时，第一个请求已经有记录，状态码也已补上，尽管它的响应体还没写完。
        var first = Assert.Single(this.cdn.Requests);
        Assert.Equal("/" + LargePath, first.Path);
        Assert.Equal("bytes=4096-", first.Range);
        Assert.Equal(206, first.StatusCode);

        using (var fast = await this.client.GetAsync(ObjectPath))
        {
            Assert.Equal(HttpStatusCode.OK, fast.StatusCode);
        }

        // 后到、先完成的请求排在后面：顺序是到达顺序，不是完成顺序。
        Assert.Equal(
            new[] { ("/" + LargePath, (int?)206), ("/" + ObjectPath, (int?)200) },
            this.cdn.Requests.Select(request => (request.Path, request.StatusCode)));
        Assert.True(this.cdn.Requests[0].ReceivedAt <= this.cdn.Requests[1].ReceivedAt);
    }

    [Fact]
    public async Task RequestsEndpointIsOnlyExposedWhenEnabled()
    {
        using (var hidden = await this.client.GetAsync("mock/requests"))
        {
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        }

        await using var standalone = await MockCdn.StartAsync(this.root.Path, controlEndpoints: true);
        using var http = new HttpClient { BaseAddress = standalone.BaseUri };
        using var request = new HttpRequestMessage(HttpMethod.Get, ObjectPath);
        request.Headers.Range = new RangeHeaderValue(0, 9);
        using (var partial = await http.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(this.content[..10], await partial.Content.ReadAsByteArrayAsync());
        }

        var recorded = await http.GetFromJsonAsync<List<MockCdnRequest>>("mock/requests", ContractJson.Options);

        var entry = Assert.Single(recorded!);
        Assert.Equal("bytes=0-9", entry.Range);
        Assert.Equal(206, entry.StatusCode);
    }

    [Fact]
    public async Task MissingRootIsRejected()
    {
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => MockCdn.StartAsync(this.root.PathOf("does-not-exist")));
    }
}
