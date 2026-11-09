using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using Dfo.Launcher.Contracts.Gateway;

namespace Dfo.Launcher.Launching;

/// <summary>The outcome of one launch; <see cref="Exited"/> completes when the started game process exits.</summary>
public sealed record GameLaunchResult(
    bool Succeeded,
    string? ErrorCode = null,
    string? Message = null,
    Task? Exited = null);

/// <summary><c>status.server.launch</c> 的取值（设计稿第 4.2 节）：<c>DNF.exe</c> 的启动方式。</summary>
public static class GameLaunchKinds
{
    public const string A21 = "a21";

    /// <summary>区分大小写，未知值一律不认。</summary>
    public static bool IsSupported(string? launch) => string.Equals(launch, A21, StringComparison.Ordinal);
}

public interface IGameLauncher
{
    /// <param name="launch">网关 <c>status.server.launch</c>；不认识时报 <c>unsupported_launch</c>，不启动。</param>
    /// <param name="login">网关登录响应：channel 与票据。</param>
    GameLaunchResult Launch(string launch, LoginResponse login);
}

public interface IGameProcessStarter
{
    /// <summary>Starts the process and returns a task that completes when it exits.</summary>
    Task Start(ProcessStartInfo startInfo);
}

public interface ILauncherEventLog
{
    void Write(string eventCode);
}

public sealed class NullLauncherEventLog : ILauncherEventLog
{
    public static NullLauncherEventLog Instance { get; } = new();

    public void Write(string eventCode) { }
}

public static partial class A21LaunchArgumentBuilder
{
    private static readonly string[] Template =
    [
        "9", "", "", "", "", "1", "0", "6", "0", "2", "1", "", "", "0", "0",
        "0", "9n2b1c8r3w7y", "0", "0", "0", "0", "0", "2", "0", "0", "0", "0", "0",
        "0", "0", "0", "0", "0", "0", "4D87",
    ];

    public static string Build(LoginResponse login)
    {
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(login.Channel);
        if (!IPAddress.TryParse(login.Channel.Host, out var address)
            || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || login.Channel.Port is < 1 or > 65535
            || !MIdPattern().IsMatch(login.MId)
            || !TicketPattern().IsMatch(login.Ticket))
        {
            throw new ArgumentException("Login result cannot be encoded for A21.", nameof(login));
        }

        var slots = (string[])Template.Clone();
        slots[1] = login.Channel.Host;
        slots[2] = login.Channel.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        slots[3] = login.MId;
        slots[4] = login.Ticket;
        return string.Join('?', slots);
    }

    [GeneratedRegex("^[0-9]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex MIdPattern();

    [GeneratedRegex("^[0-9A-F]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex TicketPattern();
}

public sealed class GameLauncher(
    string gameDirectory,
    TimeProvider clock,
    IGameProcessStarter processStarter,
    ILauncherEventLog log) : IGameLauncher
{
    public const string UnsupportedLaunchMessage = "不支持的启动方式";

    public GameLaunchResult Launch(string launch, LoginResponse login)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (!GameLaunchKinds.IsSupported(launch))
        {
            log.Write("game_launch_unsupported");
            return new(false, "unsupported_launch", UnsupportedLaunchMessage);
        }

        if (clock.GetUtcNow() >= login.ExpiresAtUtc)
        {
            log.Write("game_launch_ticket_expired");
            return new(false, "ticket_expired", "登录票据已过期，请重新登录。");
        }

        var executable = Path.Combine(gameDirectory, "DNF.exe");
        if (!File.Exists(executable))
        {
            log.Write("game_launch_executable_missing");
            return new(false, "game_not_found", "游戏目录中未找到 DNF.exe。");
        }

        try
        {
            var argument = A21LaunchArgumentBuilder.Build(login);
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = gameDirectory,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add(argument);
            var exited = processStarter.Start(startInfo);
            log.Write("game_launch_succeeded");
            return new(true, Exited: exited);
        }
        catch
        {
            log.Write("game_launch_failed");
            return new(false, "game_launch_failed", "无法启动游戏，请检查文件和权限后重试。");
        }
    }
}

public sealed class SystemGameProcessStarter : IGameProcessStarter
{
    public Task Start(ProcessStartInfo startInfo)
    {
        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Process creation returned no process.");
        return WaitAndDisposeAsync(process);
    }

    private static async Task WaitAndDisposeAsync(Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }
}
