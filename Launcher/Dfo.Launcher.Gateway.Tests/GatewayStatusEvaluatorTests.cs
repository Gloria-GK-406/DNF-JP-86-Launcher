using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.GameServer;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Gateway.Servers;
using Dfo.Launcher.Gateway.Status;
using Dfo.Launcher.Gateway.Tests.Infrastructure;

namespace Dfo.Launcher.Gateway.Tests;

/// <summary>AC-010 决策表：{维护开/关} × {未绑定、健康、无效(401)、无效(内容)、失联} × {PVF 一致、不一致、无 Script.pvf、无有效版本}。</summary>
public sealed class GatewayStatusEvaluatorTests
{
    public enum Server
    {
        Unbound,
        Healthy,
        InvalidToken,
        InvalidContent,
        Unreachable,
    }

    public enum Pvf
    {
        Match,
        Mismatch,
        NoPvfEntry,
        NoVersion,
    }

    private static readonly DateTimeOffset Now = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    private static readonly GameServerStatus ServerStatus = new()
    {
        Version = "0.2.6",
        State = "running",
        PvfSha256 = TestData.Pvf,
        Launch = "a21",
        Channel = new ChannelEndpoint("203.0.113.7", 7001),
        Login = "/api/launcher/v1",
        Registration = true,
    };

    public static TheoryData<bool, Server, Pvf> AllCombinations()
    {
        var data = new TheoryData<bool, Server, Pvf>();
        foreach (var maintenance in new[] { true, false })
        {
            foreach (var server in Enum.GetValues<Server>())
            {
                foreach (var pvf in Enum.GetValues<Pvf>())
                {
                    data.Add(maintenance, server, pvf);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllCombinations))]
    public void DecisionTable(bool maintenance, Server server, Pvf pvf)
    {
        var status = GatewayStatusEvaluator.Evaluate(maintenance, State(server), EffectivePvf(pvf));

        if (maintenance)
        {
            // 维护只看开关，与服务端健康、PVF 都无关，且不返回任何服务器信息。
            Assert.Equal(GatewayStatus.Maintenance(), status);
        }
        else if (server != Server.Healthy)
        {
            Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Server), status);
        }
        else if (pvf == Pvf.Mismatch)
        {
            Assert.Equal(GatewayStatus.Unavailable(UnavailableReasons.Pvf), status);
        }
        else
        {
            Assert.Equal(GatewayStates.Ready, status.Status);
            Assert.Null(status.Reason);
            Assert.Equal(new ServerInfo { Launch = "a21", Channel = new ChannelEndpoint("203.0.113.7", 7001), Registration = true }, status.Server);
        }
    }

    [Fact]
    public void DecisionTableHasFortyCombinations()
    {
        Assert.Equal(40, AllCombinations().Count());
    }

    [Fact]
    public void PvfComparisonIgnoresCase()
    {
        var status = GatewayStatusEvaluator.Evaluate(false, State(Server.Healthy), TestData.Pvf.ToUpperInvariant());

        Assert.Equal(GatewayStates.Ready, status.Status);
    }

    [Fact]
    public void ReadyCarriesRegistrationFlagFromServer()
    {
        var state = State(Server.Healthy);
        state = state with { Snapshot = state.Snapshot! with { LastSuccess = ServerStatus with { Registration = false, Launch = "a12" } } };

        var status = GatewayStatusEvaluator.Evaluate(false, state, null);

        Assert.False(status.Server!.Registration);
        Assert.Equal("a12", status.Server.Launch);
    }

    [Theory]
    [InlineData(GatewayStates.Maintenance, null, ApiErrorCodes.Maintenance)]
    [InlineData(GatewayStates.Unavailable, UnavailableReasons.Server, ApiErrorCodes.ServerUnavailable)]
    [InlineData(GatewayStates.Unavailable, UnavailableReasons.Pvf, ApiErrorCodes.PvfMismatch)]
    public void RejectionCodes(string state, string? reason, string expected)
    {
        var status = new GatewayStatus { Status = state, Reason = reason };

        Assert.Equal(expected, GatewayStatusEvaluator.RejectionCode(status));
    }

    [Fact]
    public void ReadyHasNoRejectionCode()
    {
        var status = GatewayStatusEvaluator.Evaluate(false, State(Server.Healthy), TestData.Pvf);

        Assert.Null(GatewayStatusEvaluator.RejectionCode(status));
    }

    private static string? EffectivePvf(Pvf pvf) => pvf switch
    {
        Pvf.Match => TestData.Pvf,
        Pvf.Mismatch => TestData.OtherPvf,
        _ => null,
    };

    /// <summary>
    /// 不健康的状态也保留最后一次成功的内容（PVF 一致），确认判定不会因为有旧的成功值而返回 ready。
    /// </summary>
    private static ServerState State(Server server)
    {
        if (server == Server.Unbound)
        {
            return ServerState.Unbound;
        }

        var binding = new ServerBinding("测试服", new Uri("http://10.0.0.12:7080/"), "token-0123456789", Now);
        var snapshot = new ServerSnapshot
        {
            Health = server switch
            {
                Server.Healthy => ServerHealth.Healthy,
                Server.Unreachable => ServerHealth.Unreachable,
                _ => ServerHealth.Invalid,
            },
            HealthDetail = server switch
            {
                Server.InvalidToken => "token",
                Server.InvalidContent => "缺少 pvfSha256。",
                Server.Unreachable => "connection refused",
                _ => null,
            },
            LastPolledAt = Now,
            LastSuccessAt = Now.AddMinutes(-1),
            LastSuccessJson = "{}",
            LastSuccess = ServerStatus,
        };
        return new ServerState(binding, snapshot);
    }
}
