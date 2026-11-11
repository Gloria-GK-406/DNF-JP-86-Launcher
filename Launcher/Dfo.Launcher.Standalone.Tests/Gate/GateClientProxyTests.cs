using System.Net;
using System.Net.Http;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Standalone.Gate;

namespace Dfo.Launcher.Standalone.Tests.Gate;

/// <summary><see cref="HttpClient.DefaultProxy"/> 是进程级状态：改它的用例集中在这里，且不与其他用例并行。</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DefaultProxyCollection
{
    public const string Name = "DefaultProxy";
}

[Collection(DefaultProxyCollection.Name)]
public sealed class GateClientProxyTests
{
    [Fact]
    public void The_production_handler_uses_no_proxy_and_follows_no_redirects()
    {
        using var handler = GateClientFactory.CreateHandler();

        Assert.False(handler.UseProxy);
        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public async Task Requests_bypass_a_configured_default_proxy_while_a_proxied_handler_would_use_it()
    {
        var token = TestTokens.Create();
        await using var proxy = RecordingProxy.Start();
        await using var server = await ScriptedServer.StartAsync(context =>
            context.Request.Path.Value!.EndsWith("/login", StringComparison.Ordinal)
                ? ScriptedServer.Respond(401, """{"code":"invalid_credentials","message":"账号或密码错误。"}""")(context)
                : ScriptedServer.Respond(200, ScriptedServer.StatusJson())(context));
        var original = HttpClient.DefaultProxy;
        try
        {
            HttpClient.DefaultProxy = new WebProxy(proxy.Address) { BypassProxyOnLocal = false };

            using (var client = GateClientTests.Create(server.BaseUri, token))
            {
                var status = await client.GetStatusAsync(CancellationToken.None);
                var login = await client.LoginAsync("/api/gate/v1", new CredentialsRequest("player", "secret-1"), CancellationToken.None);

                Assert.Equal(GateOutcome.Ok, status.Outcome);
                Assert.Equal(GateOutcome.Failed, login.Outcome);
            }

            Assert.Equal(0, proxy.Connections);
            Assert.Equal(2, server.Requests.Count);

            // 正对照：同样的进程级代理设置下，使用代理的 handler 确实会连到记录代理。
            using (var proxied = new HttpClient(new SocketsHttpHandler { UseProxy = true }))
            {
                using var response = await proxied.GetAsync(new Uri(server.BaseUri, "api/gate/v1/status"));
                Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            }

            Assert.Equal(1, proxy.Connections);
            Assert.Equal(2, server.Requests.Count);
        }
        finally
        {
            HttpClient.DefaultProxy = original;
        }
    }
}
