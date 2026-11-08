# TASK-07 — 更新子系统（一）：网关客户端、检查更新、PVF 校验、差异与修复规划

## Task Unit Contract

- Revision: 1
- Outcome and references:
  - 新建无 UI 类库 `Dfo.Launcher.Updates`，内容包括：网关 v2 客户端、信任根读取、版本文件校验（含路径防护）、本地安装状态、检查更新（只比版本号，外加 `Script.pvf` 校验）、差异规划、修复规划（全量哈希）。
  - 下载与应用在 TASK-08。
  - 覆盖 RQ-032、RQ-033、RQ-036、RQ-037 的规划部分、RQ-040 的启动器侧，以及 AC-032、AC-035 的路径防护部分和 AC-002 的"未配置信任根"部分。
  - 对应 Plan T-006、BD-001、BD-002。
- Owned boundary:
  - `Launcher/Dfo.Launcher.Contracts/**`（只放共享的版本文件结构校验）
  - `Launcher/Dfo.Launcher.Gateway/Releases/ManifestRules.cs` 与 `Launcher/Dfo.Launcher.Gateway.Tests/**`（只用于改为调用共享校验）
  - `Launcher/Dfo.Launcher.Updates/**`（新建）
  - `Launcher/Dfo.Launcher.Updates.Tests/**`
  - `DNF-JP-86-Launcher.slnx`
  - `Launcher/Directory.Packages.props`
- Required checks: 解决方案构建通过、全部测试通过。
- Dependencies: TASK-01, TASK-02, TASK-03, TASK-04（TASK-04 把 `GetObjectUri` 与 `ProtectMatcher` 上移到了 Contracts）
- Result review: required。理由：
  - 检查与差异一旦算错，所有玩家要么漏更新，要么被误删文件。
  - 路径防护一旦漏掉，恶意版本文件就能写到游戏目录之外。
  - TASK-08 和界面都消费这里的计划结构。

## Detailed Plan

### 项目

`Launcher/Dfo.Launcher.Updates/Dfo.Launcher.Updates.csproj`：net10.0，引用 Contracts。

命名空间用 `Dfo.Launcher.Updates.*`。注意启动器 WPF 项目里已有同名命名空间下的 `IUpdateService`、`UpdateSnapshot`、`ContentUpdateStatus`、`ContentUpdateKind`，这几个类型名在本库中**不要使用**，界面接线时（TASK-10）再统一替换。

### 网关客户端（`Gateway/GatewayClient.cs`）

接口为 `IGatewayClient`，方法：
- `GetStatusAsync`
- `GetNoticesAsync`
- `GetEventsAsync`
- `GetChangelogAsync(page, pageSize)`
- `GetContentManifestJsonAsync`：返回原文
- `GetLauncherManifestJsonAsync`：返回原文
- `RegisterAsync`
- `LoginAsync`

所有方法返回统一的结果类型，含 `Value`、`ErrorCode`、`Message`、`FieldErrors`、`HttpStatus`。行为参照现有的 `Launcher/Dfo.Launcher/Api/LauncherApiClient.cs`：
- 不跟随重定向；
- 有操作超时；
- `network_error`、`request_timeout`、`invalid_response` 的提示文字与它一致；
- 非 2xx 响应解析 `ApiError`；
- 无有效版本时返回错误码 `no_version`，不当作异常处理。

`GatewayStatus` 要做一致性校验，以下情况一律视为 `invalid_response`：
- `ready` 却没有 `server`；
- `unavailable` 却没有合法的 `reason`；
- 未知的 `status`。

### 信任根（BD-002）

`UpdateTrust`：
- `FromAssembly(Assembly)` 读取 `[AssemblyMetadata("LauncherSigningPublicKey", ...)]`。值为空或不存在时，`IsConfigured` 为 false。
- 也可以直接用公钥构造，供测试使用。

只要未配置，任何检查与修复都返回 `TrustNotConfigured` 状态，不读取网络内容、不写任何文件。

### 版本文件校验（RQ-036）

先读网关 `Launcher/Dfo.Launcher.Gateway/Releases/ManifestRules.cs` 中已有的结构规则（TASK-05），把与游戏目录无关的那部分抽到 Contracts 的 `ContentManifestRules`，网关和启动器都用这一份。两边的规则必须一致：否则网关可能接受一个启动器会拒绝的版本，导致所有玩家都无法更新。

- 共享规则：`schema`、`files` 中是否有空项、哈希与大小、路径格式、路径是否重复、`protect` 模式、`objectBase` 的格式（https，或 loopback 上的 http；网关同样拒绝非 loopback 的 http，以免添加了启动器不认的版本）。保留网关已有测试的语义；有冲突时取更严格的一方，并在 Result 里说明。
- 网关的 `ManifestRules` 改为调用共享规则，网关的测试数量不得减少。
- 启动器侧另有 `Content/ManifestValidator.cs`：先调共享规则，再加上只在启动器侧才有意义的检查（与游戏目录组合后的 `GetFullPath` 防护）。

以下是启动器侧完整的检查清单：

输入为签名已通过的 `ContentManifest`。以下任何一条不满足，整份版本文件都被拒绝，并返回具体原因：
- `schema == 1`。
- `files` 中没有 null 项。
- `sha256` 是 64 位十六进制，`size ≥ 0`，`zsize` 为空或 > 0。
- 路径非空，以 `/` 分隔，不含 `\`、`:`，不以 `/` 开头，没有空段、`.` 段、`..` 段，不含非法文件名字符。
- 路径与游戏目录组合并 `Path.GetFullPath` 后仍位于游戏目录之下。
- 路径不命中 `protect`，使用 Contracts 中的 `ProtectMatcher`。
- 路径不重复，比较时忽略大小写。
- `objectBase` 是 http 或 https 的绝对 URL。另外，http 只允许 loopback，这与 `Launcher.ini` 的规则一致；本地 e2e 用的是 loopback。

### 本地安装状态（`Content/InstallState.cs`）

- 状态存放在 `<游戏目录>/.dnfupdate/installed.json`，内容是已安装版本的版本文件原文。读取时只解析，不验签（第 6.1 节：信任本地）。
- 文件缺失时返回 `Missing`。
- 解析失败时也返回 `Missing`，后续当作需要修复处理。
- 写入采用原子方式：先写同目录下的临时文件并 flush，再用 `File.Move(overwrite: true)`；目标已存在时用 `File.Replace`。具体用哪个，以 Windows 上的原子性为准。

### 检查更新（`Content/ContentUpdateChecker.cs`，RQ-032 与 RQ-033）

`CheckAsync(gameDirectory, ct)` 返回 `ContentCheckResult`，状态取以下之一：
- `TrustNotConfigured`
- `GatewayError`（附错误码与消息）
- `NoRemoteVersion`
- `InvalidManifest`（附原因：签名或校验失败）
- `NeedsRepair`（没有 `installed.json`）
- `UpToDate`
- `UpdateAvailable`

步骤：
1. 从网关取版本文件原文。
2. 用 `SignedDocument.Parse` 加信任根验签，再用 `ManifestValidator` 校验。
3. 读取 `installed.json`。缺失时返回 `NeedsRepair`，附带目标版本文件，供"检查并修复"使用。
4. 如果目标版本文件含 `Script.pvf`，计算本地 `Script.pvf` 的 sha256：
   - 不一致或文件缺失时，把它加入下载集合，并标记 `PvfMismatch = true`；
   - 版本号相同时也执行这一步；
   - 不读取任何其他游戏文件。
5. 版本号不同时：
   - 下载集合 = 新列表中路径在旧列表里不存在、或 sha256 不同的文件；
   - 删除集合 = 旧列表中有、新列表中没有、且不命中新 `protect` 的路径。
6. 下载集合与删除集合都为空时返回 `UpToDate`，否则返回 `UpdateAvailable`。

`UpdateAvailable` 的计划结构为 `ContentUpdatePlan`，包含：
- 已安装版本、目标版本；
- 目标版本文件对象与原文；
- `Downloads`：`ManifestFile` 列表，每项附对象 URI 与下载字节数（有 `zsize` 时用 `zsize`，否则用 `size`）；
- `Deletes`：相对路径列表；
- `TotalDownloadBytes`；
- `PvfMismatch`。

可否开始游戏的判定：只有 `UpToDate` 才放行。`NoRemoteVersion` 是否放行交给界面层决定，本单元只给出状态。

### 修复规划（`Content/ContentRepairPlanner.cs`，RQ-037 的规划部分）

`PlanAsync(gameDirectory, targetManifest, installedManifest?, IProgress<RepairScanProgress>, ct)`：
- 逐个文件计算 sha256，进度汇报已扫描的文件数与字节数，支持取消。
- 下载集合 = 缺失的文件或 sha256 不一致的文件。
- 删除集合：有 `installed.json` 时，取旧列表中有、新列表中没有、且不在 `protect` 中的路径；不在任何列表中的文件一律不碰。
- 输出同样是 `ContentUpdatePlan`，加一个 `IsRepair` 标记。

### 测试（`Updates.Tests/Updates/`）

- **准备**：
  - 网关端用一个很小的进程内假网关：`HttpMessageHandler` stub，或者直接用 TASK-04 的网关加 `WebApplicationFactory`。stub 更轻，优先用 stub。
  - 版本文件用 TASK-02 的发布器在临时目录生成，或用 Contracts 的签名器直接签。
- **AC-032**：
  - 版本相同且 PVF 一致：结果为 `UpToDate`，并且没有读取其他文件。做法是让一个受管文件在测试中被独占锁住，或把它删掉，结果仍为 `UpToDate`。
  - 版本不同：下载集合与删除集合符合预期；`protect` 中的旧路径不进入删除集合。
  - 本地 `Script.pvf` 被改动、版本相同：结果为 `UpdateAvailable`，下载集合只含 `Script.pvf`，`PvfMismatch = true`。
  - 没有 `installed.json`：结果为 `NeedsRepair`。
- **路径防护**：以下每一种情况各写一个用例，都应返回 `InvalidManifest`，并且游戏目录无任何改动：`..`、绝对路径、`C:` 盘符、反斜杠、空段、命中 `protect`、重复路径（大小写不同）、`files:[null]`、`schema` 不是 1、非 loopback 的 http `objectBase`。
- **签名与信任根**：签名无效 → `InvalidManifest`；`UpdateTrust` 未配置 → `TrustNotConfigured`，且 stub 没有收到任何请求。
- **网关客户端**：
  - 状态一致性校验；
  - `no_version` 的处理；
  - 网络错误与超时被映射为对应错误码；
  - 登录、注册的请求形状与 v1 一致（核对 stub 收到的 JSON）。
- **修复规划**：删掉一个受管文件、改动一个受管文件、放入一个不受管的文件，规划结果恰好包含前两者，不包含第三者；取消时及时停止。
- **`InstallState`**：原子写入；文件损坏时视为缺失。

## Result

- **Outcome**：done

- **Changed**：
  - 共享规则（Contracts）：新增 `Launcher/Dfo.Launcher.Contracts/Manifests/ContentManifestRules.cs`，提供 `Validate`、`IsSafeRelativePath`、`IsSha256`、`IsAllowedObjectBase`、`IsLoopback`。
  - 网关：
    - `Launcher/Dfo.Launcher.Gateway/Releases/ManifestRules.cs`：`ValidateContent` 改为调用 `ContentManifestRules.Validate`，再经原有的 `Collapse` 截断；`IsSha256` 转调共享实现；删掉已无调用者的 `IsSafeRelativePath`。启动器配置的 `ValidateLauncher` 不变。
    - `Launcher/Dfo.Launcher.Gateway.Tests/AdminVersionApiTests.cs`：在 `StructurallyInvalidSignedManifestsAreRejected` 的变异列表中补了 5 条新规则，测试数量不变（321）。
  - 新库 `Launcher/Dfo.Launcher.Updates/`（net10.0，引用 Contracts）：
    - `Dfo.Launcher.Updates.csproj`：构建时传入 `-p:LauncherSigningPublicKey=...`，就会生成 `[AssemblyMetadata("LauncherSigningPublicKey", ...)]`；不传则没有这一项。
    - `UpdateTrust.cs`：包含 `FromAssembly`、`FromBuild`、`FromPublicKey`、`NotConfigured`。
    - `Gateway/GatewayClient.cs`：包含 `IGatewayClient`、`GatewayClient`（及 `Create` 工厂）、`GatewayResult<T>`、`GatewayClientErrors`。
    - `Content/ManifestValidator.cs`：
      - `ManifestValidator`：`Validate`、`TryResolvePath`、`ResolvePath`。TASK-08 应用时做路径防护直接调用这里。
      - `ContentManifestVerifier`：先验签，再调用 `ManifestValidator`。
      - `VerifiedContentManifest`：构造函数为 internal，只能由校验器产生。
    - `Content/InstallState.cs`：`InstallState.Read` 和 `InstallState.Write`，以及 `InstalledContent` 类型。
    - `Content/ContentUpdateModels.cs`：`ContentCheckStatus`、`ContentCheckResult`（含 `AllowsGameStart`）、`ContentUpdatePlan`、`PlannedDownload`、`RepairScanProgress`。
    - `Content/ContentDiff.cs`（internal）：差异计算和本地 sha256。
    - `Content/ContentUpdateChecker.cs`、`Content/ContentRepairPlanner.cs`。
  - 测试：
    - `Launcher/Dfo.Launcher.Updates.Tests/Updates/`：`UpdateTestKit.cs`（假网关、测试游戏目录、进度记录）、`ContentUpdateCheckerTests.cs`、`PathGuardTests.cs`、`ContentRepairPlannerTests.cs`、`InstallStateTests.cs`、`UpdateTrustTests.cs`、`GatewayClientTests.cs`。
    - `Launcher/Dfo.Launcher.Updates.Tests/Contracts/ContentManifestRulesTests.cs`。
    - `Dfo.Launcher.Updates.Tests.csproj` 增加对 Updates 的引用。
  - `DNF-JP-86-Launcher.slnx`：加入 `Dfo.Launcher.Updates`。
  - `Directory.Packages.props` 未改。

- **Why**：
  - **共享规则与网关原规则的取舍**：全部取更严格的一方。网关因此比原来多拒绝以下几类版本文件：
    - `zsize = 0`：原来只拒绝负数，现在要求为空或大于 0，取启动器清单的规则。
    - 非 loopback 的 http `objectBase`，以及带用户信息的 `objectBase`：网关原先放行，现在拒绝。
    - 路径命中 `protect`：原来只在启动器清单里，现在放进共享规则。否则网关会接受一个启动器拒绝的版本，导致所有玩家都无法更新。
    - 路径含 Windows 非法文件名字符（`* ? " < > |`）：原规则只排除 `\`、`:` 和控制字符，现在与启动器清单的"不含非法文件名字符"合并。这里用的是固定字符表，而不是 `Path.GetInvalidFileNameChars`，因为后者随平台变化，网关在 Linux 上会放宽。
    - 原规则保留不变：`files` 不能为空、版本号必须合法。启动器清单里没有这两条，但它们更严格，而且后续差异计算需要版本号。
  - **自行追加的三条路径规则**（任务文件没有列出，属于本地选择，网关与启动器同样生效）：
    - 路径段不能以 `.` 或空格结尾；
    - 路径段不能是保留设备名（`CON`、`NUL`、`COM1` 等）；
    - 路径段不能是 `~` 后接数字的 8.3 短名形式。

    这三种写法在 Windows 上都会指向另一个文件，可以绕过 `protect` 和重复检查。例如 `Launcher.ini.` 实际写入的是 `Launcher.ini`，`DNFUPD~1/installed.json` 可能指向 `.dnfupdate`。代价是：真有这类文件名的客户端发布时会被网关拒绝。这在发布阶段就会暴露，不会影响到玩家。
  - **`installed.json` 的原子写入**：任务文件建议"目标已存在时用 `File.Replace`"，但同时说"以 Windows 上的原子性为准"。我选择一律使用 `File.Move(overwrite: true)`，理由是：
    - 在 Windows 上它是带 `REPLACE_EXISTING` 的 `MoveFileEx`，同卷时是一次改名；
    - `ReplaceFile` 内部分多步完成，失败时可能留下中间状态。

    写入流程：写临时文件 → `Flush(true)` → 改名。失败时删除临时文件，原文件不变（有测试覆盖）。
  - **`installed.json` 的读取**：只解析不验签。JSON 非法、缺字段、版本号不合法或 `files` 中有 null 时，视为缺失并返回 null。其他 IO 错误（例如文件被占用）照常抛出，不当作缺失，以免一次文件锁就把用户推进全量修复。
  - **旧列表的防护**：旧列表来自本地 `installed.json`，没有验签。其中不合法的路径、解析后落在游戏目录之外的路径，一律不进入删除集合。
  - **`Script.pvf` 读取失败的处理**：读不了时（被独占、无权限、路径是目录）按不一致处理，即加入下载集合并标记 `PvfMismatch`。宁可多下载一次，也不放行开始游戏。
    - PVF 跨版本变更时只列一次；
    - 版本不同且 PVF 也变了时，`PvfMismatch` 同样为 true，含义仍是"更新完成前不能开始游戏"。
  - **修复扫描**：本地文件大小与版本文件不同时直接判为不一致，不再读内容；被独占的文件同样算不一致。
  - **修复规划器的入参**：只接受 `VerifiedContentManifest`。这样"修复"在类型层面就要求信任根已配置、签名已通过，入口处还会再跑一次 `ManifestValidator` 兜底。
  - **网关客户端与 v1 的一处差异**：成功响应体无法解析时报 `invalid_response`，v1 报的是 `network_error`。其余行为与 v1 一致，包括提示文字、3xx 报 `redirect_not_allowed`、错误体解析不了报 `request_failed` 且不回显内容、调用者取消时抛出异常。
  - **`GatewayStatus` 一致性校验**：除任务列出的三条外，`ready` 还要求 `launch` 非空、`channel.host` 非空、端口在 1–65535 之间。状态值大小写敏感，`READY` 视为未知状态。
  - **默认操作超时取 10 秒**（v1 为 5 秒），原因是版本文件可能较大。

- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx` 连跑两次，全部通过，结果一致：
    - Dfo.Launcher.Tests：79，未变；
    - Dfo.Launcher.Gateway.Tests：321，未减少；
    - Dfo.Launcher.Updates.Tests：397，原 254，新增 143。
  - `dotnet msbuild -getItem:AssemblyMetadata`：传入 `-p:LauncherSigningPublicKey=TESTKEY` 时出现该元数据项，不传时为空。
  - 测试覆盖：
    - AC-032 四条：
      - 版本相同且 PVF 一致时为 `UpToDate`，测试中把一个受管文件独占锁住、删掉另一个，结果不变；
      - 版本不同时，下载集合与删除集合正确，`protect` 中的旧路径不被删除，`zsize` 计入下载字节数；
      - PVF 被改动或缺失时，只下载 `Script.pvf`；
      - 没有或损坏的 `installed.json` 返回 `NeedsRepair`。
    - 路径防护 14 种情况：`..`、内嵌 `..`、绝对路径、`C:/`、`C:x`、反斜杠、空段、命中 `protect`、命中 `protect` 目录、尾点、大小写不同的重复、`files:[null]`、`schema=2`、非 loopback 的 http。每种都返回 `InvalidManifest`，前后快照证明游戏目录无任何改动。另有用例确认 loopback 的 http 被接受。
    - 签名：换用另一把密钥签名、篡改已签字段，都返回 `invalid_signature`。信任根未配置时返回 `TrustNotConfigured`，假网关收到 0 个请求，目录无改动。
    - 网关客户端：
      - 状态一致性：4 种合法、11 种非法；
      - `no_version` 带 404；
      - 网络错误、超时，以及卡住的响应体触发操作超时；
      - 不跟随重定向；错误体不回显；
      - 登录、注册的请求体只有 `loginId` 和 `password`，与 v1 一致。
    - 修复：删掉一个受管文件、改动一个受管文件、放入一个不受管文件，规划结果恰好包含前两者；删除只来自旧列表并遵守 `protect`；进度最终为全部文件数与字节数；在第 3 个文件后取消，立即抛出，扫描文件数停在 3。
    - `InstallState`：原样写入、不验签读取、覆盖后不残留临时文件、目标被独占时写入失败且旧内容不变、7 种损坏内容都视为缺失。
    - `UpdateTrust`：用动态程序集带元数据验证"已配置"；元数据为空、只有空白、不是 base64、长度不对时都视为未配置。

- **Remaining**：
  - AC-032 中"版本相同且 PVF 一致时不取版本文件"一句做不到字面要求：网关的 `content` 接口直接返回整份签名文档，没有只返回版本号的接口。本单元按任务文件的步骤每次都取版本文件并验签；"只比版本号"体现在不读取本地游戏文件。如果要做到字面要求，需要网关新增接口，不在本单元范围。
  - 发布工具 `Dfo.ReleaseTool` 还没有调用 `ContentManifestRules.Validate`。真有违规文件名（例如 `~1` 形式）时，要到网关添加版本才会被拒。建议发布工具在签名前也调用一次，本单元边界外未改。
  - 下载、应用与编排在 TASK-08。TASK-08 应用时，对每个目标路径调用 `ManifestValidator.ResolvePath` 再做一次防护，最后用 `InstallState.Write` 提交。
  - 界面接线在 TASK-10：用 `IGatewayClient` 替换 v1 客户端，用 `ContentCheckResult` 和 `ContentUpdatePlan` 替换占位的 `UpdateSnapshot` 等类型。

### 快速评审

- 第 1 轮：approved，没有阻塞问题。评审核对了路径防护（含 Unicode 与 NTFS 实测），扫描了三份真实客户端，违规数均为 0；还核对了删除集合，以及信任根未配置时不发起任何请求。
- 提交前由主代理按评审建议返工：
  - 游戏目录位于盘符根（如 `D:\`）时，前缀比较会失败。已修复，并补了测试。
  - 共享规则新增 `IsLauncherReserved`：`.dnfupdate/`、`launcher/`、`DfoLauncher.exe` 永远不能出现在版本文件中，也不会被删除，不再依赖 `protect`。补了正反例测试。
  - 保留设备名补上 `COM¹²³`、`LPT¹²³`、`CONIN$`、`CONOUT$`。
- 返工后全量测试 79 + 321 + 409 通过。
- 后续单元的去向：
  - junction 与符号链接的处理策略，交给 TASK-08 决定。
  - `InstallState` 读取时的 IO 异常，交给 TASK-10 在接线时捕获。
  - 发布工具调用共享规则并自动跳过启动器保留路径，交给 e2e 单元。
- Remaining 中"AC-032 做不到字面要求"一条，已由 Spec 修订 A-1 解决。
