using System.Globalization;

namespace Dfo.Launcher.Gateway.Servers;

/// <summary>
/// 快照新鲜度（TASK-04 评审收紧）：库里的快照只有在本进程轮询过、且最近一次轮询不太久远时才可信。
/// <list type="bullet">
/// <item>网关启动后首次轮询（或绑定）完成前，健康状况按"失联"处理，<c>status</c> 因此不会返回 ready；</item>
/// <item><c>lastPolledAt</c> 距今超过 <see cref="StaleAfterIntervals"/> 个轮询间隔时，按"失联"处理，原因是轮询卡住。</item>
/// </list>
/// 只改变读出的视图，不改写数据库里的快照；最后一次成功的内容原样保留。
/// </summary>
public static class ServerFreshness
{
    public const int StaleAfterIntervals = 3;

    public const string NotPolledDetail = "网关启动后尚未完成首次轮询。";

    /// <param name="state">绑定与库里的快照。</param>
    /// <param name="polledSinceStart">本进程是否已经完成过一次轮询或绑定。</param>
    /// <param name="now">当前时间。</param>
    /// <param name="pollInterval">轮询间隔。</param>
    public static ServerState Apply(ServerState state, bool polledSinceStart, DateTimeOffset now, TimeSpan pollInterval)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Snapshot is not { } snapshot)
        {
            return state;
        }

        if (!polledSinceStart)
        {
            return state with { Snapshot = snapshot with { Health = ServerHealth.Unreachable, HealthDetail = NotPolledDetail } };
        }

        if (now - snapshot.LastPolledAt > pollInterval * StaleAfterIntervals)
        {
            var detail = string.Create(
                CultureInfo.InvariantCulture,
                $"轮询卡住：最后一次轮询在 {snapshot.LastPolledAt.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z，已超过 {StaleAfterIntervals} 个轮询间隔（{pollInterval.TotalSeconds:0} 秒）。");
            return state with { Snapshot = snapshot with { Health = ServerHealth.Unreachable, HealthDetail = detail } };
        }

        return state;
    }
}
