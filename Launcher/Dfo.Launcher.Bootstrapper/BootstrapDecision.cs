using Dfo.Launcher.Updates.SelfUpdate;

namespace Dfo.Launcher.Bootstrapper;

/// <summary>引导器这一次怎么做。</summary>
public enum BootstrapReason
{
    /// <summary><c>current</c> 已确认，直接启动。</summary>
    Confirmed,

    /// <summary><c>current</c> 未确认：<c>attempts</c> 加 1 后启动它。</summary>
    Unconfirmed,

    /// <summary>未确认的版本已失败 <see cref="BootstrapDecision.MaxAttempts"/> 次，或它的程序不存在：回退到 <c>previous</c>。</summary>
    RolledBack,

    /// <summary><c>current.json</c> 缺失、损坏或指向的程序不存在且无法回退：改用已安装的最高版本。</summary>
    Recovered,

    /// <summary>找不到任何可启动的版本。</summary>
    Missing,
}

/// <summary>
/// 引导器的决定。<see cref="ExecutablePath"/> 为 null 表示没有可启动的版本（<see cref="BootstrapReason.Missing"/>）。
/// </summary>
/// <param name="Reason">原因。</param>
/// <param name="Version">要启动的版本。</param>
/// <param name="ExecutablePath">要启动的 <c>launcher/app-&lt;版本&gt;/Dfo.Launcher.exe</c>。</param>
/// <param name="Arguments"><c>--game-dir &lt;游戏目录&gt;</c> 加上用户传入的参数（原样）。</param>
/// <param name="Pointer">决定后的 <c>current.json</c> 内容（写入失败时也是想写的内容）；无版本可启动时为 null。</param>
/// <param name="PointerWritten">这一次是否改写了 <c>current.json</c> 且写入成功。</param>
public sealed record BootstrapResult(
    BootstrapReason Reason,
    string? Version,
    string? ExecutablePath,
    IReadOnlyList<string> Arguments,
    CurrentPointer? Pointer,
    bool PointerWritten);

/// <summary>
/// 引导器的决策（RQ-039、BD-007），与进程启动分开以便测试：
/// <list type="number">
/// <item>读 <c>launcher/current.json</c>：缺失或损坏时在 <c>launcher/app-*</c> 中选出带有 <c>Dfo.Launcher.exe</c> 的最高版本。
/// 只有它一个时写 <c>{ current: 它, previous: null, confirmed: true, attempts: 0 }</c>；
/// 有两个及以上时写 <c>{ current: 最高, previous: 次高, confirmed: false, attempts: 1 }</c>（这一次启动计入一次尝试），
/// 最高版本起不来时照常回退；一个都没有时 <see cref="BootstrapReason.Missing"/>；</item>
/// <item><c>current</c> 的程序不存在时，有可回退的 <c>previous</c> 就回退，否则同上选最高版本；</item>
/// <item>未确认时：<c>attempts</c> 已达 <see cref="MaxAttempts"/> 且 <c>previous</c> 可回退时回退
/// （<c>current = previous</c>、<c>previous = null</c>、<c>confirmed = true</c>、<c>attempts = 0</c>），否则 <c>attempts</c> 加 1 写回；</item>
/// <item>启动 <c>launcher/app-&lt;current&gt;/Dfo.Launcher.exe --game-dir "&lt;游戏目录&gt;"</c> 加上用户参数。</item>
/// </list>
/// "可回退"指 <c>previous</c> 非空、与 <c>current</c> 不是同一目录，且其中有 <c>Dfo.Launcher.exe</c>。
/// 写 <c>current.json</c> 失败不影响启动（启动比计数重要）；读文件被短暂占用时重试几次，仍读不了就按最高版本启动但不改写。
/// </summary>
public static class BootstrapDecision
{
    /// <summary>未确认的版本最多启动这么多次；再下一次回退。</summary>
    public const int MaxAttempts = 2;

    public const string GameDirectoryArgument = "--game-dir";

    /// <summary>计数上限，防止溢出（没有可回退版本时会一直累加）。</summary>
    private const int AttemptsCap = 1000;

    private const int ReadRetries = 5;
    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(100);

    public static BootstrapResult Decide(string gameDirectory, IReadOnlyList<string> userArguments)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        ArgumentNullException.ThrowIfNull(userArguments);
        var game = NormalizeGameDirectory(gameDirectory);
        var path = LauncherLayout.GetCurrentPath(game);
        var read = ReadWithRetry(path);
        if (read is null)
        {
            // 一直读不了（被占用、无权限）：不知道该启动哪个，也写不进去；按最高版本启动，不改写。
            return Recover(game, userArguments, path, write: false);
        }

        if (read.Pointer is not { } pointer)
        {
            return Recover(game, userArguments, path, write: true);
        }

        var canRollBack = pointer.Previous is { } previous
            && !string.Equals(previous, pointer.Current, StringComparison.OrdinalIgnoreCase)
            && LauncherLayout.HasLauncherExe(game, previous);
        if (!LauncherLayout.HasLauncherExe(game, pointer.Current))
        {
            return canRollBack
                ? RollBack(game, userArguments, path, pointer)
                : Recover(game, userArguments, path, write: true);
        }

        if (pointer.Confirmed)
        {
            return Launch(game, userArguments, BootstrapReason.Confirmed, pointer, written: false);
        }

        if (pointer.Attempts >= MaxAttempts && canRollBack)
        {
            return RollBack(game, userArguments, path, pointer);
        }

        var counted = pointer with { Attempts = Math.Min(pointer.Attempts + 1, AttemptsCap) };
        return Launch(game, userArguments, BootstrapReason.Unconfirmed, counted, TryWrite(path, counted));
    }

    /// <summary>游戏目录的规范形式：完整路径，去掉末尾的分隔符（盘符根除外）。</summary>
    public static string NormalizeGameDirectory(string gameDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));

    private static BootstrapResult RollBack(string game, IReadOnlyList<string> userArguments, string path, CurrentPointer pointer)
    {
        var next = new CurrentPointer(pointer.Previous!, null, Confirmed: true, Attempts: 0);
        return Launch(game, userArguments, BootstrapReason.RolledBack, next, TryWrite(path, next));
    }

    private static BootstrapResult Recover(string game, IReadOnlyList<string> userArguments, string path, bool write)
    {
        var versions = LauncherLayout.GetInstalledVersions(game);
        if (versions.Count == 0)
        {
            return new BootstrapResult(BootstrapReason.Missing, null, null, [], null, false);
        }

        // 只有一个版本时没有回退目标，直接视为已确认；有两个及以上时不知道最高版本能否运行，
        // 按"未确认"处理并把次高版本作为回退目标，这一次启动计入一次尝试，回退机制照常生效。
        var next = versions.Count == 1
            ? new CurrentPointer(versions[0], null, Confirmed: true, Attempts: 0)
            : new CurrentPointer(versions[0], versions[1], Confirmed: false, Attempts: 1);
        return Launch(game, userArguments, BootstrapReason.Recovered, next, write && TryWrite(path, next));
    }

    private static BootstrapResult Launch(
        string game,
        IReadOnlyList<string> userArguments,
        BootstrapReason reason,
        CurrentPointer pointer,
        bool written)
    {
        string[] arguments = [GameDirectoryArgument, game, .. userArguments];
        return new BootstrapResult(
            reason,
            pointer.Current,
            LauncherLayout.GetLauncherExePath(game, pointer.Current),
            arguments,
            pointer,
            written);
    }

    /// <summary>读指针；IO 错误重试几次，仍失败返回 null。</summary>
    private static CurrentPointerReadResult? ReadWithRetry(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return CurrentPointer.Read(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt >= ReadRetries)
                {
                    return null;
                }

                Thread.Sleep(ReadRetryDelay);
            }
        }
    }

    private static bool TryWrite(string path, CurrentPointer pointer)
    {
        try
        {
            CurrentPointer.Write(path, pointer);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
