using Dfo.Launcher.Standalone.Configuration;
using Dfo.Launcher.Standalone.Gate;

namespace Dfo.Launcher.Standalone.Tests.Gate;

public sealed class GateClientFactoryTests
{
    private static readonly Uri BaseUrl = new("http://127.0.0.1:8080/");

    [Fact]
    public void Clients_time_out_after_10_seconds_unless_told_otherwise()
    {
        // RQ-005：超时 10 秒（TASK-02 快审 F-1）。
        using var standard = GateClientFactory.Create(new StandaloneConfiguration(BaseUrl, TestTokens.Create()));
        using var custom = GateClientFactory.Create(new StandaloneConfiguration(BaseUrl, TestTokens.Create()), TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromSeconds(10), Assert.IsType<GateClient>(standard).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.IsType<GateClient>(custom).Timeout);
    }
}
