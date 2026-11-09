namespace Dfo.Launcher.Updates.Tests.Mocks;

/// <summary>
/// 会启动假 <c>DNF.exe</c> 的用例放在同一个集合里，彼此不并行。
/// 默认的游戏进程探测会把读不到路径的 <c>DNF</c> 进程保守地当成正在运行，而一个正在退出的进程
/// 会短暂读不到主模块；别的用例的假游戏恰好在退出时，探测"游戏没在运行"的反例就会误判。
/// </summary>
[CollectionDefinition(Name)]
public sealed class GameProcessCollection
{
    public const string Name = "GameProcess";
}
