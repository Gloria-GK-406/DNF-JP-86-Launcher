---
kind: rks-adversarial-challenges
target: git diff 2573275..7829c69（启动器仓 task/gate-api-and-standalone-launcher）
target_revision: 7829c69（TASK-05 done）
challenger: 独立挑战者 subagent（Opus 5.5），未参与 Spec、Plan 与实现
---

# 交付对抗挑战集：spec-003 共享启动库与单机启动器（change-adversarial）

## 范围与依据

- **目标**：`git diff 2573275..7829c69` 的全部改动，包括：
  - `Launcher/Dfo.Launcher.Launching`（及测试）与联网版改为引用它；
  - `Launcher/Dfo.Launcher.Standalone`（配置、gate 客户端、Shell、组件、预览、App/MainWindow）与 `Dfo.Launcher.Standalone.Tests`；
  - `.gitignore`、`DNF-JP-86-Launcher.slnx`、`README.md`、`Document/StandaloneLauncher.md`；
  - `evidence/task-05/` 的实测记录与脚本。
- **治理依据**：同目录 `TaskContract.md`（revision 2）、`spec.md`、`plan.md`；`reviews/` 下已有的 spec/plan 挑战与评审，以及 `tasks/TASK-0x.md` 中已作出的裁定（例如 TASK-02 F-5：不带 fieldErrors 的 400 判为账号错误；TASK-03 N-1：服务端回显 token 的残余风险）。已解决或已裁定的问题不再重复。
- **对照**：旧版单机（`git show main:Launcher/Dfo.Launcher/...`）、联网版 `Launcher/Dfo.Launcher`、`Document/GameServer-Interface.md`、服务端 `DNF-JP-86-Server-gate/Document/GateApi.md` 及其 `GateAuthenticationMiddleware.cs`、`HttpApiApplicationExtensions.cs`；一键包 `DNFClient-OneKey/Server/Start-OneKey.ps1`。
- **本次执行的只读探针**：
  - `dotnet test DNF-JP-86-Launcher.slnx`（@7829c69）：Launching.Tests 13、Launcher.Tests 150、Gateway.Tests 341、Standalone.Tests 223、Updates.Tests 692，全部通过。
  - 在 scratchpad 的源码副本上执行文档第 2 节的自包含发布命令：产物 450 个文件，与 run.md 的 P-1 一致；产物根目录文件名与 `DNFClient`、`DNFClient-A21-debug`、`DNFClient-A21-upstream`、`DNFClient-A21-protocol` 的游戏文件无重名（除 `Launcher.ini.example`）。产物已删除。

### 已检查、未形成挑战的方向

- **token 与密码的出口**：
  - token 只进 `Authorization` 头。
  - `StandaloneConfiguration.ToString` 已打码；`LauncherConfigurationException` 只带键名；`GateResult.Message` 只取三条客户端常量。Shell 不显示异常文字，`NullLauncherEventLog` 不落盘。
  - `UseProxy=false`、`AllowAutoRedirect=false` 只经 `GateClientFactory.CreateHandler()` 构造。`Resolve` 拒绝离开 `BaseUrl` 主机与端口的 `login` 前缀。
  - 证据文件中的 token、密码与 ticket 已打码。
  - 结论：没有找到绕过代理规则或地址规则的口子。
- **对真实服务端的分类**：服务端 401/429/404/503 都写 `{code,message}` JSON（`ApiResponses.WriteErrorAsync`），register/login 只产生 400 `invalid_request`、401 `invalid_credentials`、409 `account_exists`、503、500 `internal_error`，与 `ClassifyCredentialsAsync` 的组合表一致。
- **开始游戏到关窗**：
  - `TryBeginAccountOperation` 防重入；成功后 `Run=Running`，`CanStart`、`CanSwitchAccount` 都为 false。
  - `Close` 经 `Dispatcher.BeginInvoke` 回到 UI 线程，`OnExit` 在同一线程释放互斥体。
  - 未发现会重复启动游戏或残留锁的竞态。
- **单实例**：互斥体按目录哈希、`Local\DfoLauncherLocal-` 前缀；测试在独立线程上取锁（避开互斥体可重入），能区分对错。
- **重读配置**：`GateConnection` 按 `(BaseUrl, Token)` 整体比较，只改 token 也换客户端，有真实对端的 Shell 用例。
- **联网版回归**：`GameLauncher.cs` 零行改动迁移，联网版只多一条项目引用；仓内没有硬编码依赖程序集清单的脚本或工具；全量测试通过。
- **自包含产物与游戏文件**：WPF 原生文件带 `_cor3` 后缀，与游戏的 `D3DCompiler_43.dll` 等不重名；旧版同样是自包含部署。
- **测试有效性抽查**：
  - 跳转用例的对端在 `/redirected` 返回合法 status，跟随跳转就会失败。
  - 代理用例带 `UseProxy=true` 正对照，并恢复 `DefaultProxy`。
  - `VisibleTexts` 以反射枚举 Shell 的全部公开文字属性，不会空转。
- **与旧版功能对照**：服务器状态、注册（确认密码）、登录、记住账号和密码、同目录 `DNF.exe`、启动后关窗都在。旧版偏好文件名不同、两步登录，都是 Spec 或 Contract 已登记的取舍。

---

## CH-1：文档第 6 节以一键包为示例，但没交代一键脚本对 `Dfo.Launcher.exe` 的硬依赖和服务端前提，删除不可撤销

- Risk: low-risk
- Failure and impact：
  - 服务端 `GateApi.md` 明说"一键启动包与旧版启动器不再能登录，需改用单机启动器并配置 token"。所以第 6 节最主要的读者，就是在一键包目录里覆盖旧版的人；文档也以"例如一键启动包里的那份"点名了这个场景。
  - 一键包的 `Server/Start-OneKey.ps1` 第 6、27–28 行把 `Dfo.Launcher.exe` 列为必需文件，缺失时报 `Required file is missing` 并退出；第 81–83 行按这个名字拉起启动器。按第 6 节删完旧文件后，`一键启动.bat` 直接失败，文档没有提醒。
  - 第 6 节的步骤里也没有"先确认服务端已启用 gate"：例如先用新版跑一次，看到 `服务器正常`。如果服务端还是旧版，新版只会显示 `服务端未启用 gate 接口或地址不对`。而旧版已被 `Remove-Item -Force` 永久删除，不进回收站，只能重新解压整包才能回退。
  - 实测 D-1～D-3 是在只有假 `DNF.exe` 与 `Launcher.ini` 的合成目录里做的，覆盖不到一键脚本这类同目录依赖。
  - 列为低风险的理由：服务端换成 gate 之后，旧版启动器本来就登录不了，一键脚本对 v1 bootstrap 的轮询（第 18 行）也会一起失效，删除本身几乎不损失功能；一键包的改造又属于 Scope Out。不过文档是本次交付物，修起来便宜，宜在封存前补上。
- Evidence：
  - `Document/StandaloneLauncher.md` 第 73、83–124 行；
  - `DNFClient-OneKey/Server/Start-OneKey.ps1` 第 6、18、27–28、81–83 行；
  - `evidence/task-05/deploy.json`（`oldLauncherSource` 只用来取旧版文件，游戏目录是合成的）。
- Minimum correction：
  - 第 6 节加两句：
    - 一键包的启动脚本按名字依赖并启动 `Dfo.Launcher.exe`，覆盖后要改用 `DfoLauncherLocal.exe` 启动（或者等一键包更新）；
    - 删除前先确认服务端已提供 gate 接口。
  - 可选：把脚本中的 `Remove-Item` 改为移入游戏目录下的备份子目录，确认新版可用后再删。

## CH-2：底部进度区的"重试"入口会消失，或点了没有效果

- Risk: low-risk
- Failure and impact：
  - **启动错误盖住服务器状态**：`ActionBar.Describe()` 只要 `LaunchError` 非空，就固定显示"启动失败 + 启动错误"，不带"重试"，也不显示服务器提示。`LaunchError` 只在手动重试、本地登录、切换账号、再次开始游戏时清除，60 秒的自动刷新不清它。
    - 典型路径：开始游戏时登录得到 500，或者缺少 `DNF.exe`，`LaunchError` 被设置；随后自动刷新发现 token 错误、不可达或未就绪。这时"开始游戏"已禁用，进度区仍是"启动失败"，没有"重试"按钮，token 错误的提示只剩在胶囊的悬停提示里。
    - 用户改好 `Launcher.ini` 后，只能等下一次自动刷新；恢复就绪后，"启动失败"仍然残留。
    - RQ-006 要求非就绪状态在进度区显示提示并带"重试"。这里以启动错误取代了它。
  - **手动重试被静默丢弃**：
    - `RefreshAsync` 用 `refreshing` 防重入。自动刷新进行中（不可达时最长 10 秒）点"重试"，会直接返回，界面没有任何变化。
    - 另一种情况：初始检查（经 `InitializeAsync` 直接调用 `CheckStatusAsync`，不占 `refreshing`）还没结束时点"重试"。这时会先把胶囊置为"正在连接"并换上新配置的客户端，但 `serverCheck` 被占，跳过检查，最后落地的是旧配置的结果。
  - 都不涉及泄露或错误启动，会在实际使用中表现为"按钮不见了、点了没反应"，所以列为低风险。联网版有同样的优先级写法，但单机版的服务器错误状态更多，更容易遇到。
- Evidence：
  - `Components/ActionBar.razor` 中的 `Describe()`（`LaunchError` 分支先返回，`Retry` 为 null）；
  - `Shell/StandaloneShell.cs` 第 477–509 行（`RefreshAsync` 只在 `manual` 时清 `LaunchError`；`refreshing` 防重入）；第 530–553 行（`serverCheck` 防重入）；第 180–191 行（初始检查不经 `RefreshAsync`）。
  - 可复现探针：Shell 测试中先让 `LoginAsync` 返回 500，使 `LaunchError = GenericFailure`；再让 status 返回 401，推进 `ManualTimeProvider` 60 秒。断言此时 `LaunchError` 仍非空，且 `Server == TokenRejected`；再渲染 `ActionBar`，`.sub button` 为空。
- Minimum correction（任选，或都做）：
  - 自动刷新得到非就绪结果时清除 `LaunchError`，或者让 `Describe()` 在 `Server` 非就绪时优先显示服务器状态与"重试"；
  - 手动重试遇到在途检查时，不要静默丢弃，例如等在途检查结束后再检查一次。
  - 补一条对应的 Shell 或组件用例。

## CH-3：WebView2 数据目录隔离没有运行时证据，实测靠环境变量覆盖了它；Release 关掉的只是窗口内的 DevTools

- Risk: low-risk
- Failure and impact：
  - 实测脚本给单机版设置了 `WEBVIEW2_USER_DATA_FOLDER`。按 WebView2 的约定，这个环境变量优先于程序传入的 `UserDataFolder`。R-2（"用户数据在临时目录"）和 C-3（"没有写入真实的 `%LOCALAPPDATA%\DfoLauncherLocal`"）证明的正是覆盖生效了，没有运行过 `StandaloneIdentity.WebView2DataDirectory` 经 `MainWindow` 的 `BlazorWebViewInitializing` 生效的生产路径。
  - 单元侧，AC-002 的"App 使用标识类型"只靠 `AppCompositionTests` 对 `App.xaml.cs` 做源码文本匹配。`MainWindow` 构造函数里对 `webViewDataFolder` 的使用没有任何测试。假如那一行被改坏（例如事件挂错、参数被忽略），WebView2 会退回默认目录（exe 同目录的 `DfoLauncherLocal.exe.WebView2`），全部测试和实测仍然通过。
  - 同一实测也说明，`WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port` 在 Release 下照样能开出 CDP 端口。`AreDevToolsEnabled=false` 只关掉窗口内的 F12 与右键检查。登录后密码只在 .NET 内存中，DOM 里没有 token，所以这条不构成泄露路径；但文档和评审不宜把"Release 关闭 DevTools"表述为"无法远程调试"。
  - 隔离结论本身大概率成立（代码正确），这里缺的是区分对错的证据，所以列为低风险。
- Evidence：
  - `evidence/task-05/Run-StandaloneAcceptance.ps1` 第 494–498 行（`WEBVIEW2_USER_DATA_FOLDER`、`WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`）、第 506 行（R-2）、第 625–628 行（C-3）；
  - `MainWindow.xaml.cs` 第 37 行；`App.xaml.cs` 中 `StandaloneIdentity.WebView2DataDirectory(...)`；
  - `Components/AppCompositionTests.cs`（只读 `App.xaml.cs`）。
- Minimum correction：
  - 二选一：
    - 补一次不设 `WEBVIEW2_USER_DATA_FOLDER` 的运行（可以只用 `--preview` 启动、立即关闭，再确认 `%LOCALAPPDATA%\DfoLauncherLocal\WebView2` 出现，且游戏目录中没有 `*.WebView2` 目录）；
    - 或者在 run.md 中如实注明 R-2、C-3 验证的是环境变量覆盖，生产路径由代码检查承担，并让 `AppCompositionTests` 同时检查 `MainWindow.xaml.cs` 的 `UserDataFolder` 赋值。

## CH-4：文档第 9 节的错误对照与实现不一致（400 不带 fieldErrors，以及启动错误）

- Risk: low-risk
- Failure and impact：
  - TASK-02 F-5 与 TASK-03 已经裁定：不带 fieldErrors 的 400 `invalid_request` 判为账号错误，显示服务端消息；登录时还会退回登录表单。服务端在请求体无法解析时就是这样返回的（"请求字段无效。"）。
  - 但面向部署者的 `Document/StandaloneLauncher.md` 第 9 节仍沿用 Spec RQ-007 的字面写法："`invalid_credentials`，或 400 带 `fieldErrors`"显示服务端消息，"其他……"显示 `操作失败，请重试。`。按文档，不带 fieldErrors 的 400 应显示通用文案，实际显示的是"请求字段无效。"。排查问题的人会据此误判。
  - 第 9 节也没写出两点：
    - 开始游戏时遇到 3xx、500 等，提示出现在进度区的"启动失败"下，而不是账号区；
    - 登录得到账号类错误时会退回登录表单。
  - 列为低风险：行为本身已经裁定，只是文档与 Spec 字面没有同步。
- Evidence：
  - `Document/StandaloneLauncher.md` 第 166–174 行；
  - `Gate/GateClient.cs` 中 `(400, "invalid_request") => GateOutcome.Failed`，不看 fieldErrors；
  - `Shell/StandaloneShell.cs` 第 385–396 行（登录失败的分支）、第 593–611 行（`ApplyAccountError`）；
  - `Gate/GateClientTests.cs` 第 146 行（不带 fieldErrors 的 400 断言为 `Failed`）；
  - `tasks/TASK-02.md` 第 260 行（F-5）、`tasks/TASK-03.md` 第 59、76 行。
- Minimum correction：
  - 把第 9 节的第一行改为"`invalid_credentials`、400 `invalid_request`（带或不带 fieldErrors）"；
  - 补一句：开始游戏时的通用失败显示在进度区；账号类错误会退回登录表单。
  - Spec 字面的偏离，在验证记录中引用 F-5 即可，不必改 Spec。
