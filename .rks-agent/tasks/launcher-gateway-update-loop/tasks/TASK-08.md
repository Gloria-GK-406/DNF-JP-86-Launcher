# TASK-08 — 更新子系统（二）：下载、应用、更新与修复的执行

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 下载器：并发、断点续传、暂停与继续、限速、重试、解压与校验。
  - 应用器：检查游戏是否在运行、移动文件、删除旧文件、`protect` 防护、`installed.json` 最后原子替换、复用 staging。
  - 编排器 `ContentUpdater`：一个给界面用的状态机，涵盖检查、更新、暂停、修复。
  - 覆盖 RQ-034、RQ-035、RQ-037（执行部分），对应 AC-034、AC-035、AC-037；对应 Plan T-006。
- Owned boundary：`Launcher/Dfo.Launcher.Updates/**`、`Launcher/Dfo.Launcher.Updates.Tests/**`、`Launcher/Directory.Packages.props`
- Required checks：解决方案构建通过，全部测试通过，连跑两次稳定。
- Dependencies：TASK-07
- Result review：required。下载、应用写错会损坏玩家的游戏目录（删错文件、留下半新半旧的状态），中断与恢复路径也很难靠单个测试完全暴露；界面直接消费 `ContentUpdater` 的状态。

## Detailed Plan

### 下载器（`Content/ObjectDownloader.cs`）

- **输入与目录**：输入是 TASK-07 的 `ContentUpdatePlan.Downloads`。staging 目录为 `<游戏目录>/.dnfupdate/staging/`。
- **文件命名**：
  - 已校验的成品叫 `<sha256>`，内容是解压后的原文件；
  - 下载中的文件叫 `<sha256>.part`，内容是对象原始字节，可能是压缩的。
- **每个文件的处理**：
  1. 成品已存在时，重新计算一次哈希，相符就跳过（这就是复用 staging）；不符就删掉。
  2. `.part` 已存在时，带 `Range: bytes=<长度>-` 请求，按返回码处理：
     - 206：追加写入；
     - 200：清空后从头写；
     - 416：视为已下载完，进入校验。
  3. 下完后，如果有 `zsize`，先校验长度等于 `zsize`，再用 ZstdSharp 解压到 `<sha>.tmp`，然后计算 sha256；没有 `zsize` 就直接对 `.part` 计算。哈希相符就改名为成品，不符就删除并计一次失败。
  4. 网络错误、哈希不符时重试 3 次，退避 1s、2s、4s；仍失败就报 `download_failed`，附文件路径。
  5. 对象返回 404 时，立即停止整个会话，报 `object_missing`，提示文字为"更新文件已变化，请重新检查更新"，不重试。
- **并发**：最多 4 路，由 `SemaphoreSlim` 控制，可以配置成更小的值。
- **暂停**：`Pause()` 取消内部的 CancellationTokenSource，正在写的 `.part` 保留，会话结束时状态为 `Paused`。再次调用 `RunAsync` 时从断点续传。进程重启后同样能续传，因为状态全在磁盘上。
- **限速**：所有 worker 共享一个令牌桶，单位字节/秒，0 表示不限。运行期间可以通过 `SetRateLimit` 修改，即时生效。
- **进度**：总字节、已下载字节（含续传前已有的部分）、近 3 秒滑动平均速度、剩余时间、当前文件、已完成文件数。以事件或 `IProgress` 形式发出，节流到每 250ms 最多一次。

### 应用器（`Content/ContentApplier.cs`）

- **游戏是否在运行**：通过可注入的 `IGameProcessProbe` 判断。默认实现枚举名为 `DNF` 的进程，比较 `MainModule.FileName` 与 `<游戏目录>/DNF.exe`；读不到路径时保守地视为正在运行。游戏在运行时报 `game_running`，不改动任何文件。
- **再次防护**：每个目标路径都重新做一次 `Path.GetFullPath` 防护，与 TASK-07 的校验器共用同一段代码。
- **移动文件**：把成品移动到目标位置，必要时先建目录，使用 `File.Move(overwrite: true)`。同一个 sha 对应多个路径时，前面的路径用复制，最后一个路径用移动。
- **删除**：删除集合里的文件逐个删除，文件不存在时忽略；`protect` 中的路径再检查一次，命中就跳过。
- **提交**：最后用 TASK-07 的 `InstallState` 原子写入目标版本文件的原文。这一步就是提交点。
- **清理**：清掉 staging 中本次已用掉的成品，以及残留的 `.tmp` 文件。

### 链接与 reparse point

junction 和符号链接按"信任本地"处理：游戏目录中已存在的链接会被跟随，不另做拒绝。版本文件本身无法创建链接，路径防护只做字符串运算。把这一点写进类注释；Result 里记一句，供设计稿记录。

### 编排器（`ContentUpdater.cs`）

给界面用的状态机，线程安全，状态变化时触发 `Changed` 事件。

**状态**：

| 状态 | 附带信息 |
|---|---|
| `Idle` | |
| `Checking` | |
| `UpToDate` | |
| `UpdateAvailable` | 计划 |
| `NeedsRepair` | |
| `Downloading` | 进度 |
| `Paused` | 进度 |
| `Applying` | |
| `Scanning` | 修复进度 |
| `Failed` | 错误码、消息；可重试 |
| `TrustNotConfigured` | |
| `NoRemoteVersion` | |
| `InvalidManifest` | |
| `GatewayError` | |

**方法**：
- `CheckAsync`
- `UpdateAsync`：从 `UpdateAvailable` 或 `Paused` 开始，依次下载、应用，然后重新检查一次，确认结果是 `UpToDate`
- `Pause`
- `RepairAsync`：取目标版本文件，交给 TASK-07 的修复规划器扫描，然后下载、应用，再重新检查
- `SetRateLimit`
- `CanStartGame`：只有 `UpToDate` 时为 true

`object_missing` 进入 `Failed` 后，再调一次 `CheckAsync` 就能恢复。

**界面文案**：只提供错误码和简短的中文消息，不写解释性的长句。

### 测试（`Updates.Tests/Updates/`）

用 TASK-02 的发布器生成真实的对象和版本文件，用 TASK-03 的 `MockCdn` 提供下载。并发计数、失败注入、慢速传输用一个包装 `HttpMessageHandler` 实现。

**AC-034（下载）**：
- 同时在途的请求数始终 ≤ 4。
- 下载到一半时调 `Pause`，再调 `RunAsync`，`MockCdn` 记录到带 `Range` 的请求，且起点等于 `.part` 的长度。
- 新建一个下载器实例（模拟进程重启）后续传，同样带 `Range`。
- 设置限速，比如 256 KB/s 下载约 768 KB，耗时不少于约 2.5 秒（放宽阈值，避免测试不稳定）。
- 注入前 2 次失败：成功。注入 4 次失败：报 `download_failed`。
- 对象内容被篡改：哈希不符、重试后失败，篡改过的内容不会进入成品。
- 压缩对象解压后哈希正确。

**AC-035（应用）**：
- 游戏在运行（用 probe stub 模拟）：报 `game_running`，游戏目录与 `installed.json` 都不变。
- `protect` 内的文件不被删除或覆盖。
- 中断与续传：
  - 在移动了部分文件后，用注入的故障或取消让应用器中断，此时 `installed.json` 仍是旧版本；
  - 再走一遍检查加更新，最终完成，并且 staging 中已校验的成品被复用，不再请求 CDN。
- 删掉一个对象得到 `object_missing`；恢复对象后重新检查，可以完成更新。

**AC-037（修复）**：
- 删除一个受管文件、改动一个受管文件、放入一个不受管文件，然后执行 `RepairAsync`：前两个被恢复，第三个不变，`installed.json` 被重写。
- 没有 `installed.json` 时修复：修复完成后写出 `installed.json`。

**编排器**：状态序列符合预期；`CanStartGame` 只在 `UpToDate` 时为 true；PVF 被改动后，修复或更新完成后可以开始游戏。

## Result

- **Outcome**：done

- **Changed**（均在 Owned boundary 内；`Directory.Packages.props` 未改，ZstdSharp.Port 已在其中）：
  - `Launcher/Dfo.Launcher.Updates/Dfo.Launcher.Updates.csproj`：引用 `ZstdSharp.Port`。
  - `Content/ContentStaging.cs`（新）：staging 目录与 `<sha>`、`<sha>.part`、`<sha>.tmp` 命名，sha 一律小写并先校验格式。
  - `Content/DownloadRateLimiter.cs`（新，internal）：共享限速器，字节/秒，0 不限，`SetRate` 唤醒等待者立即生效。
  - `Content/ObjectDownloader.cs`（新）：`ObjectDownloader`、`ObjectDownloaderOptions`、`DownloadProgress`、`DownloadResult`、`DownloadOutcome`、`DownloadErrors`。
  - `Content/ContentApplier.cs`（新）：`ContentApplier`、`IGameProcessProbe`、默认 `GameProcessProbe`、`ApplyResult`、`ApplyOutcome`、`ApplyProgress`、`ApplyErrors`。类注释写明链接与 reparse point 的"信任本地"处理。
  - `ContentUpdater.cs`（新）：`ContentUpdater`、`ContentUpdaterState`（任务文件列出的 14 个状态）、`ContentUpdaterSnapshot`、`ContentUpdaterErrors`。
  - `Content/ContentDiff.cs`：新增 `IsCurrentAsync`（大小相同才算哈希，读不了算不一致）；`Content/ContentRepairPlanner.cs` 删掉自己的同名私有方法改调它，行为不变。下载器、应用器也用它。
  - 测试 `Launcher/Dfo.Launcher.Updates.Tests/Updates/`：
    - `ContentScenario.cs`：真实发布工具（`KeyGenerator` + `ContentPublisher`）生成对象与签名版本文件，`MockCdn` 提供下载，假网关返回有效版本；`CdnHandler` 包住真实 `SocketsHttpHandler`，统计在途请求数、注入失败、去掉 Range、放慢或在指定字节处卡住响应体；`StateRecorder` 记录状态序列。
    - `ObjectDownloaderTests.cs`（20）、`ContentApplierTests.cs`（9）、`ContentUpdaterTests.cs`（14）。

- **Why**（实质性的本地选择）：
  - **目标位置已是该内容就不下载，应用器同样跳过**。任务文件要求"应用中断后再走一遍检查加更新，staging 中的成品被复用，不再请求 CDN"，而已移动到位的文件在 staging 里已经没有成品、`installed.json` 又仍是旧版本，按设计稿 6.6 会被再下载一次。为了让这条字面成立，下载器在下载前多做一步：每个目标位置大小相同时计算哈希，全部相符就判为已就绪；应用器发现没有成品时同样核对目标位置，相符就跳过，不符才报 `staging_missing`。代价是大小相同的变更文件会被多读一次，读不了一律按不相符处理。
  - **下载失败时停止整个会话**：除 404 外，某个文件重试用尽报 `download_failed` 时也取消其余 worker，尽快把错误交给界面；已下的 `.part` 和成品都保留，重试时续传、复用。
  - **防御性检查**（任务文件未列出）：
    - 下载中字节数超过 `zsize`/`size` 立即截断 `.part` 并计一次失败；解压输出超过 `size` 立即判为不符，防止 CDN 返回超大内容或解压炸弹写满磁盘。
    - 206 的 `Content-Range` 起点与 `.part` 长度不符时丢掉 `.part` 重下；416 而 `.part` 长度不等于对象大小时同样丢掉重下。
    - 连接提前结束（长度不足）不删 `.part`，下次尝试按 Range 续传；只有长度足够而哈希不符时才删除。
    - 写 `.part` 不响应暂停，只有读和限速等待响应：`.part` 始终是对象的前缀，长度就是续传起点。
    - 响应体连续 30 秒读不到数据算一次网络错误（`HttpClient.Timeout` 在 `ResponseHeadersRead` 下只管到响应头）。
    - 应用器：命中 `protect` 或启动器保留区（`ContentManifestRules.IsLauncherReserved`）的路径既不覆盖也不删除；删除集合中出现目标版本仍列出的路径时跳过；只读属性的目标先清除只读再覆盖或删除；所有路径防护与成品检查在改动任何文件之前完成。
  - **同一 sha 只下载一次**：下载器按 sha 合并，进度的文件数与字节数按对象计。
  - **编排器的失败语义**：失败一律表示为状态，方法正常返回最终快照；只有调用者取消时抛 `OperationCanceledException`，此时有计划就停在 `Paused`（下载前、应用中被取消都一样，再调 `UpdateAsync` 即可，staging 与已到位的文件都会被复用），否则回到 `Idle`。`Failed` 的 `CanRetry` 表示"可以直接再调 `UpdateAsync`"：`object_missing` 为 false 且丢弃计划，必须先 `CheckAsync`；`download_failed`、`game_running`、`apply_failed`、`staging_missing` 为 true。应用后重新检查若同一目标版本仍有差异，报 `update_incomplete`。意外异常（如磁盘写满）报 `unexpected_error`，有计划时可重试。
  - **`Changed` 在内部锁内同步触发**，保证事件顺序与状态顺序一致；代价是处理程序不能同步等待其他线程（如 `Dispatcher.Invoke`），类注释已写明，TASK-10 接线时用异步投递。下载进度由下载器节流到 250ms；修复扫描进度在编排器里同样节流到 250ms（文件多时规划器每个文件汇报一次），扫描结束那次总是发出。
  - **修复计划为空时也执行应用**：不下载，只经过 `Applying` 写 `installed.json`，满足"最后重写 `installed.json`"。
  - **游戏进程探测的默认实现**：读不到某个 `DNF` 进程的主模块路径时视为正在运行；进程已退出的不算。
  - **链接与 reparse point**（供设计稿记录）：游戏目录中已存在的 junction、符号链接会被跟随，不另做拒绝；版本文件本身无法创建链接，路径防护只做字符串运算。

- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx` 连跑两次全部通过，结果一致：79 + 321 + 452（Updates.Tests 原 409，新增 43）。Updates.Tests 另外单独连跑 3 次，均通过。
  - 时间相关的测试：重试退避在场景里注入为 0；限速测试 256 KB/s 下载 768 KB，断言耗时 ≥ 2.5 秒（理论约 2.8 秒）；限速即时生效的测试在 32 KB/s 下开始后取消限速，断言 15 秒内完成（按原限速需 30 秒以上）；退避测试断言两次 300ms 退避后耗时 ≥ 500ms。暂停与取消用"响应体卡在指定字节处"的门控实现，不依赖时序。
  - AC-034：并发 12 个对象时在途请求数在 2 到 4 之间，配置为 1 时恰为 1；暂停后 `.part` 长度等于卡住处的字节数，继续时 MockCdn 记录到 `Range: bytes=100000-` 且返回 206；换新的 `HttpClient` 与下载器实例同样带 Range 续传；`.part` 已完整时收到 416 并直接校验；服务器忽略 Range 返回 200 时从头写；注入 2 次失败成功，4 次失败报 `download_failed` 并附路径；对象被篡改（原样存放与压缩存放各一例）重试后失败，staging 中没有成品，4 次请求都不带 Range；压缩对象解压后内容正确；已有成品被复用、损坏的成品被替换；目标位置已是该内容时不请求；调用者取消时抛出并保留 `.part`；进度最终已下载字节等于总字节，续传后的第一次汇报包含已有部分。
  - AC-035：游戏运行时报 `game_running`，游戏目录快照与 `installed.json` 不变；`protect` 与启动器保留区内的文件不被覆盖或删除；应用到第 2 个文件时取消，`installed.json` 仍是旧版本，同一计划再应用一次补完；独占锁住一个目标文件使应用中断后，用新的编排器检查加更新完成且 CDN 请求数为 0；游戏运行失败后直接重试同样 0 请求；成品缺失时报 `staging_missing` 且不改动任何文件；含 `..` 的计划在改动前被拒；只读目标被覆盖；对象 404 报 `object_missing`（消息"更新文件已变化，请重新检查更新"，不可直接重试），恢复对象后重新检查可以完成更新。默认进程探测用假 `DNF.exe` 实测：从该目录运行时判为运行，换目录、进程退出后判为未运行（本机有其他 DNF 进程时跳过反例）。
  - AC-037：删除一个受管文件、改动一个受管文件、改动 PVF、放入一个不受管文件后修复：前三者恢复，不受管文件不变，格式不同的 `installed.json` 被重写为网关原文；没有 `installed.json` 时修复只下载缺失的那一个文件并写出 `installed.json`；无需修复时也重写 `installed.json`。
  - 编排器：更新的状态序列为 `Checking → UpdateAvailable`，`Downloading → Applying → Checking → UpToDate`；修复为 `Checking → Scanning → Downloading → Applying → Checking → UpToDate`；每个快照的 `CanStartGame` 都恰好等于"状态为 `UpToDate`"；PVF 被改动后 `CanStartGame` 为 false，更新后为 true；下载中再调 `CheckAsync` 抛出；暂停、调用者取消后都能继续；信任根未配置、无有效版本、签名无效、网关不可达分别映射到对应状态。

- **Remaining**：
  - staging 只清理本次计划用到的对象和残留的 `.tmp`（按任务文件）。版本变化后被放弃的旧 `.part`、旧成品会一直留在 `.dnfupdate/staging/`；要不要在提交后清空整个 staging，留给后续决定。
  - `Pause` 只在下载器会话运行时有效：在 `Checking`、`Scanning` 或从 `UpdateAvailable` 刚切到 `Downloading`、下载器尚未开始的极短窗口内按暂停会被忽略。界面只在 `Downloading` 显示暂停按钮，影响很小。
  - 界面接线在 TASK-10：用 `ContentUpdater` 的快照驱动主按钮与进度区；`Changed` 需异步投递到界面线程；CDN 用的 `HttpClient` 不要开启自动解压；`ContentUpdater` 的便捷构造函数已按默认组件组装。

### 第 2 轮（快速评审 changes_required 后返工）

- **改了什么**：
  - **B1 限速误触发读取超时**：`ObjectDownloader.ReceiveAsync` 改为每次读取单独建 linked CTS 再 `CancelAfter(ReadTimeout)`，超时只覆盖读取本身，不含限速等待；超时后的 CTS 不再复用。
  - **U1 中断后有效版本变化**（对设计稿 6.6 的偏差，由主代理决定）：
    - `InstallState` 新增 `applying.json`：
      - `WriteApplying`：原子写入；
      - `ReadPending`：返回 `PendingApply`，含解析得到的记录和损坏标记；
      - `ClearPending`；
      - `GetApplyingPath`；
      - 原子写入抽成公共的 `WriteAtomic`。
    - 应用器在路径防护、成品检查全部通过后、改动第一个文件之前写入 `applying.json`（目标版本文件原文）。`installed.json` 提交后删除全部记录，删不掉不影响 Applied 结果。
    - `ContentUpdateChecker`：
      - 记录损坏 → `NeedsRepair`；
      - 存在版本与目标不同的记录时，下载集合与删除集合都按"installed 与每份记录各自相对目标"取并集，删除集合照旧排除 protect；启动器保留区由应用器再防一次；
      - 记录版本与目标相同 → 正常续传。
    - `ContentCheckResult` 新增 `Pending`。`ContentRepairPlanner` 新增带 `pending` 参数的重载，修复时删除集合同样包含"只在记录里出现过"的文件。`ContentUpdater.RepairAsync` 传入这些记录，修复经应用器提交后同样清除记录。
    - **超出评审要求的一点**：连续两次中断时，只保留一份 `applying.json` 不够。例如 v1→v2 中断后 a 已是 v2 内容，v1→v3 又在改 a 之前中断，此时 `applying.json` 被 v3 覆盖；若 v4 与 v3 相同，只看 v1 和 v3 两份列表就看不出 a 需要恢复。因此写新记录时，如果已有一份能解析、版本不同的记录，先另存为 `.dnfupdate/applying-<版本>.json`，检查时把所有记录都并入差异。`applying.json` 的内容仍是目标版本文件原文。
  - **提交后清空 staging**：
    - 只删 staging 顶层文件，不递归；跳过 reparse point，staging 目录本身是链接时整个跳过；
    - 不用 `Directory.Delete(recursive)`，吞掉一切异常；
    - 注释写明"前提是没有下载器正在写 staging"；
    - 原来只清理"本次用掉的成品和 `.tmp`"的逻辑删除，第 1 轮 Remaining 第一条随之作废。
  - **断电持久性**：
    - 不压缩的对象：改名前对 `.part` 做 `Flush(true)`；
    - 压缩对象：解压校验通过后对 `.tmp` 做 `Flush(true)` 再改名；
    - 每次接收结束时也对 `.part` 做 `Flush(true)`。
  - **重试计数**：
    - 失败分两类：传输失败（网络错误、超时、HTTP 状态不对、连接提前结束），以及内容不对（哈希不符、大小不符、续传位置不符，这类 `.part` 已被丢弃）。
    - 传输失败时，如果 `.part` 比本次会话中任何时候都长，就算有进展：不计失败，立即续传。
    - 只看"是否超过历史最长"，是为了防止服务器每次从头给几字节就断时无限重试。
    - 内容不对总是计入失败。
  - **默认进程探测测试**：等 `fake-dnf-launch.json` 出现后再断言。
  - **行尾**：
    - `ContentDiff.cs`、`ContentRepairPlanner.cs`、`.csproj` 恢复为 LF；
    - 全部新文件和本轮改动的 `.cs` 统一为 LF；
    - `git diff --stat` 现只显示真实改动：ContentDiff +26、ContentRepairPlanner +23/−23（重载）、csproj +4/−1。

- **怎么检查的**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx` 连跑两次，均为 79 + 321 + 465 全部通过（Updates.Tests 第 1 轮为 452，本轮新增 13）。Updates.Tests 另外单独连跑 3 次，均通过。
  - 新增和修改的测试：
    - **B1**：`RateLimitWaitDoesNotCountTowardsReadTimeout`。`ReadTimeout` 为 200ms，限速 16 KB/s、每块 16 KB，每块约等 1 秒。断言结果为 Completed，且对象只请求了 1 次；只请求 1 次这一条保证不是靠重试续传凑成的成功。
    - **U1**：
      - `TargetChangingAfterInterruptedApplyStillEndsExactlyOnNewTarget`：v1→v2 在全部移动、删除之后、提交之前中断（a 已变更、b 已删除、c 已新增）；有效版本随后变为 v3（a、b 回到 v1 的内容，c 不存在）；检查加更新后，游戏目录（除 `.dnfupdate`）与 v3 加上不受管文件完全一致，未提交记录已清空。
      - `TwoInterruptedAppliesAreBothRemembered`：覆盖上面的两次中断场景。临时去掉"另存旧记录"后，这条和 `NewRecordPreserves…` 都会失败，证明它们确实依赖这个机制。
      - `RepairClearsPendingRecords`：中断后执行修复，结果与目标完全一致，记录被清除。
      - `PendingApplyTests`（6 条）：并集差异的精确下载、删除集合；记录版本与目标相同时正常续传；残留的同版本记录不影响 UpToDate；记录损坏 → NeedsRepair；另存与清除；修复规划按记录补充删除。
      - 应用器测试补充：中断后 `applying.json` 等于目标原文，完成后被删除。
    - **清空 staging**：已有的应用测试中，staging 里另放其他版本的 `.part`、子目录文件、指向外部目录的 junction。提交后顶层文件全部删除，子目录文件、junction 及其指向的内容都不动。
    - **重试计数**：
      - `ThreeInjectedFailuresAreRetriedToSuccess`；
      - `InterruptionsWithProgressDoNotCountAsFailures`：6 次断线、每次多 16 KB，共 7 次请求后成功，最后一次带 `Range: bytes=98304-`；
      - `InterruptionsWithoutProgressCountAsFailures`：服务器忽略 Range、每次从头给 16 KB 就断，第 1 次算进展，之后 4 次计失败，报 `download_failed`，共 5 次请求。
  - 原有的"篡改对象 4 次请求都不带 Range"仍然成立，内容不对的失败照旧计数。

- **Remaining（本轮新增与更新）**：
  - 第 1 轮 Remaining 中"staging 只清理本次用到的对象"一条已由本轮解决。
  - **已知限制：文件与目录互相转换**。某个路径在一个版本里是文件、在另一个版本里变成同名目录（例如 `a/b` 从文件变成目录 `a/b/` 下的文件，或反过来）时：应用器先移动后删除，`Directory.CreateDirectory` 或 `File.Move` 会因为同名的文件或目录已存在而失败，报 `apply_failed`；重试时同样失败，只能手工处理。本轮只记录，不修。
  - `ClearPending` 删不掉记录（例如被占用）时，残留的旧版本记录会让下次检查把它并入差异，最坏情况是多下载一些文件，或报 `update_incomplete` 提示修复。不会把游戏目录弄成错误内容。
  - 设计稿 6.6 需要补记：新增 `applying.json` 和 `applying-<版本>.json`，以及检查时的并集规则。设计稿不在本单元边界内，由主代理记录偏差。

### 快速评审

- **第 1 轮**：changes_required。
  - B1：限速等待被计入读取超时。
  - U1（上游问题）：应用中断后有效版本变化，导致游戏目录被静默损坏。主代理决定加记录、取并集来修，并作为对设计稿 6.6 的偏差记入。
  - 另有 6 条非阻塞建议。
- **第 2 轮**：approved。B1 已修复；U1 的并集与多份记录逻辑正确；6 项一并处理，没有引入新问题。
- 第 2 轮的非阻塞建议 1–3 转入 TASK-12：
  1. 忽略过期的记录；
  2. 只来自记录的删除路径，要哈希相符才删；
  3. 有进展的断线续传前加短暂延迟。
- 建议 4（把这次偏差补记进设计稿）由最后的文档单元处理。
