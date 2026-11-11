using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using Dfo.Launcher.Updates.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Launcher.Tests.Gateway;

/// <summary>
/// 从 v1 <c>LauncherApiClientTests</c> 迁来、Updates 测试里没有对应项的断言，改为针对启动器现在使用的 <see cref="GatewayClient"/>：
/// 默认工厂真实跨 Kestrel 不跟随 307/308（凭据不会被转发到第二跳）、卡住的错误响应体同样受操作超时约束、
/// 调用者在卡住的响应体期间取消后仍可恢复。
/// </summary>
public sealed class GatewayClientCarryoverTests
{
    private const string StatusBody = """{"status":"maintenance"}""";

    [Theory]
    [InlineData(StatusCodes.Status307TemporaryRedirect)]
    [InlineData(StatusCodes.Status308PermanentRedirect)]
    public async Task Default_factory_never_forwards_credentials_across_redirects(int redirectStatus)
    {
        const string secret = "redirect-password-sentinel";
        var captureCalls = 0;
        string? capturedBody = null;
        await using var capture = await KestrelServer.StartAsync(app =>
            app.MapPost("/capture", async context =>
            {
                Interlocked.Increment(ref captureCalls);
                using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
                capturedBody = await reader.ReadToEndAsync(context.RequestAborted);
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            }));
        var firstHopCalls = 0;
        await using var redirect = await KestrelServer.StartAsync(app =>
        {
            app.MapPost("/api/launcher/v2/login", context =>
            {
                Interlocked.Increment(ref firstHopCalls);
                context.Response.StatusCode = redirectStatus;
                context.Response.Headers.Location = new Uri(capture.BaseAddress, "capture").AbsoluteUri;
                return Task.CompletedTask;
            });
            app.MapGet("/api/launcher/v2/status", () => Results.Text(StatusBody, "application/json"));
        });
        using var client = GatewayClient.Create(redirect.BaseAddress, TimeSpan.FromSeconds(2));

        var result = await client.LoginAsync("player", secret, CancellationToken.None);
        var normalLoopback = await client.GetStatusAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(GatewayClientErrors.RedirectNotAllowed, result.ErrorCode);
        Assert.DoesNotContain(secret, result.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(1, Volatile.Read(ref firstHopCalls));
        Assert.Equal(0, Volatile.Read(ref captureCalls));
        Assert.Null(capturedBody);
        Assert.True(normalLoopback.Succeeded);
    }

    [Theory]
    [InlineData(StatusCodes.Status200OK)]
    [InlineData(StatusCodes.Status503ServiceUnavailable)]
    public async Task Operation_timeout_covers_stalled_success_and_error_bodies_and_retry_recovers(int stalledStatus)
    {
        var handler = new StalledBodyHandler((HttpStatusCode)stalledStatus);
        using var client = new GatewayClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://gateway.example/") },
            TimeSpan.FromMilliseconds(150));
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var stopwatch = Stopwatch.StartNew();

        var timeout = await client.GetStatusAsync(watchdog.Token);
        stopwatch.Stop();
        var recovered = await client.GetStatusAsync(CancellationToken.None);

        Assert.False(watchdog.IsCancellationRequested);
        Assert.Equal(GatewayClientErrors.RequestTimeout, timeout.ErrorCode);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(1));
        Assert.True(recovered.Succeeded);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task Caller_cancellation_during_a_stalled_body_propagates_and_retry_recovers()
    {
        var handler = new StalledBodyHandler(HttpStatusCode.OK);
        using var client = new GatewayClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://gateway.example/") },
            TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetStatusAsync(cancellation.Token));
        var recovered = await client.GetStatusAsync(CancellationToken.None);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(recovered.Succeeded);
        Assert.Equal(2, handler.RequestCount);
    }

    private sealed class StalledBodyHandler(HttpStatusCode stalledStatus) : HttpMessageHandler
    {
        private int requestCount;

        public int RequestCount => Volatile.Read(ref this.requestCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref this.requestCount) == 1)
            {
                var stalled = new HttpResponseMessage(stalledStatus) { Content = new StreamContent(new StalledStream()) };
                stalled.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                return Task.FromResult(stalled);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(StatusBody, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class KestrelServer(WebApplication application, Uri baseAddress) : IAsyncDisposable
    {
        public Uri BaseAddress { get; } = baseAddress;

        public static async Task<KestrelServer> StartAsync(Action<WebApplication> configure)
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var application = builder.Build();
            configure(application);
            await application.StartAsync();
            var addresses = application.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            return new KestrelServer(application, new Uri(Assert.Single(addresses) + "/"));
        }

        public async ValueTask DisposeAsync()
        {
            await application.StopAsync();
            await application.DisposeAsync();
        }
    }
}
