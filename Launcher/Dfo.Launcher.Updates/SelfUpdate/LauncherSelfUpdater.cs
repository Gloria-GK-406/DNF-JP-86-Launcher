using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Dfo.Launcher.Contracts;
using Dfo.Launcher.Contracts.Gateway;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Contracts.Signing;
using Dfo.Launcher.Updates.Content;
using Dfo.Launcher.Updates.Gateway;

namespace Dfo.Launcher.Updates.SelfUpdate;

/// <summary>
/// 启动器自更新（RQ-038、BD-007，设计稿第 5 节）。一律强制：网关有效版本高于当前版本时必须更新，没有"跳过"。
/// <list type="bullet">
/// <item>只在经引导器运行时启用：启动器位于 <c>&lt;游戏目录&gt;/launcher/app-&lt;版本&gt;/</c> 且 <c>current.json</c> 存在；
/// 否则（开发运行、预览）为 <see cref="LauncherSelfUpdateState.NotApplicable"/>，什么也不做。</item>
/// <item>当前版本取自所在目录名而不是程序集版本：目录名来自签名的启动器配置，<c>current.json</c> 也按它记录；
/// 安装包里的程序集版本号写错时，以目录名比较不会陷入反复更新。</item>
/// <item>同一时间只执行一个 <see cref="CheckAsync"/> 或 <see cref="PrepareAsync"/>，正在执行时再调抛 <see cref="InvalidOperationException"/>。</item>
/// <item>失败表示为状态，方法正常返回最终快照；只有调用者取消时抛 <see cref="OperationCanceledException"/>。</item>
/// <item><see cref="Changed"/> 在内部锁内同步触发，处理程序不要同步等待其他线程（转到界面线程请用异步投递）。</item>
/// </list>
/// 任何时刻中断都能恢复：新版本先完整解压到 <c>app-&lt;v&gt;.tmp</c>（每个文件刷盘）再改名为 <c>app-&lt;v&gt;</c>，
/// 最后一步才原子地改写 <c>current.json</c>。指针没改之前，引导器启动的仍是旧版本；改了之后，新版本目录已经完整。
/// </summary>
public sealed class LauncherSelfUpdater
{
    /// <summary>重启时传给引导器的参数（引导器原样转给新版本）。</summary>
    public const string FromUpdateArgument = "--from-update";

    private readonly IGatewayClient gateway;
    private readonly UpdateTrust trust;
    private readonly string gameDirectory;
    private readonly LauncherSelfUpdaterOptions options;
    private readonly LauncherPackageDownloader downloader;
    private readonly Func<ProcessStartInfo, bool> processStarter;
    private readonly object gate = new();
    private LauncherSelfUpdateSnapshot current;
    private LauncherManifest? target;
    private bool busy;

    /// <param name="gateway">网关客户端。</param>
    /// <param name="trust">签名信任根。</param>
    /// <param name="gameDirectory">游戏目录（引导器所在目录，经 <c>--game-dir</c> 传入）。</param>
    /// <param name="cdn">下载安装包用的客户端；不要开启自动解压。</param>
    /// <param name="options">配置；<see cref="LauncherSelfUpdaterOptions.AppDirectory"/> 默认取 <see cref="AppContext.BaseDirectory"/>。</param>
    public LauncherSelfUpdater(
        IGatewayClient gateway,
        UpdateTrust trust,
        string gameDirectory,
        HttpClient cdn,
        LauncherSelfUpdaterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        ArgumentNullException.ThrowIfNull(cdn);
        options ??= new LauncherSelfUpdaterOptions();
        ArgumentNullException.ThrowIfNull(options.RetryDelays);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        this.gateway = gateway;
        this.trust = trust;
        this.gameDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        this.options = options;
        this.downloader = new LauncherPackageDownloader(cdn, options.RetryDelays, options.ReadTimeout, options.ProgressInterval, options.TimeProvider);
        this.processStarter = options.ProcessStarter ?? StartProcess;
        this.RunningVersion = options.Disabled
            ? null
            : ResolveRunningVersion(this.gameDirectory, options.AppDirectory ?? AppContext.BaseDirectory);
        this.current = new LauncherSelfUpdateSnapshot
        {
            State = this.RunningVersion is null ? LauncherSelfUpdateState.NotApplicable : LauncherSelfUpdateState.Idle,
            RunningVersion = this.RunningVersion,
        };
    }

    /// <summary>状态变化（在内部锁内同步触发）。</summary>
    public event Action<LauncherSelfUpdateSnapshot>? Changed;

    /// <summary>正在运行的版本（所在 <c>app-&lt;版本&gt;</c> 目录名中的版本）；不适用时为 null。</summary>
    public string? RunningVersion { get; }

    public bool IsApplicable => this.RunningVersion is not null;

    public LauncherSelfUpdateSnapshot Snapshot
    {
        get
        {
            lock (this.gate)
            {
                return this.current;
            }
        }
    }

    /// <summary>
    /// 检查更新：
    /// <list type="number">
    /// <item>不适用 → <see cref="LauncherSelfUpdateState.NotApplicable"/>；已经 <see cref="LauncherSelfUpdateState.ReadyToRestart"/> → 原样返回；</item>
    /// <item>信任根未配置 → <see cref="LauncherSelfUpdateState.TrustNotConfigured"/>，不访问网络；</item>
    /// <item>取启动器配置原文：<c>no_version</c> → <see cref="LauncherSelfUpdateState.UpToDate"/>，其他失败 → <see cref="LauncherSelfUpdateState.GatewayError"/>；</item>
    /// <item>验签并校验内容，失败 → <see cref="LauncherSelfUpdateState.InvalidManifest"/>；</item>
    /// <item>有效版本高于当前版本 → <see cref="LauncherSelfUpdateState.UpdateRequired"/>，否则 <see cref="LauncherSelfUpdateState.UpToDate"/>。</item>
    /// </list>
    /// </summary>
    public async Task<LauncherSelfUpdateSnapshot> CheckAsync(CancellationToken cancellationToken)
    {
        lock (this.gate)
        {
            if (this.RunningVersion is null || this.current.State == LauncherSelfUpdateState.ReadyToRestart)
            {
                return this.current;
            }

            this.ThrowIfBusy();
            this.busy = true;
        }

        try
        {
            this.SetTarget(null);
            if (!this.trust.IsConfigured)
            {
                return this.Publish(this.Next(LauncherSelfUpdateState.TrustNotConfigured) with
                {
                    Message = LauncherSelfUpdateErrors.TrustNotConfiguredMessage,
                });
            }

            this.Publish(this.Next(LauncherSelfUpdateState.Checking));
            var remote = await this.gateway.GetLauncherManifestJsonAsync(cancellationToken).ConfigureAwait(false);
            if (!remote.Succeeded)
            {
                return remote.ErrorCode == ApiErrorCodes.NoVersion
                    ? this.Publish(this.Next(LauncherSelfUpdateState.UpToDate))
                    : this.Publish(this.Next(LauncherSelfUpdateState.GatewayError) with
                    {
                        ErrorCode = remote.ErrorCode,
                        Message = remote.Message,
                    });
            }

            var (manifest, errorCode, message) = this.Verify(remote.Value);
            if (manifest is null)
            {
                return this.Publish(this.Next(LauncherSelfUpdateState.InvalidManifest) with { ErrorCode = errorCode, Message = message });
            }

            if (ReleaseVersion.Parse(manifest.Version) <= ReleaseVersion.Parse(this.RunningVersion))
            {
                return this.Publish(this.Next(LauncherSelfUpdateState.UpToDate) with { TargetVersion = manifest.Version });
            }

            this.SetTarget(manifest);
            return this.Publish(this.Next(LauncherSelfUpdateState.UpdateRequired) with { TargetVersion = manifest.Version });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.Publish(this.Next(LauncherSelfUpdateState.Idle));
            throw;
        }
        finally
        {
            lock (this.gate)
            {
                this.busy = false;
            }
        }
    }

    /// <summary>
    /// 准备新版本（状态须为 <see cref="LauncherSelfUpdateState.UpdateRequired"/> 或 <see cref="LauncherSelfUpdateState.Failed"/>）：
    /// <list type="number">
    /// <item>下载安装包到 <c>launcher/staging/&lt;sha256&gt;.zip.part</c>，支持续传，重试 3 次。下载地址先向网关申请
    /// （<see cref="GatewayLauncherPackageLinks"/>，私有存储桶的签名链接），网关没有启用签发时用启动器配置里的 <c>url</c>；
    /// 额度用完报 <see cref="DownloadErrors.QuotaExceeded"/>（<see cref="LauncherSelfUpdateState.Failed"/>），
    /// 网关的有效版本已经变了报 <see cref="LauncherSelfUpdateErrors.VersionChanged"/>
    /// （<see cref="LauncherSelfUpdateState.GatewayError"/>，丢掉目标版本，等下次检查）；</item>
    /// <item>校验大小与 sha256，不符就删掉，报 <see cref="LauncherSelfUpdateErrors.PackageInvalid"/>；</item>
    /// <item>解压到 <c>launcher/app-&lt;v&gt;.tmp/</c>：有越界条目（zip-slip）、文件与目录同名、解压后总大小超过上限
    /// （见 <see cref="LauncherPackageExtractor"/>）就整体失败，删掉暂存包，报 <see cref="LauncherSelfUpdateErrors.PackageInvalid"/>；</item>
    /// <item>改名为 <c>app-&lt;v&gt;</c>，目标已存在（且不是 <c>current.json</c> 指向的版本）时先删除；</item>
    /// <item>原子地写 <c>current.json</c>：<c>{ current: v, previous: 正在运行的版本, confirmed: false, attempts: 0 }</c>；</item>
    /// <item>进入 <see cref="LauncherSelfUpdateState.ReadyToRestart"/>。</item>
    /// </list>
    /// 失败时 <c>current.json</c> 不变；调用者取消时回到 <see cref="LauncherSelfUpdateState.UpdateRequired"/> 并抛出，<c>.part</c> 保留。
    /// </summary>
    public async Task<LauncherSelfUpdateSnapshot> PrepareAsync(
        IProgress<LauncherDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        LauncherManifest manifest;
        lock (this.gate)
        {
            this.ThrowIfBusy();
            if (this.RunningVersion is null
                || this.target is null
                || this.current.State is not (LauncherSelfUpdateState.UpdateRequired or LauncherSelfUpdateState.Failed))
            {
                throw new InvalidOperationException("没有待准备的新版本，请先检查更新。");
            }

            manifest = this.target;
            this.busy = true;
        }

        try
        {
            this.Publish(this.Next(LauncherSelfUpdateState.Downloading) with
            {
                TargetVersion = manifest.Version,
                Download = new LauncherDownloadProgress(manifest.Size, 0),
            });
            var relay = new Relay(this, progress);
            var staged = this.GetStagedPackagePath(manifest);
            var links = new GatewayLauncherPackageLinks(this.gateway, manifest, this.options.TimeProvider);
            var outcome = await this.downloader
                .DownloadAsync(links, manifest.Size, manifest.Sha256, staged, relay, cancellationToken)
                .ConfigureAwait(false);
            switch (outcome)
            {
                case PackageDownloadOutcome.DownloadFailed:
                    return this.Fail(manifest, LauncherSelfUpdateErrors.DownloadFailed, LauncherSelfUpdateErrors.DownloadFailedMessage);
                case PackageDownloadOutcome.PackageInvalid:
                    return this.Fail(manifest, LauncherSelfUpdateErrors.PackageInvalid, LauncherSelfUpdateErrors.PackageInvalidMessage);
            }

            return await this.InstallAsync(manifest, staged, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // 取消读写时套接字可能抛 IOException 而不是 OperationCanceledException：调用者已取消就一律按取消处理。
            this.Publish(this.Next(LauncherSelfUpdateState.UpdateRequired) with { TargetVersion = manifest.Version });
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (DownloadLinkException rejected) when (rejected.Code == LauncherSelfUpdateErrors.VersionChanged)
        {
            this.SetTarget(null);
            return this.Publish(this.Next(LauncherSelfUpdateState.GatewayError) with
            {
                ErrorCode = rejected.Code,
                Message = rejected.Message,
            });
        }
        catch (DownloadLinkException rejected)
        {
            return this.Fail(manifest, rejected.Code, rejected.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return this.Fail(manifest, LauncherSelfUpdateErrors.InstallFailed, LauncherSelfUpdateErrors.InstallFailedMessage);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return this.Fail(manifest, LauncherSelfUpdateErrors.UnexpectedError, LauncherSelfUpdateErrors.UnexpectedErrorMessage);
        }
        finally
        {
            lock (this.gate)
            {
                this.busy = false;
            }
        }
    }

    /// <summary>
    /// "立即重启"：用 <see cref="FromUpdateArgument"/> 启动游戏目录中的引导器，调用者随后退出进程。
    /// 引导器缺失时先用新版本附带的引导器补上。没能启动时返回 false（界面提示手动重新打开）。
    /// </summary>
    /// <exception cref="InvalidOperationException">状态不是 <see cref="LauncherSelfUpdateState.ReadyToRestart"/>。</exception>
    public bool RestartIntoBootstrapper()
    {
        string targetVersion;
        lock (this.gate)
        {
            if (this.current.State != LauncherSelfUpdateState.ReadyToRestart || this.current.TargetVersion is null)
            {
                throw new InvalidOperationException("新版本还没有准备好。");
            }

            targetVersion = this.current.TargetVersion;
        }

        var bootstrapper = LauncherLayout.GetBootstrapperPath(this.gameDirectory);
        if (!File.Exists(bootstrapper))
        {
            var bundled = Path.Combine(LauncherLayout.GetAppDirectory(this.gameDirectory, targetVersion), LauncherLayout.BootstrapperExeName);
            if (File.Exists(bundled))
            {
                TryCopyAtomically(bundled, bootstrapper);
            }
        }

        if (!File.Exists(bootstrapper))
        {
            return false;
        }

        var info = new ProcessStartInfo(bootstrapper)
        {
            WorkingDirectory = this.gameDirectory,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(FromUpdateArgument);
        try
        {
            return this.processStarter(info);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// 新版本窗口显示并完成自检后由界面调用：
    /// <list type="number">
    /// <item><c>current.json</c> 指向正在运行的版本时写 <c>confirmed = true</c>、<c>attempts = 0</c>（指向别的版本时什么也不做；
    /// 指针缺失或损坏时以正在运行的版本重建）；</item>
    /// <item>清理 <c>launcher/</c> 下除 current 与 previous 之外的 <c>app-*</c> 目录（含 <c>.tmp</c> 残留）、指针的临时文件，
    /// staging 中的残留文件（待准备的新版本的安装包除外），以及游戏目录中替换引导器留下的 <c>DfoLauncher.exe.*.tmp</c>。
    /// 正在准备新版本时跳过清理，下次启动再做；</item>
    /// <item>当前版本目录里带有 <c>DfoLauncher.exe</c> 且与游戏目录中的引导器不同时，写临时文件再替换后者；被占用就跳过，下次再试。</item>
    /// </list>
    /// 清理与替换都是尽力而为，不抛异常。
    /// </summary>
    public LauncherStartupConfirmation ConfirmStartup()
    {
        if (this.RunningVersion is not { } running)
        {
            return new LauncherStartupConfirmation(LauncherStartupConfirmStatus.NotApplicable, [], false);
        }

        lock (this.gate)
        {
            var path = LauncherLayout.GetCurrentPath(this.gameDirectory);
            CurrentPointer pointer;
            try
            {
                var read = CurrentPointer.Read(path);
                if (read.Pointer is { } existing)
                {
                    if (!SameVersionDirectory(existing.Current, running))
                    {
                        return new LauncherStartupConfirmation(LauncherStartupConfirmStatus.NotCurrent, [], false);
                    }

                    pointer = existing with { Confirmed = true, Attempts = 0 };
                    if (pointer != existing)
                    {
                        CurrentPointer.Write(path, pointer);
                    }
                }
                else
                {
                    pointer = new CurrentPointer(running, null, true, 0);
                    CurrentPointer.Write(path, pointer);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return new LauncherStartupConfirmation(LauncherStartupConfirmStatus.WriteFailed, [], false);
            }

            if (this.busy || this.current.State is LauncherSelfUpdateState.Downloading or LauncherSelfUpdateState.ReadyToRestart)
            {
                return new LauncherStartupConfirmation(LauncherStartupConfirmStatus.Confirmed, [], false);
            }

            var removed = this.CleanUp(pointer, running);
            var replaced = this.ReplaceBootstrapper(running);
            return new LauncherStartupConfirmation(LauncherStartupConfirmStatus.Confirmed, removed, replaced);
        }
    }

    private static string? ResolveRunningVersion(string gameDirectory, string appDirectory)
    {
        if (string.IsNullOrEmpty(appDirectory))
        {
            return null;
        }

        var app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory));
        var parent = Path.GetDirectoryName(app);
        var launcherDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LauncherLayout.GetLauncherDirectory(gameDirectory)));
        return parent is not null
            && string.Equals(parent, launcherDirectory, StringComparison.OrdinalIgnoreCase)
            && LauncherLayout.TryGetVersionFromAppDirectoryName(Path.GetFileName(app), out var version)
            && File.Exists(LauncherLayout.GetCurrentPath(gameDirectory))
                ? version
                : null;
    }

    /// <summary>两个版本号对应同一个 <c>app-&lt;版本&gt;</c> 目录（Windows 上目录名不区分大小写）。</summary>
    private static bool SameVersionDirectory(string? left, string? right) =>
        left is not null && right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool StartProcess(ProcessStartInfo info)
    {
        using var process = Process.Start(info);
        return process is not null;
    }

    private void ThrowIfBusy()
    {
        if (this.busy)
        {
            throw new InvalidOperationException("自更新已有操作在进行。");
        }
    }

    private void SetTarget(LauncherManifest? manifest)
    {
        lock (this.gate)
        {
            this.target = manifest;
        }
    }

    private LauncherSelfUpdateSnapshot Next(LauncherSelfUpdateState state) =>
        new() { State = state, RunningVersion = this.RunningVersion };

    private LauncherSelfUpdateSnapshot Publish(LauncherSelfUpdateSnapshot snapshot)
    {
        lock (this.gate)
        {
            this.current = snapshot;
            this.Changed?.Invoke(snapshot);
        }

        return snapshot;
    }

    private LauncherSelfUpdateSnapshot Fail(LauncherManifest manifest, string code, string message) =>
        this.Publish(this.Next(LauncherSelfUpdateState.Failed) with
        {
            TargetVersion = manifest.Version,
            ErrorCode = code,
            Message = message,
        });

    /// <summary>
    /// 验签后校验内容：版本号合法；安装包地址符合共享的 <see cref="ContentManifestRules.IsAllowedPackageUrl"/>
    /// （网关添加启动器版本、发布工具的 <c>--url-base</c> 调用的是同一条规则）；sha256 为 64 位十六进制；大小为正。
    /// </summary>
    private (LauncherManifest? Manifest, string? ErrorCode, string? Message) Verify(string? json)
    {
        var parsed = SignedDocument.Parse<LauncherManifest>(json, this.trust.Verifier!);
        if (parsed.Status == SignedDocumentStatus.InvalidSignature)
        {
            return (null, LauncherSelfUpdateErrors.InvalidSignature, LauncherSelfUpdateErrors.InvalidSignatureMessage);
        }

        var manifest = parsed.Value;
        return manifest is not null
            && ReleaseVersion.TryParse(manifest.Version, out _)
            && LauncherVersion.IsValid(manifest.Version)
            && ContentManifestRules.IsAllowedPackageUrl(manifest.Url)
            && ContentManifestRules.IsSha256(manifest.Sha256)
            && manifest.Size > 0
                ? (manifest, null, null)
                : (null, LauncherSelfUpdateErrors.InvalidManifest, LauncherSelfUpdateErrors.InvalidManifestMessage);
    }

    /// <summary>以 sha256 命名，换了安装包内容的同一版本不会续传到旧的 <c>.part</c> 上。</summary>
    private string GetStagedPackagePath(LauncherManifest manifest) =>
        Path.Combine(LauncherLayout.GetStagingDirectory(this.gameDirectory), manifest.Sha256.ToLowerInvariant() + ".zip");

    private async Task<LauncherSelfUpdateSnapshot> InstallAsync(LauncherManifest manifest, string staged, CancellationToken cancellationToken)
    {
        var version = manifest.Version;
        var pointerPath = LauncherLayout.GetCurrentPath(this.gameDirectory);
        var appDirectory = LauncherLayout.GetAppDirectory(this.gameDirectory, version);
        var temporary = LauncherLayout.GetAppTempDirectory(this.gameDirectory, version);
        if (SameVersionDirectory(version, this.RunningVersion))
        {
            // 检查时已要求新版本高于当前版本，到不了这里；防御：绝不删除、覆盖正在运行的目录。
            return this.Fail(manifest, LauncherSelfUpdateErrors.UnexpectedError, LauncherSelfUpdateErrors.UnexpectedErrorMessage);
        }

        // current.json 已经指向它（上次已准备好但没有重启）：目录在指针切换前就已完整，不再解压。
        if (this.ReadPointer(pointerPath) is { } existing
            && SameVersionDirectory(existing.Current, version)
            && LauncherLayout.HasLauncherExe(this.gameDirectory, version))
        {
            LauncherPackageDownloader.DeleteQuietly(staged);
            return this.Publish(this.Next(LauncherSelfUpdateState.ReadyToRestart) with { TargetVersion = version });
        }

        DeleteDirectory(temporary);
        try
        {
            await LauncherPackageExtractor.ExtractAsync(staged, manifest.Size, temporary, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidPackageException)
        {
            DeleteDirectoryQuietly(temporary);
            LauncherPackageDownloader.DeleteQuietly(staged);
            return this.Fail(manifest, LauncherSelfUpdateErrors.PackageInvalid, LauncherSelfUpdateErrors.PackageInvalidMessage);
        }
        catch
        {
            DeleteDirectoryQuietly(temporary);
            throw;
        }

        lock (this.gate)
        {
            // 再读一次指针：目标目录被它引用时绝不删除。
            if (this.ReadPointer(pointerPath) is { } pointer && SameVersionDirectory(pointer.Current, version))
            {
                DeleteDirectoryQuietly(temporary);
            }
            else
            {
                if (Directory.Exists(appDirectory))
                {
                    DeleteDirectory(appDirectory);
                }

                Directory.Move(temporary, appDirectory);
                CurrentPointer.Write(pointerPath, new CurrentPointer(version, this.RunningVersion, Confirmed: false, Attempts: 0));
            }
        }

        LauncherPackageDownloader.DeleteQuietly(staged);
        return this.Publish(this.Next(LauncherSelfUpdateState.ReadyToRestart) with { TargetVersion = version });
    }

    /// <summary>读不了（被占用）或损坏时为 null。</summary>
    private CurrentPointer? ReadPointer(string path)
    {
        try
        {
            return CurrentPointer.Read(path).Pointer;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private List<string> CleanUp(CurrentPointer pointer, string running)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            LauncherLayout.GetAppDirectoryName(pointer.Current),
            LauncherLayout.GetAppDirectoryName(running),
        };
        if (pointer.Previous is { } previous)
        {
            keep.Add(LauncherLayout.GetAppDirectoryName(previous));
        }

        var removed = new List<string>();
        var launcherDirectory = LauncherLayout.GetLauncherDirectory(this.gameDirectory);
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(launcherDirectory))
            {
                var name = Path.GetFileName(directory);
                if (name.StartsWith(LauncherLayout.AppDirectoryPrefix, StringComparison.OrdinalIgnoreCase)
                    && !keep.Contains(name)
                    && DeleteDirectoryQuietly(directory))
                {
                    removed.Add(name);
                }
            }

            foreach (var file in Directory.EnumerateFiles(launcherDirectory))
            {
                if (CurrentPointer.IsTemporaryFileName(Path.GetFileName(file)))
                {
                    LauncherPackageDownloader.DeleteQuietly(file);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 尽力而为，下次启动再清。
        }

        this.CleanStaging();
        this.CleanBootstrapperTemporaries();
        removed.Sort(StringComparer.OrdinalIgnoreCase);
        return removed;
    }

    /// <summary>
    /// 删除游戏目录顶层的 <c>DfoLauncher.exe.*.tmp</c>：替换引导器时进程被中断、或删除临时文件失败留下的。
    /// 在 <see cref="ReplaceBootstrapper"/> 之前调用，不会删到这一次替换正在写的临时文件。
    /// </summary>
    private void CleanBootstrapperTemporaries()
    {
        const string prefix = LauncherLayout.BootstrapperExeName + ".";
        try
        {
            foreach (var file in Directory.EnumerateFiles(this.gameDirectory, prefix + "*" + LauncherLayout.TempSuffix))
            {
                var name = Path.GetFileName(file);
                if (name.Length > prefix.Length + LauncherLayout.TempSuffix.Length
                    && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(LauncherLayout.TempSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteFileQuietly(file);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 尽力而为，下次启动再清。
        }
    }

    /// <summary>删除文件，先清除只读属性；失败就留着。</summary>
    private static void DeleteFileQuietly(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.IsReadOnly)
            {
                info.IsReadOnly = false;
            }

            info.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 下次再清。
        }
    }

    /// <summary>删除 staging 顶层的文件；已知待准备的新版本时保留它的安装包与 <c>.part</c>，下次准备可以续传。</summary>
    private void CleanStaging()
    {
        var staging = LauncherLayout.GetStagingDirectory(this.gameDirectory);
        var pending = this.target is { } manifest ? Path.GetFileName(this.GetStagedPackagePath(manifest)) : null;
        try
        {
            if (!Directory.Exists(staging) || new DirectoryInfo(staging).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(staging))
            {
                if (pending is null || !Path.GetFileName(file).StartsWith(pending, StringComparison.OrdinalIgnoreCase))
                {
                    LauncherPackageDownloader.DeleteQuietly(file);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 尽力而为。
        }
    }

    /// <summary>当前版本附带的引导器与游戏目录中的不同时替换后者；被占用、读不了时跳过。</summary>
    private bool ReplaceBootstrapper(string running)
    {
        var source = Path.Combine(LauncherLayout.GetAppDirectory(this.gameDirectory, running), LauncherLayout.BootstrapperExeName);
        var destination = LauncherLayout.GetBootstrapperPath(this.gameDirectory);
        try
        {
            if (!File.Exists(source) || (File.Exists(destination) && HashFile(source).SequenceEqual(HashFile(destination))))
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return TryCopyAtomically(source, destination);
    }

    private static byte[] HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SHA256.HashData(stream);
    }

    /// <summary>复制到目标旁的临时文件、刷盘，再覆盖改名。失败时删掉临时文件，目标不变。</summary>
    private static bool TryCopyAtomically(string source, string destination)
    {
        var temporary = $"{destination}.{Guid.NewGuid():N}{LauncherLayout.TempSuffix}";
        try
        {
            File.Copy(source, temporary);
            using (var stream = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, destination, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LauncherPackageDownloader.DeleteQuietly(temporary);
            return false;
        }
    }

    /// <summary>删除目录；目录本身是链接（junction、符号链接）时只删链接，不进入。</summary>
    private static void DeleteDirectory(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists)
        {
            return;
        }

        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            info.Delete(recursive: false);
            return;
        }

        ClearReadOnly(info);
        info.Delete(recursive: true);
    }

    private static bool DeleteDirectoryQuietly(string path)
    {
        try
        {
            DeleteDirectory(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>只读文件会让递归删除失败；链接不进入。</summary>
    private static void ClearReadOnly(DirectoryInfo directory)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                entry.Attributes &= ~FileAttributes.ReadOnly;
            }

            if (entry is DirectoryInfo child && !child.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                ClearReadOnly(child);
            }
        }
    }

    /// <summary>把下载进度写进快照并转给调用者。</summary>
    private sealed class Relay(LauncherSelfUpdater owner, IProgress<LauncherDownloadProgress>? inner) : IProgress<LauncherDownloadProgress>
    {
        public void Report(LauncherDownloadProgress value)
        {
            lock (owner.gate)
            {
                if (owner.current.State == LauncherSelfUpdateState.Downloading)
                {
                    owner.Publish(owner.current with { Download = value });
                }
            }

            inner?.Report(value);
        }
    }
}
