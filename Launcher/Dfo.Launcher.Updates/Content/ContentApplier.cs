using System.ComponentModel;
using System.Diagnostics;
using Dfo.Launcher.Contracts.Manifests;

namespace Dfo.Launcher.Updates.Content;

/// <summary>判断游戏是否正在运行；应用更新前调用，可在测试中替换。</summary>
public interface IGameProcessProbe
{
    bool IsRunning(string gameDirectory);
}

/// <summary>
/// 默认实现：枚举名为 <c>DNF</c> 的进程，比较主模块路径与 <c>&lt;游戏目录&gt;/DNF.exe</c>。
/// 读不到某个 <c>DNF</c> 进程的路径时（权限、位数不同等）保守地视为正在运行。
/// </summary>
public sealed class GameProcessProbe : IGameProcessProbe
{
    public const string ProcessName = "DNF";
    public const string ExecutableName = "DNF.exe";

    public bool IsRunning(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        var expected = Path.GetFullPath(Path.Combine(gameDirectory, ExecutableName));
        var processes = Process.GetProcessesByName(ProcessName);
        try
        {
            return processes.Any(process => IsSameExecutable(process, expected));
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static bool IsSameExecutable(Process process, string expected)
    {
        try
        {
            var file = process.MainModule?.FileName;
            return file is null || string.Equals(Path.GetFullPath(file), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return !HasExited(process);
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>应用进度：每移动、复制或删除一个文件汇报一次。</summary>
public sealed record ApplyProgress(int AppliedFiles, int TotalFiles, string? CurrentPath);

public enum ApplyOutcome
{
    /// <summary>文件已到位，<c>installed.json</c> 已写入目标版本。</summary>
    Applied,

    /// <summary>游戏正在运行，没有改动任何文件。</summary>
    GameRunning,

    /// <summary>见 <see cref="ApplyResult.ErrorCode"/>；<c>installed.json</c> 仍是旧版本，再走一遍检查加更新即可补完。</summary>
    Failed,
}

public sealed record ApplyResult(ApplyOutcome Outcome)
{
    public static ApplyResult Applied { get; } = new(ApplyOutcome.Applied);

    /// <summary><see cref="ApplyErrors"/> 中的错误码。</summary>
    public string? ErrorCode { get; init; }

    public string? Message { get; init; }

    /// <summary>出错的文件（相对路径）。</summary>
    public string? FailedPath { get; init; }
}

public static class ApplyErrors
{
    public const string GameRunning = "game_running";
    public const string GameRunningMessage = "游戏正在运行，请先关闭游戏";

    /// <summary>staging 中缺少应有的成品（目标位置也不是该内容）。没有改动任何文件。</summary>
    public const string StagingMissing = "staging_missing";

    /// <summary>移动、删除或写 <c>installed.json</c> 失败，或计划中的路径不合法。</summary>
    public const string ApplyFailed = "apply_failed";
}

/// <summary>
/// 应用器（RQ-035，设计稿第 6.5、6.6 节）：把 staging 中的成品移动到游戏目录，删除删除集合中的文件，
/// 最后原子写入 <c>installed.json</c>——这一步是提交点，之前任何一步中断，<c>installed.json</c> 都还是旧版本，
/// 下次检查按"旧列表 vs 新列表"重新计算差异，staging 中的成品与已移动到位的文件都会被复用。
/// 改动第一个文件之前先写 <c>applying.json</c>（目标版本文件原文，见 <see cref="InstallState.WriteApplying"/>），
/// 提交后删除：中断后有效版本又变了时，检查更新靠它把中断前可能已写入的内容算进差异。
/// <list type="bullet">
/// <item>游戏在运行时报 <see cref="ApplyErrors.GameRunning"/>，不改动任何文件；</item>
/// <item>先检查全部路径与成品，任何一项不满足就在改动前返回；</item>
/// <item>每个目标路径都用 <see cref="ManifestValidator.TryResolvePath"/> 再防护一次；命中 <c>protect</c> 或启动器保留区的路径
/// 既不覆盖也不删除；</item>
/// <item><see cref="ContentUpdatePlan.RecordOnlyDeletes"/> 中的删除路径只在本地 sha256 等于记录里的哈希时才删除；</item>
/// <item>同一个 sha256 对应多个路径时，前面的路径复制，最后一个路径移动。</item>
/// </list>
/// 链接与 reparse point 按"信任本地"处理：游戏目录中已存在的 junction、符号链接会被跟随，不另做拒绝。
/// 版本文件本身无法创建链接，路径防护只做字符串运算。
/// </summary>
public sealed class ContentApplier(IGameProcessProbe probe)
{
    /// <exception cref="OperationCanceledException">在两个文件之间取消；<c>installed.json</c> 不变。</exception>
    public async Task<ApplyResult> ApplyAsync(
        string gameDirectory,
        ContentUpdatePlan plan,
        IProgress<ApplyProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        ArgumentNullException.ThrowIfNull(plan);
        if (probe.IsRunning(gameDirectory))
        {
            return new ApplyResult(ApplyOutcome.GameRunning)
            {
                ErrorCode = ApplyErrors.GameRunning,
                Message = ApplyErrors.GameRunningMessage,
            };
        }

        var manifest = plan.Target.Manifest;
        var protect = new ProtectMatcher(manifest.Protect);
        bool IsGuarded(string path) => protect.IsProtected(path) || ContentManifestRules.IsLauncherReserved(path);

        // 一、改动前的检查：路径防护、成品是否齐全。
        var groups = new List<StagedObject>();
        var bySha = new Dictionary<string, StagedObject>(StringComparer.Ordinal);
        foreach (var download in plan.Downloads)
        {
            var path = download.File.Path;
            if (IsGuarded(path))
            {
                continue;
            }

            if (!ManifestValidator.TryResolvePath(gameDirectory, path, out var fullPath))
            {
                return Failed(ApplyErrors.ApplyFailed, $"路径不合法：{path}", path);
            }

            var sha = ContentStaging.Normalize(download.File.Sha256);
            if (!bySha.TryGetValue(sha, out var group))
            {
                group = new StagedObject(sha, download.File, ContentStaging.GetFinishedPath(gameDirectory, sha));
                bySha.Add(sha, group);
                groups.Add(group);
            }

            group.Targets.Add((path, fullPath));
        }

        foreach (var group in groups)
        {
            if (File.Exists(group.StagedPath))
            {
                continue;
            }

            group.InPlace = await AllInPlaceAsync(group, cancellationToken).ConfigureAwait(false);
            if (!group.InPlace)
            {
                return Failed(ApplyErrors.StagingMissing, $"更新文件缺失，请重新更新：{group.Targets[0].Path}", group.Targets[0].Path);
            }
        }

        var managed = new HashSet<string>(manifest.Files.Select(file => file.Path), StringComparer.OrdinalIgnoreCase);
        var recordOnly = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, hashes) in plan.RecordOnlyDeletes)
        {
            recordOnly.TryAdd(path, hashes);
        }

        var deletes = new List<(string Path, string FullPath, IReadOnlyList<string>? Expected)>();
        foreach (var path in plan.Deletes)
        {
            if (!IsGuarded(path)
                && !managed.Contains(path)
                && ManifestValidator.TryResolvePath(gameDirectory, path, out var fullPath))
            {
                deletes.Add((path, fullPath, recordOnly.GetValueOrDefault(path)));
            }
        }

        var total = groups.Where(group => !group.InPlace).Sum(group => group.Targets.Count) + deletes.Count;
        var applied = 0;

        // 改动前记下"正在应用哪个版本"。
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            InstallState.WriteApplying(gameDirectory, plan.TargetVersion, plan.Target.Json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failed(ApplyErrors.ApplyFailed, "无法写入更新记录", InstallState.DirectoryName + "/" + InstallState.ApplyingFileName);
        }

        // 二、移动到位。
        foreach (var group in groups.Where(group => !group.InPlace))
        {
            for (var i = 0; i < group.Targets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (path, fullPath) = group.Targets[i];
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                    ClearReadOnly(fullPath);
                    if (i < group.Targets.Count - 1)
                    {
                        File.Copy(group.StagedPath, fullPath, overwrite: true);
                    }
                    else
                    {
                        File.Move(group.StagedPath, fullPath, overwrite: true);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return Failed(ApplyErrors.ApplyFailed, $"无法写入文件：{path}", path);
                }

                progress?.Report(new ApplyProgress(++applied, total, path));
            }
        }

        // 三、删除。只来自未提交记录的路径：本地内容是记录里的版本才删，否则是用户自己的文件。
        foreach (var (path, fullPath, expected) in deletes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (expected is not null
                && File.Exists(fullPath)
                && !await MatchesAnyAsync(fullPath, expected, cancellationToken).ConfigureAwait(false))
            {
                progress?.Report(new ApplyProgress(++applied, total, path));
                continue;
            }

            try
            {
                if (File.Exists(fullPath))
                {
                    ClearReadOnly(fullPath);
                    File.Delete(fullPath);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Failed(ApplyErrors.ApplyFailed, $"无法删除文件：{path}", path);
            }

            progress?.Report(new ApplyProgress(++applied, total, path));
        }

        // 四、提交点。
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            InstallState.Write(gameDirectory, plan.Target.Json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failed(ApplyErrors.ApplyFailed, "无法写入版本记录", InstallState.DirectoryName + "/" + InstallState.FileName);
        }

        // 五、清理：未提交记录、staging。都不影响已提交的结果。
        InstallState.ClearPending(gameDirectory);
        ClearStaging(gameDirectory);
        return ApplyResult.Applied;
    }

    private static async Task<bool> AllInPlaceAsync(StagedObject group, CancellationToken cancellationToken)
    {
        foreach (var (_, fullPath) in group.Targets)
        {
            if (!await ContentDiff.IsCurrentAsync(fullPath, group.File, onRead: null, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>本地文件的 sha256 等于 <paramref name="expected"/> 之一。读不了按不相符处理（保留文件）。</summary>
    private static async Task<bool> MatchesAnyAsync(string fullPath, IReadOnlyList<string> expected, CancellationToken cancellationToken)
    {
        try
        {
            var local = await ContentDiff.HashFileAsync(fullPath, onRead: null, cancellationToken).ConfigureAwait(false);
            return expected.Any(sha => ContentDiff.HashEquals(local, sha));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static ApplyResult Failed(string code, string message, string? path) =>
        new(ApplyOutcome.Failed) { ErrorCode = code, Message = message, FailedPath = path };

    private static void ClearReadOnly(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (info.Exists && info.IsReadOnly)
        {
            info.IsReadOnly = false;
        }
    }

    /// <summary>
    /// 提交后清空 staging：只删顶层文件，不递归，跳过 reparse point（staging 目录本身是链接时整个跳过），吞掉一切异常。
    /// 前提是没有下载器正在写 staging（编排器保证下载与应用不会同时进行）。
    /// </summary>
    private static void ClearStaging(string gameDirectory)
    {
        try
        {
            var staging = new DirectoryInfo(ContentStaging.GetDirectory(gameDirectory));
            if (!staging.Exists || staging.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return;
            }

            foreach (var file in staging.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        file.Delete();
                    }
                }
                catch (Exception)
                {
                    // 留下的文件下次被校验掉或覆盖。
                }
            }
        }
        catch (Exception)
        {
            // 同上。
        }
    }

    private sealed class StagedObject(string sha256, ManifestFile file, string stagedPath)
    {
        public string Sha256 { get; } = sha256;

        public ManifestFile File { get; } = file;

        public string StagedPath { get; } = stagedPath;

        public List<(string Path, string FullPath)> Targets { get; } = [];

        /// <summary>staging 中没有成品，但每个目标位置都已是该内容（上次应用中断前已移动到位）。</summary>
        public bool InPlace { get; set; }
    }
}
