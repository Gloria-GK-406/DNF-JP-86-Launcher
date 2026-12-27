using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>网关签发的下载链接：批量申请、缓存与刷新、未启用签发时回退直链、拒绝的映射。</summary>
public sealed class ObjectLinksTests
{
    private readonly LinksGateway gateway = new();
    private readonly Clock clock = new(new DateTimeOffset(2026, 11, 11, 4, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task RequestsTheObjectWithFollowingOnesAndReusesLinks()
    {
        var downloads = Downloads(20);
        var links = this.Create(downloads);

        var first = await links.GetAsync(downloads[0], CancellationToken.None);
        await links.GetAsync(downloads[5], CancellationToken.None);
        await links.GetAsync(downloads[16], CancellationToken.None);

        Assert.Equal("https", first.Scheme);
        Assert.Equal(2, this.gateway.Requests.Count);
        Assert.Equal(downloads.Take(GatewayObjectLinks.BatchSize).Select(Sha), this.gateway.Requests[0].Objects);
        Assert.Equal(downloads.Skip(16).Select(Sha), this.gateway.Requests[1].Objects);
        Assert.All(this.gateway.Requests, request => Assert.Equal("1.0.0", request.Version));
    }

    [Fact]
    public async Task LinksCloseToExpiryAreRequestedAgainAlone()
    {
        var downloads = Downloads(3);
        this.gateway.Lifetime = TimeSpan.FromSeconds(60);
        var links = this.Create(downloads);
        await links.GetAsync(downloads[0], CancellationToken.None);

        this.clock.Advance(TimeSpan.FromSeconds(29));
        await links.GetAsync(downloads[1], CancellationToken.None);
        Assert.Single(this.gateway.Requests);

        this.clock.Advance(TimeSpan.FromSeconds(2));
        await links.GetAsync(downloads[1], CancellationToken.None);

        Assert.Equal(2, this.gateway.Requests.Count);
        Assert.Equal([Sha(downloads[1])], this.gateway.Requests[1].Objects);
    }

    [Fact]
    public async Task InvalidatedLinkIsRequestedAgain()
    {
        var downloads = Downloads(2);
        var links = this.Create(downloads);
        await links.GetAsync(downloads[0], CancellationToken.None);

        links.Invalidate(downloads[0]);
        await links.GetAsync(downloads[0], CancellationToken.None);

        Assert.Equal([Sha(downloads[0])], this.gateway.Requests[1].Objects);
    }

    [Theory]
    [InlineData(ApiErrorCodes.DownloadSigningDisabled, 404)]
    [InlineData("not_found", 404)]
    public async Task WithoutSigningTheSessionUsesDirectLinks(string code, int status)
    {
        var downloads = Downloads(2);
        this.gateway.Error = (code, "x", status);
        var links = this.Create(downloads);

        Assert.Equal(downloads[0].ObjectUri, await links.GetAsync(downloads[0], CancellationToken.None));
        Assert.Equal(downloads[1].ObjectUri, await links.GetAsync(downloads[1], CancellationToken.None));

        Assert.True(links.IsDirect);
        Assert.Single(this.gateway.Requests);
    }

    [Fact]
    public async Task QuotaAndVersionRejectionsStopTheDownload()
    {
        var downloads = Downloads(1);
        this.gateway.Error = (ApiErrorCodes.DownloadQuotaExceeded, "今天的下载额度已用完", 429);
        var quota = await Assert.ThrowsAsync<DownloadLinkException>(() => this.Create(downloads).GetAsync(downloads[0], CancellationToken.None));
        Assert.Equal(DownloadErrors.QuotaExceeded, quota.Code);
        Assert.Equal("今天的下载额度已用完", quota.Message);

        this.gateway.Error = (ApiErrorCodes.VersionMismatch, "x", 409);
        var version = await Assert.ThrowsAsync<DownloadLinkException>(() => this.Create(downloads).GetAsync(downloads[0], CancellationToken.None));
        Assert.Equal(DownloadErrors.ObjectMissing, version.Code);
    }

    [Fact]
    public async Task NetworkErrorsAndMissingLinksAreRetriable()
    {
        var downloads = Downloads(1);
        this.gateway.Error = (GatewayClientErrors.NetworkError, "x", null);
        await Assert.ThrowsAsync<IOException>(() => this.Create(downloads).GetAsync(downloads[0], CancellationToken.None));

        this.gateway.Error = null;
        this.gateway.Scheme = "http";
        await Assert.ThrowsAsync<IOException>(() => this.Create(downloads).GetAsync(downloads[0], CancellationToken.None));
    }

    private GatewayObjectLinks Create(IReadOnlyList<PlannedDownload> downloads)
    {
        this.gateway.Clock = this.clock;
        return new GatewayObjectLinks(this.gateway, "1.0.0", downloads, this.clock);
    }

    private static string Sha(PlannedDownload download) => download.File.Sha256;

    private static List<PlannedDownload> Downloads(int count) =>
        [.. Enumerable.Range(0, count).Select(i =>
        {
            var sha = i.ToString("x2", System.Globalization.CultureInfo.InvariantCulture).PadLeft(64, '0');
            var file = new ManifestFile { Path = $"f{i}.dat", Size = 10, Sha256 = sha };
            return new PlannedDownload(file, new Uri($"https://cdn.example.com/objects/{sha[..2]}/{sha}"), 10);
        })];

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset now = now;

        public override DateTimeOffset GetUtcNow() => this.now;

        public void Advance(TimeSpan delta) => this.now += delta;
    }

    /// <summary>只实现签发接口的网关：按请求的对象返回 https 链接，或返回设定的错误。</summary>
    private sealed class LinksGateway : IGatewayClient
    {
        public List<DownloadLinksRequest> Requests { get; } = [];

        public TimeProvider Clock { get; set; } = TimeProvider.System;

        public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(10);

        public string Scheme { get; set; } = "https";

        public (string Code, string Message, int? Status)? Error { get; set; }

        public Task<GatewayResult<DownloadLinksResponse>> RequestDownloadLinksAsync(DownloadLinksRequest request, CancellationToken cancellationToken)
        {
            this.Requests.Add(request);
            if (this.Error is { } error)
            {
                return Task.FromResult(new GatewayResult<DownloadLinksResponse>(null, error.Code, error.Message, null, error.Status));
            }

            var links = request.Objects.Select(sha => new DownloadLink(sha, $"{this.Scheme}://bucket.example.com/{sha}?q-signature=x")).ToList();
            return Task.FromResult(new GatewayResult<DownloadLinksResponse>(new DownloadLinksResponse(this.Clock.GetUtcNow() + this.Lifetime, links)));
        }

        public Task<GatewayResult<LauncherDownloadResponse>> RequestLauncherDownloadAsync(LauncherDownloadRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<GatewayStatus>> GetStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<IReadOnlyList<NoticeItem>>> GetNoticesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<IReadOnlyList<EventItem>>> GetEventsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<ChangelogPage>> GetChangelogAsync(int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<string>> GetContentManifestJsonAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<string>> GetLauncherManifestJsonAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<PasswordChanged>> ChangePasswordAsync(PasswordChangeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<RegisterResponse>> RegisterAsync(string loginId, string password, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GatewayResult<LoginResponse>> LoginAsync(string loginId, string password, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }
}
