using System.Net;
using System.Net.Http.Headers;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Mocks;

namespace Dfo.Launcher.Updates.Tests.Mocks;

public sealed class MockCliTests
{
    private const string Pvf = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task GameServerPrintsAddressAndStopsOnCancel()
    {
        var (exitCode, baseUri) = await RunUntilListeningAsync(
            ["gameserver", "--port", "0", "--token", "t0k", "--pvf", Pvf, "--channel-host", "198.51.100.1", "--channel-port", "7101"],
            async http =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, GameServerRoutes.Status);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "t0k");
                using var response = await http.SendAsync(request);
                var result = GameServerStatusValidator.Parse(await response.Content.ReadAsStringAsync());
                Assert.True(result.IsValid, string.Join(" ", result.Errors));
                Assert.Equal(new Dfo.Launcher.Contracts.ChannelEndpoint("198.51.100.1", 7101), result.Status!.Channel);

                using var requests = await http.GetAsync("mock/requests");
                Assert.Equal(HttpStatusCode.OK, requests.StatusCode);
            });

        Assert.Equal(0, exitCode);
        Assert.Equal("127.0.0.1", baseUri.Host);
    }

    [Fact]
    public async Task GameServerTokenCanComeFromEnvironment()
    {
        var (exitCode, _) = await RunUntilListeningAsync(
            ["gameserver", "--port", "0", "--pvf", Pvf],
            async http =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, GameServerRoutes.Status);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "env-t0k");
                using var response = await http.SendAsync(request);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            },
            name => name == MockCli.TokenEnvironmentVariable ? "env-t0k" : null);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task GameServerWithoutTokenOrEnvironmentIsUsageError()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await MockCli.RunAsync(
            ["gameserver", "--port", "0", "--pvf", Pvf], stdout, stderr, CancellationToken.None, _ => null);

        Assert.Equal(2, exitCode);
        Assert.Contains(MockCli.TokenEnvironmentVariable, stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CdnPrintsAddressAndServesRoot()
    {
        using var root = new TempDirectory("dfo-mockcli-tests");
        root.WriteFile("a.bin", [9, 8, 7]);

        var (exitCode, _) = await RunUntilListeningAsync(
            ["cdn", "--port", "0", "--root", root.Path],
            async http => Assert.Equal([9, 8, 7], await http.GetByteArrayAsync("a.bin")));

        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData]
    [InlineData("unknown")]
    [InlineData("gameserver", "--port", "0", "--token", "t")]
    [InlineData("gameserver", "--port", "70000", "--token", "t", "--pvf", Pvf)]
    [InlineData("cdn", "--port", "0", "--root")]
    [InlineData("cdn", "--port", "0", "--root", "Z:\\definitely\\missing\\dir")]
    public async Task InvalidArgumentsReturnUsageError(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await MockCli.RunAsync(args, stdout, stderr, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Empty(stdout.ToString());
        Assert.Contains("用法", stderr.ToString(), StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, Uri BaseUri)> RunUntilListeningAsync(
        string[] args,
        Func<HttpClient, Task> probe,
        Func<string, string?>? environment = null)
    {
        var output = new StringWriter();
        var stdout = TextWriter.Synchronized(output);
        using var stop = new CancellationTokenSource();
        var run = MockCli.RunAsync(args, stdout, TextWriter.Null, stop.Token, environment ?? (_ => null));
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            string text;
            while (!(text = output.ToString()).Contains('\n', StringComparison.Ordinal))
            {
                Assert.False(run.IsCompleted, "mock 提前退出。");
                Assert.True(DateTime.UtcNow < deadline, "等待 listening 输出超时。");
                await Task.Delay(20);
            }

            var line = text.Trim();
            Assert.StartsWith("listening: http://127.0.0.1:", line, StringComparison.Ordinal);
            var baseUri = new Uri(line["listening: ".Length..] + "/");
            using (var http = new HttpClient { BaseAddress = baseUri })
            {
                await probe(http);
            }

            stop.Cancel();
            return (await run.WaitAsync(TimeSpan.FromSeconds(20)), baseUri);
        }
        finally
        {
            stop.Cancel();
            await run.ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }
}
