# TASK-03 — 单机版 Shell（状态机）

## Task Unit Contract

- Revision: 1
- **交付内容**：单机版 `Shell/StandaloneShell` 及其测试，包括：
  - 服务器状态映射与刷新；
  - 账号流程（登录、注册、记住账号、切换账号）；
  - 错误映射；
  - 开始游戏（调用共享库），成功后请求关闭窗口；
  - 界面文字中不含 token。
- **对应条目**：Plan TASK-03 行；Spec RQ-006～RQ-008、AC-005，以及 AC-004 中"Shell 暴露给界面的文字不含 token"一项。
- **Owned boundary**：
  - `Launcher/Dfo.Launcher.Standalone/Shell/` 及该单元需要的接口文件，例如 `ILauncherWindow`；
  - `Launcher/Dfo.Launcher.Standalone.Tests/Shell/`；
  - 不改 TASK-02 已交付的类型的对外行为。如果确实需要扩展，要写进 Result。
- **Required checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx` 零警告；
  - `dotnet test DNF-JP-86-Launcher.slnx` 全部通过。
- **Dependencies**：TASK-02（已提交）。
- **Result review**：required。理由：Shell 是单机版的行为核心，错误映射、token 错误与账号错误的区分、关窗时机，都直接决定用户能看到的结果；TASK-04 的界面完全依赖它。

## Detailed Plan

工作目录：`E:\Project\DNF\DNF-JP-86-Launcher`。参照联网版 `Launcher/Dfo.Launcher/Shell/LauncherShell.cs`，先复制再裁剪，不引用联网版。可删除和需修改的范围见 Plan 的 Approach。

1. **依赖注入**。`StandaloneShell` 的构造参数为：
   - 配置来源：返回 `StandaloneConfiguration`，或抛出 `LauncherConfigurationException`；
   - `GateConnection`，或其接口；
   - `LauncherPreferencesStore`；
   - `IGameLauncher`，来自共享库；
   - `ILauncherWindow`，只保留 `Minimize`、`Restore`、`Close`；
   - `TimeProvider`；
   - `ILauncherEventLog`，来自共享库。

   不再需要 Settings、内容更新、自更新、资讯这几类依赖。

2. **`ServerState`** 取值为：`Checking`、`Ready`、`TokenRejected`、`GateDisabled`、`NotReady`、`Unreachable`、`InvalidResponse`、`ConfigError`。
   - 胶囊文字和提示按 Spec RQ-006。
   - `Checking` 的胶囊文字为 `正在连接服务器…`，没有提示。
   - `ServerMessage` 与 `ServerLabel` 公开给界面使用。

3. **初始化与刷新**
   - `InitializeAsync` 依次执行：读取配置，配置错误时直接进入 `ConfigError`，零请求；然后 `Configure` 连接；再取 status；最后恢复记住的账号。
   - 状态刷新沿用联网版的 60 秒定时，以及"进行中不重入"的保护。
   - `RetryAsync` 每次都重新读取配置。
   - 就绪时保存 `launch`、`login`、`registration`。`RegistrationEnabled` 随 `registration` 变化。

4. **账号流程**，沿用联网版的文案与行为：
   - `SignIn` 只做本地登录。
   - `SwitchAccountAsync`、`ShowRegister`、`ShowLogin`。
   - `RegisterAsync` 先在本地校验两次密码是否一致，一致后才调用 gate register。

5. **错误映射**按 RQ-007，以 TASK-02 的 `GateOutcome` 为输入：
   - `TokenRejected`：服务器状态改为 `TokenRejected`；账号区显示与 RQ-006 相同的 token 提示，不提示为账号或密码错误。
   - `GateDisabled`、`NotReady`、`Unreachable`：改为相应的服务器状态。
   - `Failed` 且带 `invalid_credentials`，或带 fieldErrors（400），或为 `account_exists`：显示服务端的消息；fieldErrors 进入 `FieldErrors`；服务器状态不变。
   - `InvalidResponse`（3xx、500、其他状态码、非 JSON 错误体）：显示 `操作失败，请重试。`；即使服务端带了消息也不显示；服务器状态不变。
   - 400 不带 fieldErrors：按 `invalid_request` 处理，显示服务端消息。注意与上一条区分。
   - 注册与登录使用同一套映射。

6. **开始游戏**
   - `CanStart` 的条件：服务器 `Ready`、已在本地登录、当前没有正在启动。
   - `StartGameAsync`：调用 gate login；成功后按需保存或清除偏好（勾选时保存，未勾选时清除，时机在网络登录成功时）；再调用 `gameLauncher.Launch(launch, loginResponse)`。
     - 启动成功：调用 `window.Close()`，不等待游戏退出。
     - 启动失败：显示共享库给出的消息，可以重试。
   - 删除联网版中的"启动前重查更新""游戏启动后设置""等待游戏退出"等逻辑。

7. **token 不进界面**：Shell 所有公开的字符串属性中都不含 token。测试用随机生成的 token 跑一遍各个状态，然后反射遍历这些属性逐一断言。

8. **测试**（`Dfo.Launcher.Standalone.Tests/Shell/`）
   - 写一组测试替身：假配置来源、假 gate 客户端（可按用例脚本返回各种 `GateOutcome`）、内存偏好存储、记录调用的假 `IGameLauncher`、记录 `Close` 的假窗口、可控时钟。
   - 每个用例都要有，覆盖 Spec AC-005 的全部条目：
     - 注册：两次密码不一致；注册成功后回到登录；`account_exists`；注册时遇到 token 错误、404、连接失败、500；
     - 登录：`invalid_credentials` 与 `unauthorized` 的区分，后者把服务器状态改为 `TokenRejected`；
     - 500 带 JSON 消息时仍显示通用文案；400 不带 fieldErrors 时显示服务端消息；
     - 记住账号的保存、恢复，以及取消勾选后清除；
     - 开始游戏成功后调用 `Close`；启动失败可以重试；
     - 未就绪时 `CanStart == false`；
     - 配置错误时零请求，重试会重新读取配置，修好配置后可以恢复；
     - 只改 Token 的重试会使用新 token（与 TASK-02 的 `GateConnection` 联动）；
     - 60 秒自动刷新；
     - 界面属性中不含 token。

9. **检查**：按 Required checks 执行，并在 Result 中记录测试数。

10. **TASK-02 快审的 F-1、F-4、F-6**
    - F-1：在 `Dfo.Launcher.Standalone.Tests/Gate/` 中补一个用例，断言 `GateClientFactory.Create` 的默认超时为 10 秒（可以通过 internal 属性读取）。为此，本单元的 Owned boundary 扩展到这个测试目录。
    - F-4：Shell 的配置来源只能接 `StandaloneConfigurationSource.Read`，或接一个返回同样结果的接口，不能自己构造 `StandaloneConfiguration`。
    - F-6：界面上的文案一律按 `GateOutcome` 映射成 Spec RQ-006、RQ-007 的文案，不直接显示 `GateResult.Message`。只有 `Unreachable` 例外，它的提示就是客户端连接错误的文字。

## Result

- **Outcome**：done（第 1 轮执行，基线 `a5bf5cd`，未提交）。
- **Changed**：
  - `Launcher/Dfo.Launcher.Standalone/Shell/ILauncherWindow.cs`：只有 `Minimize`、`Restore`、`Close`。
  - `Launcher/Dfo.Launcher.Standalone/Shell/StandaloneShell.cs`：
    - 枚举 `ServerState`（Checking、Ready、TokenRejected、GateDisabled、NotReady、Unreachable、InvalidResponse、ConfigError）、`AccountForm`、`GameRunState`（Idle、Starting、Running）。
    - 构造参数：`IStandaloneConfigurationSource`、`IGateConnection`、`ILauncherPreferencesStore`、`IGameLauncher`、`ILauncherWindow`、`ILauncherEventLog`、`TimeProvider?`。
    - 公开给界面：`Server`、`ServerLabel`、`ServerMessage`、`RegistrationEnabled`、`IsSignedIn`、`Form`、`LoginId`、`Remember`、`AccountNotice`、`AccountError`、`FieldErrors`、`IsAccountBusy`、`Run`、`LaunchError`、`CanSignIn`、`CanRegister`、`CanSwitchAccount`、`CanStart`；方法 `InitializeAsync`、`RetryAsync`、`SignIn`、`SwitchAccountAsync`、`ShowRegister`、`ShowLogin`、`RegisterAsync`、`StartGameAsync`、`MinimizeWindow`、`CloseWindow`、`Dispose`；事件 `Changed`。
    - 胶囊文字与提示按 RQ-006，提示为公开常量 `TokenRejectedPrompt`、`GateDisabledPrompt`、`NotReadyPrompt`、`InvalidResponsePrompt`，通用失败为 `GenericFailure`。
  - `Launcher/Dfo.Launcher.Standalone/Gate/GateClient.cs`：**扩展 TASK-02 类型**，只加了一个 `internal TimeSpan Timeout` 只读属性，供 F-1 用例读取；对外行为不变。
  - `Launcher/Dfo.Launcher.Standalone.Tests/Shell/`：
    - `ShellTestDoubles.cs`：`ShellHarness`（每个用例运行时随机生成 token）、`FakeConfigurationSource`（内存中的 ini 文本经 `StandaloneConfigurationParser.Parse` 解析，与真实来源同一条路径）、`FakeGate`（实现 `IGateConnection`，结果可按用例替换，可挂起 status/login，未配置时与真实连接一样抛异常）、内存偏好存储、记录调用的假 `IGameLauncher`、记录 `Close` 的假窗口、记录事件的日志、可控时钟（记录 dueTime 与 period）、反射取 Shell 全部公开文字的 `VisibleTexts`。
    - `StandaloneShellTests.cs`：替身上的状态机用例。
    - `StandaloneShellGateTests.cs`：Shell 接真实的 `StandaloneConfigurationSource`（临时游戏目录中的 `Launcher.ini`）、真实的 `GateConnection` 与 TASK-02 的 Kestrel `ScriptedServer`。
  - `Launcher/Dfo.Launcher.Standalone.Tests/Gate/GateClientFactoryTests.cs`（F-1）：`GateClientFactory.Create` 不给超时为 10 秒，给 1 秒为 1 秒。
- **Why**（实质性的局部选择）：
  - **错误提示放在哪里**：
    - 服务端拒绝（TokenRejected、GateDisabled、NotReady、Unreachable）时，注册和登录一样：改服务器状态（`ServerMessage` 为 RQ-006 提示），`AccountError` 也设为同一句提示（第 5 步"账号区显示 token 提示"，其余三种照同一规则），登录时保持已登录、`LaunchError` 为空，这样进度区显示服务器状态与"重试"，而不是被启动错误盖住。服务器回到 Ready 时，这类来自服务器的 `AccountError` 自动清掉。
    - 账号类错误（`Failed`）显示 `Error.Message`，带 fieldErrors 时按键序列出、`AccountError` 为空；登录遇到 `Failed` 时退回登录表单（与联网版相同）。
    - `InvalidResponse`（以及任何未识别的结果、意外异常）：注册时 `AccountError`、开始游戏时 `LaunchError` 为 `操作失败，请重试。`；即使结果带了 `Error` 或 `Message` 也不显示；服务器状态不变、登录不受影响。
    - status 的 `InvalidResponse` 提示为 `服务器响应无法识别`，不用 `GateClientMessages.InvalidResponse`（F-6）。`Unreachable` 只接受 `GateClientMessages.NetworkError`/`Timeout` 两句，别的文字一律换成 `NetworkError`，保证界面文字只来自已知常量。
    - TASK-04 注意：账号卡在已登录状态下也需要显示 `AccountError`（token 等提示会出现在那里）。
  - **初始化顺序**按第 3 步：读配置 → `Configure` → status → 恢复记住的账号 → 启动 60 秒定时。配置错误时也恢复记住的账号（本地数据，不发请求），只是不能开始游戏。
  - **手动重试**先回到 Checking 并清掉 `LaunchError`；自动刷新不闪 Checking。刷新与 status 检查各有"进行中不重入"保护，重试遇到进行中的刷新时立即返回。
  - **开始游戏**：不认识的 `launch` 在登录前就报 `GameLauncher.UnsupportedLaunchMessage`（不浪费票据，沿用联网版）；网络登录成功后先按勾选保存或清除偏好，再调共享库；启动成功后 `Run = Running`、`CanStart` 为 false，最后调用 `window.Close()`，不等待 `Exited`；启动失败显示共享库的 `Message`，可再次开始（会重新登录取新票据）。
  - **F-4**：Shell 只接 `IStandaloneConfigurationSource`，自身不构造 `StandaloneConfiguration`；测试替身同样经解析器产生配置。
  - **Shell 只提供 `MinimizeWindow`、`CloseWindow`**：接口保留 `Restore`（TASK-04 的单实例激活可能用到），Shell 本身不调用。
- **Checks**：
  - RED：Shell 先写成公开成员齐全、方法抛 `NotImplementedException` 的桩，`dotnet test Launcher/Dfo.Launcher.Standalone.Tests/Dfo.Launcher.Standalone.Tests.csproj --no-build`，退出码 1，"失败 63，通过 130，总计 193"。失败的 63 个正是全部新增 Shell 用例，原因都是桩抛出的异常；通过的 130 个是 TASK-02 原有 129 个加 F-1 用例。
  - **F-1 用例的 RED 偏离**：它在实现前就通过，因为 10 秒默认值在 TASK-02 已实现，属于"行为已存在"。替代证据是变异：把 `DefaultTimeout` 改成 11 秒，该用例失败（失败 1）。
  - GREEN：同一命令"失败 0，通过 193"，连续运行 3 次都稳定。中途修过一个用例：Windows 上连接被拒要重试约 2 秒，1 秒超时会被判为超时，"refused" 用例改用 5 秒超时，只有挂起用例用 1 秒。
  - 变异检查（每次检查后都从备份还原，`diff` 确认无差异）：
    - status 的无效响应改为显示客户端消息：失败 6；
    - 账号错误判定放宽为"有 `Error` 就显示服务端消息"（即 500 带 JSON 消息时照抄）：失败 1；
    - TokenRejected 不再改服务器状态（当作账号错误）：失败 10；
    - 启动成功后不关窗：失败 3；
    - 网络登录成功但未勾选时不清除偏好：失败 1；
    - 重试时不重新读配置：失败 4；
    - 定时器 dueTime 改为 0：失败 1（为此给可控时钟补记了 dueTime，此前只断言 period，这项变异抓不到）；
    - 去掉刷新与 status 的不重入保护：失败 1（为此把用例改为断言"重试立即返回"，此前该变异会让用例挂起）；
    - 去掉两次密码的本地比对：失败 1；
    - 服务器恢复后不清掉来自服务器的 `AccountError`：失败 5；
    - `CanStart` 不看服务器状态：失败 15。
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 个警告，0 个错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：全部通过，共 1389 个。其中 Launching.Tests 13、**Standalone.Tests 193**（新增 64：Shell 63、F-1 1）、Gateway.Tests 341、Launcher.Tests 150、Updates.Tests 692。
  - AC-005 覆盖对照：注册（两次密码不一致、成功后回到登录、`account_exists`、token 错误 401/429、404、连接失败、500、302、400 带或不带 fieldErrors）；登录（`invalid_credentials` 与 `unauthorized` 分开、503、404、连接失败、500 带 JSON 消息显示通用文案、302、400 带或不带 fieldErrors）；记住账号（保存、恢复为已登录卡片、只有账号时只预填、取消勾选后在登录成功时清除、失败时不写、切换账号忘掉密码）；开始游戏（传入 status 的 launch 与登录响应、成功后关窗、启动失败可重试、不支持的 launch、进行中不重入）；未就绪或未登录时 `CanStart == false`；配置错误时零请求，重试与定时刷新都会重读配置，修好后恢复；只改 token 的重试使用新 token（真实 `GateConnection`，对端按 Authorization 应答，断言两次请求头依次为旧、新 token）；60 秒自动刷新（dueTime 与 period 都是 60 秒、不闪 Checking）。
  - AC-004 承接项：
    - 真实客户端与对端下，200、200 内容不合法、401、429、404、503、302、500、418、连接被拒、超时各自映射到 RQ-006 的状态、胶囊文字与提示（11 个用例）；
    - "界面文字不含 token"：用运行时 token 走完配置错误、各 status、注册的 4 种失败与成功、登录的 3 种失败、启动失败、启动成功、不可达，每一步都反射遍历 Shell 全部公开的字符串与字符串列表属性（并断言 `ServerLabel`、`ServerMessage`、`LoginId`、`AccountNotice`、`AccountError`、`FieldErrors`、`LaunchError` 都在遍历范围内），同时检查事件日志，都不含 token。
  - 新文件全部 LF、无 BOM（`git ls-files --eol -o` 为 `w/lf`，逐个检查无 `\r`、无 `EF BB BF`）；`GateClient.cs` 的修改仍为 LF。仓库中没有新增 32 位以上的类 token 字面量（grep 只命中测试方法名）。
  - 引用未变：单机版 csproj 未改动，仍只引用 Contracts 与 `Dfo.Launcher.Launching`。
- **Remaining**（不阻断本单元）：
  - 账号类错误按 RQ-007 原样显示服务端消息。若服务端把 token 回显在错误消息里，界面会显示它；本单元假定服务端不回显 token（gate 约定也没有这样的字段），未做过滤。
  - TASK-04：已登录的账号卡要能显示 `AccountError`；进度区按 `ServerLabel`/`ServerMessage` 加"重试"展示，`LaunchError` 存在时显示启动错误。
  - F-3、F-2、F-5 按 TASK-02 的处置不变；F-4 的最终核对在组装（TASK-04）与最终评审时进行。

## Result Review

### Independent Quick Review — 第 1 轮

```yaml
kind: rks-review
verdict: approved
```

- **评审对象**：TASK-03 Contract Revision 1、第 1 轮执行 Result；改动为基线 `a5bf5cd` 之上未提交的工作区：`Launcher/Dfo.Launcher.Standalone/Shell/`（`ILauncherWindow.cs`、`StandaloneShell.cs`）、`Launcher/Dfo.Launcher.Standalone.Tests/Shell/` 三个文件、`Launcher/Dfo.Launcher.Standalone.Tests/Gate/GateClientFactoryTests.cs`、`Gate/GateClient.cs` 的 3 行 diff（只加 `internal TimeSpan Timeout`）。未跟踪的 TASK-04.md 不在范围内。
- **评审者**：独立评审，未参与本单元的计划或实现。
- **依据**：spec.md 中的 RQ-006～RQ-008、AC-004（Shell 文字部分）、AC-005；plan.md 中的 Shell 段与 TASK-03 行；TASK-02 快审 F-1、F-4、F-6；联网版 `Launcher/Dfo.Launcher/Shell/LauncherShell.cs`（只作对照）。
- **使用的评审标准**：reviewing-work 的 Task Unit 与 Code 标准，限于本单元的局部范围。
- **复核运行**：`dotnet test Launcher/Dfo.Launcher.Standalone.Tests`，结果为"失败 0，通过 193，总计 193"，与 Result 一致。全量构建和解决方案测试没有重跑，采信 Result 的记录。

#### 逐项核对

1. **映射与文案**：符合。
   - 胶囊文字（`ServerLabel`）和提示常量与 RQ-006 逐字一致。`Checking` 显示 `正在连接服务器…`，没有提示。
   - 错误按 RQ-007 映射：
     - `StateOf` 把 TokenRejected、GateDisabled、NotReady、Unreachable 映射为对应的服务器状态。
     - `ApplyAccountError` 只在 `Outcome == Failed` 时显示 `Error.Message`；其余结果（包括带 `Error` 的 500）一律显示 `GenericFailure`。
     - 状态码与 code 的组合由 TASK-02 的 `ClassifyCredentialsAsync` 判定：`(401, unauthorized)` 与 `(429, too_many_requests)` 归为 TokenRejected，`(401, invalid_credentials)` 归为 Failed，两者已在客户端层分开。Shell 侧也有用例覆盖：`Login_invalid_credentials_and_unauthorized_give_different_prompts`，以及 ServerRejections 理论用例中的 401、429 两行。
     - 500 带 JSON 消息时：注册由理论用例的 `"500 even with a server message"` 一行覆盖；登录由 `Login_failures_with_a_generic_cause_…` 覆盖。两者都显示通用文案。
     - 400 不带 fieldErrors 时显示服务端消息；带 fieldErrors 时按键序列出，`AccountError` 为空。这与联网版 `LauncherShell` 第 1133–1140 行一致。
     - 注册和登录共用 `ApplyServerRejection` 与 `ApplyAccountError`。登录遇到非 Failed 的无效响应时，文案放在 `LaunchError`，内容仍是同一句 `GenericFailure`。
2. **开始游戏**：符合 RQ-008。
   - `CanStart` 要求服务器 Ready、`serverInfo` 不为空、已在本地登录、`Run == Idle`、账号操作不忙。
   - 网络登录成功后，先按勾选保存偏好或写入 `LauncherPreferences.Empty`，再调用 `gameLauncher.Launch(server.Launch, ticket)`。用例用 `Assert.Same` 断言传入的登录响应是同一个对象。
   - 启动成功后，先在 `finally` 中结束账号操作，再调用 `window.Close()`，不等待 `Exited`。
   - 启动失败时显示共享库给出的 `Message`，回到 Idle，可以再次开始，并且会重新登录。
3. **配置与刷新**：符合。
   - 配置错误时不调用 `Configure`，也不发任何请求。用例断言 `Gate.Requests == 0`，并且 `FakeGate` 在未配置时会抛出异常。
   - 手动重试和定时刷新都会经 `RefreshAsync` 调用 `ReadConfiguration()` 重新读配置。只改 Token 的情况，用真实的 `GateConnection` 加 Kestrel 对端验证：两次请求的 Authorization 依次为旧 token、新 token。
   - 定时器的 dueTime 与 period 都是 60 秒。`refreshing` 与 `serverCheck` 两层"进行中不重入"保护和联网版相同。
   - 配置来源只经 `IStandaloneConfigurationSource` 进入；文件读取失败会被包装为 `LauncherConfigurationException`，F-4 满足。
4. **token 不进界面**：
   - `VisibleTexts` 用反射遍历全部 public 实例属性中的 `string` 和 `IEnumerable<string>`。`Assert.Superset` 断言遍历结果至少包含 7 个已知的文字属性，所以将来新增文字属性也会自动纳入检查。
   - 遍历覆盖了配置错误、各种 status、注册与登录的各类失败、启动失败与成功、不可达，同时检查了事件日志。
   - 关于 worker 提出的"服务端在错误消息中回显 token"风险，判定见 N-1：本单元不需要处理。
5. **7 条偏离**：都合理，没有违反 Spec。
   - F-1 没有真正的 RED：10 秒默认值在 TASK-02 已实现，属于行为已存在；改为 11 秒的变异能让用例失败，可以作为替代证据。
   - 提示放进 `AccountError`：Plan 第 5 步本来就要求账号区显示 token 提示，其余三种照同一规则处理；服务器恢复 Ready 后会自动清掉，有变异证据。
   - 重试清掉 `LaunchError`：Spec 没有规定，对用户的效果合理。
   - 不认识的 launch 在登录前就报错：文字和判定都直接来自共享库（`GameLaunchKinds.IsSupported`、`GameLauncher.UnsupportedLaunchMessage`），满足 RQ-008"沿用共享库给出的提示"，还避免浪费票据。
   - 配置错误时仍恢复记住的账号：只读本地文件，不发网络请求，不违反 RQ-004 的零请求要求；`CanStart` 仍为 false。
   - Unreachable 只显示两句已知文字：符合 RQ-006"客户端的连接错误文字"和 F-6，GateClient 实际也只会产生这两句。
   - 测试的调整（连接被拒用例用 5 秒超时、补记 dueTime、断言重试立即返回）：都是为了让测试稳定或增强检出能力，没有放宽断言。
6. **测试有效性与变异证据**：
   - 抽查了 Result 中的几项变异：
     - "有 `Error` 就显示服务端消息"应该只让注册理论用例的 500 带消息一行失败，因为登录路径的无效响应走的是 `LaunchError` 分支，与报告的"失败 1"一致；
     - "TokenRejected 不改服务器状态"会影响注册和登录两个 ServerRejections 理论用例的 token 行，以及区分用例，报告的"失败 10"量级合理；
     - "去掉 dueTime"和"去掉不重入"两项附带说明了用例为此做了加强，与现有测试代码对得上。
   - 判定变异证据可信。
7. **范围与隔离**：
   - 改动都在 Owned boundary 内。`GateClient` 只新增一个 internal 只读属性，Result 已经写明；对外行为不变。
   - 单机版 csproj 未改，仍只引用 Contracts 和 `Dfo.Launcher.Launching`。Shell 中没有引用联网版的任何东西。
   - 新文件为 LF、无 BOM。用 `od` 和 `git ls-files --eol` 核实为 `w/lf`。

#### 发现

没有阻断发现。

- **N-1（残余风险，低，不需要在本单元处理）服务端在错误消息中回显 token**：RQ-007 要求账号类错误"显示服务端给出的消息"，RQ-005 要求 token 不进界面文字。这两条只有在服务端出 bug、把 token 回显到 `invalid_credentials`、`invalid_request` 或 `account_exists` 的消息里时才会冲突。判定不需要处理，理由如下：
  - 对端是本项目自己的 gate，约定的消息是固定文字；
  - token 本来就以明文放在同一台机器的 `Launcher.ini` 里；
  - 能回显 token 的只有服务端自身，在 Shell 侧做过滤属于没有需求依据的防御。

  建议在最终评审或文档中把它列为残余风险，并以"gate 错误消息不回显请求头"作为服务端约定的前提。如果以后要做纵深防御，最小改动是在 `ApplyAccountError` 中把当前配置的 token 替换掉。
- **N-2（信息）记住的密码已失效时，下次启动仍显示为已登录**：网络登录返回 `invalid_credentials` 时，Shell 会退回登录表单，但不清除已保存的偏好。下次启动会再次恢复为已登录卡片，用户要再失败一次才能重新输入。这符合 RQ-007（只在网络登录成功时写入或清除），也与联网版一致，不是缺陷，只是记下供 TASK-05 实测或用户裁定时参考。
- **N-3（信息，交给 TASK-04）**：
  - 已登录的账号卡要能显示 `AccountError`，Result 的 Remaining 已经写明。
  - 注册时如果被服务端拒绝，`Form` 会停在 Register，而 `CanRegister` 为 false，`RegisterAsync` 会静默返回。界面需要让"返回登录"可以点，或者让注册按钮显示为禁用状态，否则用户会以为点了没反应。

本评审只覆盖 TASK-03 的局部结果，不代表整个变更已经通过，也不能代替完成验证。

## Controller Disposition

- 快审 approved。
- N-1（服务端回显 token）记为残余风险，写进 spec-result。
- N-3 并入 TASK-04 第 8 步。
