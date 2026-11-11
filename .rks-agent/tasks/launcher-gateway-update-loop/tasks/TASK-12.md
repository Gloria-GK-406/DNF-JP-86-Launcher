# TASK-12 — 更新子系统跟进：记录残留、记录删除路径、断线续传节奏

## Task Unit Contract

- Revision: 2
- Outcome and references：处理 TASK-08 第 2 轮评审的非阻塞建议 1–3，覆盖 RQ-035、AC-035。
- Owned boundary：`Launcher/Dfo.Launcher.Updates/Content/**`、`Launcher/Dfo.Launcher.Updates.Tests/Updates/**`
- Required checks：解决方案构建通过、全部测试通过，连跑两次稳定。
- Dependencies：TASK-08
- Result review：not-required。三处都是局部条件，各配反例测试，写错时测试会直接失败；整体行为在最终评审与 e2e 中复核。

## Detailed Plan

1. **记录残留**：检查更新时，忽略版本号不大于 `installed.json` 版本的待应用记录（`applying*.json`）。提交时总会清除全部记录，所以这类记录只可能是清除失败后的残留；检查顺带再尝试删除一次，失败就忽略。测试：手工留下一份版本不大于 installed 的记录，检查结果为 `UpToDate`，不会反复报需要更新。
2. **只来自记录的删除路径**：删除集合中，如果某条路径只来自某份记录，不在 installed 相对目标的删除集合里，那么应用时只有本地文件的 sha256 等于该记录里同一路径的 sha 才删除；否则保留，视为用户自己的文件。为此，应用器需要知道每条删除路径的来源和期望哈希，可以在计划结构中加可选字段。测试：记录里出现的路径被用户放了别的内容，应用后文件仍然保留。
3. **断线续传节奏**：有进展的断线不计入失败，但续传前固定等待一小段时间。默认 500ms，可注入，测试中设为 0。另设上限：同一文件累计"有进展的断线"超过 50 次时按失败处理。测试：上限可以触发。

## Revision 2 增补（来自 TASK-09 评审）

- Owned boundary 增加：`Launcher/Dfo.Launcher.Updates/SelfUpdate/**`、`Launcher/Dfo.Launcher.Bootstrapper/**`、`Launcher/Dfo.Launcher.Updates.Tests/SelfUpdate/**`
- Dependencies 增加：TASK-09

4. **指针损坏后的恢复**（`BootstrapDecision.cs:127` 附近）：
   - 只装有一个版本时，写 `confirmed: true`；
   - 装有两个及以上版本时，`current` 取最高版本、`previous` 取次高版本，并写 `confirmed: false`，让回退机制仍然有效；
   - 测试覆盖以上两种情况。
5. **解压总大小上限**：在规划阶段累加 `entry.Length`。总大小超过上限（安装包 size 的 20 倍与 2 GiB 中较小的那个）时，报 `package_invalid`。同一安装包中同时出现文件 `a` 和目录 `a/b` 时，也报 `package_invalid`（不报 `install_failed`），并删除暂存包。补测试。
6. **ILCompiler 覆盖加条件**：只在 SDK 自带的 KnownILCompilerPack 版本低于 10.0.14 时才覆盖为 10.0.14，并且只针对 net10.0 那一项。
   - 构建时核对 `obj/project.assets.json` 解析出的版本；
   - AOT 发布要仍然通过，发布前把 `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer` 加进 PATH。
7. **清理残留**：`ConfirmStartup` 清理时，一并删除游戏目录中的 `DfoLauncher.exe.*.tmp`。补测试。

## 增补（来自 TASK-10 的执行记录）

8. **偶发失败的测试**：`ObjectDownloaderTests.InterruptionsWithProgressDoNotCountAsFailures` 在整个解决方案一起跑时大约每 15 次失败 1 次，单独运行时都通过。先找出根因，可能是时序、端口或共享状态，再修复，不允许用加大等待时间的办法掩盖。验收：整个解决方案连跑 10 次全部通过。

## 增补（来自 TASK-10 评审）

- Owned boundary 增加：`Launcher/Dfo.Launcher.Contracts/Manifests/ContentManifestRules.cs` 及其测试。

9. 启动器的本地文件 `Launcher.settings.json`、`Launcher.preferences.json`（可能保存了记住的密码）和 `Launcher.ini` 都位于游戏目录根，把它们加入 `IsLauncherReserved`（不区分大小写），防止版本文件覆盖或删除它们。网关和启动器会因此一起拒绝包含这些路径的版本文件。补正反例测试。

## Result

- **Outcome**：done。9 项全部完成；构建 0 警告；整个解决方案连跑 10 次全部通过（162 + 321 + 646）；引导器 AOT 发布成功、0 警告。

- **Changed**（均在合并后的 Owned boundary 内）：
  1. **记录残留**
     - `Content/InstallState.cs`：新增 `ReadPending(gameDirectory, installedVersion)`。
       - 版本号不大于 `installedVersion` 的记录不返回，并顺带 `TryDelete` 一次；删不掉就留着，下次照样忽略。
       - 原 `ReadPending(gameDirectory)` 等价于不过滤。
     - `Content/ContentUpdateChecker.cs`：改用 `ReadPending(gameDirectory, installed?.Version)`。
       - `installed.json` 缺失时不过滤，`NeedsRepair` 照旧；
       - 记录损坏仍报 `NeedsRepair`。
     - 测试（`PendingApplyTests`）：
       - `StaleRecordsNotNewerThanInstalledAreIgnoredAndRemoved`：留下 1.0、1.1 两份记录，installed 为 1.1。连续两次检查都是 `UpToDate`，两份记录都被删掉，用户放的 `b.dat` 保留。改动前，1.0 的记录会被并入差异，报 `UpdateAvailable`。
       - `StaleRecordThatCannotBeDeletedIsStillIgnored`：记录被占用、删不掉时，检查仍为 `UpToDate`；目标变为 v3 时，记录里的 `old.dat` 也不进删除集合。解除占用后，下次检查删掉记录。
  2. **只来自记录的删除路径**
     - `Content/ContentUpdateModels.cs`：`ContentUpdatePlan` 新增可选字段 `RecordOnlyDeletes`：路径 → 这些记录里同一路径的 sha256 列表，键忽略大小写，默认为空表。
     - `Content/ContentDiff.cs`：新增 `PlanDeletes(installed, records, target, gameDirectory)`，返回删除集合（installed 与各记录的并集）和 `RecordOnly`。installed 相对目标的删除集合里已有的路径不进 `RecordOnly`。
     - 检查器与 `ContentRepairPlanner` 都改用 `PlanDeletes`。修复且没有 `installed.json` 时，所有删除都来自记录，因此都带条件。
     - `Content/ContentApplier.cs`：删除阶段对 `RecordOnly` 中的路径先算本地 sha256：
       - 等于其中之一才删除；
       - 不等或读不了时保留，视为用户自己的文件；
       - 进度照常计数。
     - 测试：
       - `RecordOnlyDeleteRemovesFileOnlyWhenItHasTheRecordedContent`（理论，2 例）：c 为记录内容时删除；为用户内容时保留，字节不变。其余文件与 v3 一致，记录被清空。
       - `PathRemovedByInstalledAndRecordIsUnconditional`：installed 与记录都有的路径照常删除，不带条件。
       - 原有两条测试补断言 `RecordOnlyDeletes`。
  3. **断线续传节奏**
     - `Content/ObjectDownloader.cs`：`ObjectDownloaderOptions` 新增 `ResumeDelay`（默认 500ms）与 `MaxResumesPerFile`（默认 50），两者都校验非负。
       - 有进展的断线先等 `ResumeDelay`（经 `TimeProvider`）再续传。
       - 同一文件在一次会话中累计超过 50 次后，之后有进展的断线也按普通失败计入 `RetryDelays`，重试用尽报 `download_failed`。
     - 测试用的 `ContentScenario.FastOptions` 设 `ResumeDelay = 0`。
     - 测试：
       - `InterruptionsWithProgressBeyondTheLimitCountAsFailures`：上限设为 2。共 6 次请求，Range 依次为无、16K…80K；结果为 `download_failed`，`.part` 为 96K。
       - `ResumeWaitsForConfiguredDelay`：设 300ms，断线 2 次，总耗时 ≥ 500ms（只断言下限）。
       - `DefaultOptionsMatchTheSpec`：补上默认值与负值拒绝。
  4. **指针损坏后的恢复**
     - `Bootstrapper/BootstrapDecision.cs` 的 `Recover`：
       - 只装有一个版本时写 `{v, null, true, 0}`；
       - 装有两个及以上版本时写 `{最高, 次高, false, 1}`。
     - 测试（`BootstrapDecisionTests`）：
       - `MissingPointerPicksHighestLaunchableVersion`、`CorruptPointerIsTreatedAsMissing` 的期望改为新形状。
       - 新增 `RecoveryWithOneVersionIsConfirmed`。
       - 新增 `RecoveredHighestVersionStillRollsBackWhenItNeverConfirms`：恢复（attempts 1）→ 未确认（attempts 2）→ 第 3 次回退为 `{1.0.0, null, true, 0}`。
  5. **解压总大小上限与文件/目录同名**
     - `SelfUpdate/LauncherPackageExtractor.cs`：
       - `ExtractAsync` 增加 `packageSize` 参数，调用方传 `manifest.Size`。
       - 规划阶段累加文件条目的 `entry.Length`，上限为 `min(size × 20, 2 GiB)`（`GetTotalLimit`）。比较用减法，不会溢出。
       - 规划阶段收集各文件条目的各级父目录和显式目录条目；任一文件路径与其中的目录同名（忽略大小写）时，抛 `InvalidPackageException`。
       - 解压时逐块计数，实际写出超过条目声明的大小也判为不合法，防止伪造声明大小绕过上限。
     - `LauncherSelfUpdater.InstallAsync` 原有的 `InvalidPackageException` 分支已经负责报 `package_invalid`、删 `.tmp` 与暂存包，这两类问题现在都走这条路径。此前同名冲突会在写文件时抛 IO 异常，报 `install_failed`，且不删暂存包。
     - 测试（`LauncherSelfUpdaterTests`）：
       - `PackageExpandingBeyondTheLimitIsInvalidAndStagedPackageIsDeleted`：4 MiB 零字节，安装包只有几 KB。
       - `PackageWithinTheExpansionLimitIsInstalled`：正例。
       - `FileAndDirectoryWithTheSameNameIsPackageInvalid`（理论，4 例）：`a` + `a/b`；`a/b` + `A`；`x/a` + `X/A/b.txt`；显式目录 `a/` + 文件 `a`。
       - 以上反例都断言：指针字节不变；只剩 `app-1.0.0` 与 `staging`；staging 为空。
  6. **ILCompiler 覆盖加条件**
     - `Bootstrapper/Dfo.Launcher.Bootstrapper.csproj`：`KnownILCompilerPack Update` 改为元数据级条件：`'%(TargetFramework)' == 'net10.0' and VersionLessThan('%(ILCompilerPackVersion)', '10.0.14')`。注释同步更新。
     - 核对结果见 Checks。
  7. **清理残留**
     - `SelfUpdate/LauncherSelfUpdater.cs`：`CleanUp` 末尾调用 `CleanBootstrapperTemporaries`。
       - 删除游戏目录顶层的 `DfoLauncher.exe.<任意>.tmp`，忽略大小写，先清除只读属性。
       - 它在 `ReplaceBootstrapper` 之前执行，不会删到本次替换正在写的临时文件。
     - 测试 `ConfirmRemovesLeftoverBootstrapperTemporaries`：
       - 删除：带 guid 的残留，以及大写、只读的 `DFOLAUNCHER.EXE.x.TMP`；
       - 保留：`DfoLauncher.exe.bak`、`DfoLauncher.exe.tmp`、`other.exe.1.tmp`、子目录里的同名文件；
       - 引导器本身不变。
  8. **偶发失败的测试**（根因与验证见 Why）
     - `Updates.Tests/Updates/ContentScenario.cs`：
       - `CdnHandler` 新增客户端侧请求记录 `Sent`：请求交给 `SocketsHttpHandler` 时按发出顺序写入，记下实际发出的 Range（`StripRange` 之后），收到响应头时填上状态码；已取消的请求不记录。
       - 新增 `ClearSent`。`ContentScenario.Requests`、`RequestsFor`、`ClearRequests` 都改用这份记录。
     - `ObjectDownloaderTests`、`ContentUpdaterTests`：原用 `Cdn.Requests` 的地方改为 `scenario.Requests`。
       - `InterruptionsWithProgressDoNotCountAsFailures` 改为断言完整的 Range 序列（无、16K…96K），比原来只看最后一条更严。
       - `NewDownloaderInstanceResumesFromPartOnDisk` 的"新进程"改用新的 `CdnHandler` 和 `HttpClient`，断言恰有一条请求，为 `bytes=65536-`、206。
     - `SelfUpdate/SelfUpdateScenario.PackageRequests` 同样改用客户端侧记录（`InterruptedTransfersAreRetriedAndResumed` 有同样的竞态）。
     - 顺带改了一处产品代码：`ObjectDownloader.RunItemAsync` 拿到并发名额后，先检查取消再开始。
       - 起因：改用客户端记录后，`MissingObjectStopsSessionWithoutRetry` 暴露出一个时序：f0 返回 404 使会话停止，同时释放名额；排队的 f1 可能先拿到名额、后才看到取消，于是带着已取消的令牌去做哈希、发请求。
       - 这个请求在发出前就被 HttpClient 拒绝，服务端看不到，但属于多余的工作。
  9. **启动器本地文件纳入保留区**
     - `Contracts/Manifests/ContentManifestRules.cs`：
       - `IsLauncherReserved` 的根目录单文件集合改为 `DfoLauncher.exe`、`Launcher.ini`、`Launcher.settings.json`、`Launcher.preferences.json`，忽略大小写，只匹配游戏目录根。
       - `Validate` 对这些路径给出专门的错误"属于启动器自己的区域…，版本文件不能列出"。原来只报通用的"越界或不合法"。
     - 测试：
       - `ContentManifestRulesTests`：
         - 6 个大小写变体被拒；
         - 7 个相似路径放行（子目录同名、`.bak`/`.old`/`jsonx` 等）；
         - `IsLauncherReserved` 正反例 6 例；
         - `ManifestListingLauncherLocalFilesIsRejected`（3 例）：`protect` 为空也拒绝，错误文字含路径与"启动器"。
       - `PathGuardTests`：新增 3 个签名有效但列出这些路径的版本文件（含 `protect` 为空、小写 `launcher.ini`），都整份拒绝，游戏目录不变。
       - `ContentApplierTests.ProtectedAndReservedPathsAreNeitherDeletedNorOverwritten`：手工计划加入覆盖 `launcher.SETTINGS.json`、删除 `LAUNCHER.PREFERENCES.JSON` 与 `Launcher.settings.json`；两个文件原样保留。
     - 对已有测试的影响：
       - 网关测试的样例版本文件只有 `Script.pvf`、`ImagePacks2/a.NPK`，`protect` 含 `Launcher.ini`；`AdminVersionApiTests` 的 `Launcher.ini.` 用例仍被拒。321 个全过，未改。
       - 发布工具测试的工作区里，`Launcher.ini` 被默认 `protect` 排除，不进版本文件，全过。

- **Why**（实质性的本地选择）：
  - **第 8 项的根因**：
    - `MockCdn` 在中间件的 `finally` 里、即服务端处理完一个请求之后才记录，所以 `Cdn.Requests` 的顺序是完成顺序，不是发出顺序。
    - 断线测试中，客户端在 16K 处放弃响应体，`SocketsHttpHandler` 在后台排空或断开这条连接。服务端这个请求什么时候结束，与下载器的下一次请求无关。
    - 机器繁忙时，较早的请求可能在后面的请求之后才被记上；剩余数据装不进 Kestrel 与套接字缓冲区的请求，更依赖后台排空。
    - 原失败记录"最后一条是 `bytes=65536-`"正好对应第 5 次请求：它是最后一个剩余 80K、装不进缓冲区的请求。
    - 同理，下载器返回时这类请求可能还没被记上，所以条数也不可靠。
  - **第 8 项的验证**：
    - 用临时探针测试复现：6 个并行 worker，各循环 25 次，同时开 2 × 核数个忙等线程制造 CPU 争用。
    - 结果：服务端记录 150 次中顺序错乱 4 次（如 `…,bytes=65536-,bytes=49152-,…`）；客户端记录 0 次。
    - 无负载时跑了 300 多次都没复现，与"整套并行跑约 1/15"相符。
    - 探针已删除，没有加大任何等待时间。
  - **第 1 项的前提**：
    - 网关拒绝不大于当前有效版本的发布（`ContentReleaseService` 的 `version_not_greater`），有效版本只增。所以"记录版本 ≤ installed"只可能是提交后清除失败的残留。
    - 将来如果加入"撤回版本"之类的降级能力，这条规则要重新审视：降级中断后留下的记录会被误判为残留。
  - **第 3 项"按失败处理"的解读**：
    - 超过上限后，有进展的断线不再豁免，按普通失败计入 `RetryDelays`（默认再重试 3 次，带退避），而不是立即报错。
    - 计数按会话：换实例或进程重启后从 0 开始，不持久化跨会话的累计。
  - **第 4 项 attempts 写 1**：
    - 任务文件没规定 attempts 的值。这一次启动本身就是对最高版本的一次尝试，与 `Unconfirmed` 分支"先加 1 再启动"一致。
    - 这样最高版本起不来时，共启动 2 次后回退，与正常更新相同；写 0 会多试一次。
  - **第 2 项读不了时保留**：
    - 只来自记录的路径本来就不确定是否由更新写入，读不了时宁可多留一个文件。
    - 留下的文件在提交后变成不受管文件，不影响重新检查：记录已清空，不会报 `update_incomplete`。
  - **第 6 项的生效方式**：
    - `-getItem` 直接看到的四项都是 10.0.14。原因是还原后的 `Microsoft.DotNet.ILCompiler` 包自带的 targets 会把所有 `KnownILCompilerPack` 改成包的版本，与本项目的条件无关。
    - 因此核对条件时用 `-p:_IlcReferencedAsPackage=false` 关掉这一步。
  - **行尾**：
    - 全部改动文件现为 LF、无 BOM。
    - 其中 `ContentManifestRules.cs`、`ContentManifestRulesTests.cs`、`PathGuardTests.cs` 在索引中原是 CRLF，按"行尾一律 LF"统一后，`git diff --stat` 显示为整文件改动。
    - 实际改动请用 `git diff --ignore-space-at-eol` 查看：这三个文件分别为 +16/−4、+38、+7；23 个文件合计 +777/−76。

- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx` 连跑 10 次（04:15:46–04:18:15），每次都是 Gateway.Tests 321、Dfo.Launcher.Tests 162、Updates.Tests 646 全部通过，0 失败。

    | 次 | Gateway.Tests | Dfo.Launcher.Tests | Updates.Tests |
    |---|---|---|---|
    | 1–10 | 321/321 | 162/162 | 646/646 |

    Updates.Tests 原为 605，本单元新增 41 个。
  - **AOT 发布**：
    - 步骤：先删 `obj/Release`、`bin/Release`；PATH 加入 `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer`；执行 `dotnet restore -r win-x64 --force`；再执行 `dotnet publish Launcher/Dfo.Launcher.Bootstrapper -c Release -r win-x64`。
    - 结果："Generating native code"，0 警告，0 错误；`publish/DfoLauncher.exe` 为 1,626,112 字节。
  - **ILCompiler 版本核对**：
    - `obj/project.assets.json`：AOT 发布还原后、解决方案普通还原后各核对一次，结果相同。
      - 解析到 `Microsoft.DotNet.ILCompiler/10.0.14`、`runtime.win-x64.Microsoft.DotNet.ILCompiler/10.0.14`；
      - net10.0 的下载依赖为 `Microsoft.NETCore.App.Runtime.NativeAOT.win-x64 [10.0.14]` 与 `runtime.win-x64.Microsoft.DotNet.ILCompiler [10.0.14]`。
    - `ilc.rsp`、`link.rsp` 引用 `ilcompiler\10.0.14` 与 `nativeaot.win-x64\10.0.14`。
  - **条件本身的核对**（`dotnet msbuild -getItem:KnownILCompilerPack -p:_IlcReferencedAsPackage=false`）：
    - 默认：net10.0 = 10.0.14；net9.0/8.0/7.0 保持 SDK 的 9.0.18/8.0.29/7.0.20。改动前这三项也被改成 10.0.14。
    - 传 `-p:BootstrapperILCompilerVersion=10.0.5`，模拟 SDK 自带版本更高的情况：net10.0 保持 SDK 的 10.0.10，不会被压回旧版本。

- **Remaining**：
  - **发布工具**（边界外）：
    - `SourceScanner` 只按 `protect` 排除文件，而 `ProtectMatcher.DefaultPatterns` 只有 `Launcher.ini`、`launcher/**`、`.dnfupdate/**`、`screenshot/**`、`*.ini.user`。
    - 客户端源目录里有 `Launcher.settings.json`、`Launcher.preferences.json` 或 `DfoLauncher.exe` 时，会生成网关必拒的版本文件。`DfoLauncher.exe` 这一条此前就存在。
    - 建议发布工具同样跳过 `ContentManifestRules.IsLauncherReserved` 命中的路径，或把这些文件加进默认 `protect`。
  - **`MockCdn`**（Mocks 项目，边界外）：
    - 请求记录写在响应结束之后，`ReceivedAt` 实际是完成时间。
    - 本单元改为在测试侧用客户端记录，`MockCdn` 未改。之后再用 `MockCdn.Requests` 断言顺序或条数的测试，会有同样的竞态。
  - **自更新安装包下载器**：`LauncherPackageDownloader` 同样"有进展的断线不计失败"，但没有续传等待和次数上限。第 3 项只覆盖内容下载器，任务文件没列这一项，未改。
  - **第 5 项缺一条测试**：解压时"实际字节超过条目声明大小"这道防线没有专门测试，需要手工伪造 zip 中央目录里的大小。声明大小的总量上限与 CRC 校验已有覆盖。
  - **交给文档单元补进设计稿**：
    - `RecordOnlyDeletes` 的哈希条件；
    - 不大于 installed 的记录视为残留（依赖网关版本只增）；
    - `ResumeDelay` 500ms 与每文件 50 次上限；
    - 指针损坏且有多个版本时写 `{最高, 次高, false, 1}`；
    - 解压上限 `min(20 × size, 2 GiB)`，文件/目录同名归为 `package_invalid`；
    - 确认启动时清理 `DfoLauncher.exe.*.tmp`；
    - 启动器保留区新增三个本地文件。

### 快速评审

- 评审级别：执行中改动触及共享契约、引导器恢复逻辑和下载器产品代码，主代理把评审从 not-required 提升为 required。
- 第 1 轮结论：approved，没有阻塞问题，9 项逐一核对，偶发失败的根因分析成立。
- 非阻塞建议的去向：
  - 1、2、5：作为残留风险或依赖前提，写进设计稿，由 TASK-14 处理。具体是：`Launcher.ini` 不可用时会影响确认，进而引发回退；记录过滤依赖"版本只增"；自更新安装包下载器缺少续传节奏控制。
  - 3：MockCdn 的记录时机，在 TASK-13 中修复。
  - 4：解压时超出声明大小的情况缺少专门测试，列为已知缺口。
