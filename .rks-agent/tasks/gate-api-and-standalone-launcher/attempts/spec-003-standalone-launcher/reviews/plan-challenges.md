---
kind: rks-adversarial-challenges
target: ../plan.md
target_revision: 第 1 版（mode task-units，state ready；未提交，sha256 039839b2…a7cf8d7b3，mtime 2026-11-09 13:41；启动器仓 task/gate-api-and-standalone-launcher @32e6865）
challenger: 独立挑战者 subagent（Opus 5.5），未参与 Spec 与 Plan 写作
---

# Plan 对抗挑战集：spec-003 共享启动库与单机启动器（Plan 第 1 版）

## 范围与依据

- **目标**：`attempts/spec-003-standalone-launcher/plan.md` 第 1 版。
- **治理依据**：
  - 同目录 `spec.md`（已批准，绑定 TaskContract revision 2）；
  - `reviews/spec-review.md`，其中非阻断意见 N-1～N-5 应在 Plan 中落实；
  - `TaskContract.md`（revision 2）。
- **对照的实际代码**（分支 `task/gate-api-and-standalone-launcher`）：
  - 联网版 `Launcher/Dfo.Launcher`（`App.xaml.cs`、`MainWindow.xaml.cs`、`Hosting/`、`Gateway/GatewayConnection.cs`、`Shell/LauncherShell.cs`、`Components/`、`Preview/`、`Launching/GameLauncher.cs`、csproj）与 `Dfo.Launcher.Tests`；
  - `Dfo.Launcher.Contracts`、`Dfo.Launcher.Updates/Gateway/GatewayClient.cs`（及 `Updates.Tests/Updates/GatewayClientTests.cs`）、网关 `Servers/GameServerClient.cs`；
  - `Dfo.Launcher.Mocks`（`MockGameServer`、`MockCli`）、`Dfo.Launcher.FakeGame`；
  - `Launcher/Directory.Build.props`、`Directory.Packages.props`、`DNF-JP-86-Launcher.slnx`、`.gitignore`、`global.json`；
  - `Tool/e2e/launcher_cdp.py`、`lib/E2eApi.ps1`（`Start-E2eLauncher`）、`Start-LocalEnvironment.ps1`；
  - 旧版单机 `git show main:Launcher/Dfo.Launcher/...`。
- **攻击方向**：单元提交后的构建与测试、共享库抽取的回归、单机版独立性、token 与代理、测试与实际运行的可行性、RQ/AC 与 N-1～N-5 的落点。

### 已检查、未形成挑战的方向

- **TASK-01 能否构建**：`GameLauncher.cs` 中 9 个类型只依赖 Contracts 和 BCL；`GameLauncherTests` 的辅助类型（`FixedTimeProvider`、`RecordingProcessStarter`、`ThrowingProcessStarter`、`RecordingEventLog`）都是文件内 private，可以整体迁移；联网版测试中的 `FakeGameLauncher`、`RecordingEventLog`（`ShellTestDoubles.cs`）只实现公开接口，不需要 `InternalsVisibleTo`。普通类库开启 ImplicitUsings 后，文件里显式的 `using System.IO;` 与全局 using 重复。实测（scratchpad `usingprobe`，`net10.0-windows` + TreatWarningsAsErrors）零警告。TFM 方面，`net10.0-windows` 的共享库被 `net10.0-windows10.0.17763.0` 的联网版、单机版引用，兼容。
- **TASK-02 的"空壳 App"**：实测（scratchpad `shellprobe`）Razor SDK + `UseWPF` + WinExe + `AssemblyName=DfoLauncherLocal`，引用 `Microsoft.AspNetCore.Components.WebView.Wpf` 10.0.120，只放一个空 `App.xaml`/`App.xaml.cs`，在 TreatWarningsAsErrors 下零警告构建成功。
- **同名类型冲突**：单机版不引用联网版，`Dfo.Launcher.Standalone.*` 下复制出来的 `ServerState`、`LauncherApp`、`ShellComponent`、`JsonLauncherPreferencesStore` 等不会与联网版同时出现在一个编译单元。测试项目再引用 Mocks（Exe、`net10.0`）也有先例（`Updates.Tests`）。`index.html` 不引用按程序集名生成的样式包，改 AssemblyName 不影响样式。
- **N-1 方案能否区分实现对错**：实测（scratchpad `proxyprobe`）：先用默认代理发过一次请求，再把 `HttpClient.DefaultProxy` 设成本地记录监听。`UseProxy=true` 的 `SocketsHttpHandler` 发往 `127.0.0.1` 的请求，代理会收到 1 次；`UseProxy=false` 时收到 0 次。显式设置 `DefaultProxy` 的做法本身有效，剩下的问题见 CH-2。
- **CDP 能否驱动 Release 版 WebView2**：现有 e2e 用的就是 Release 发布的启动器，配合 `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port`，`launcher_cdp.py` 能驱动。`find_page` 只匹配 BlazorWebView 的页面地址 `https://0.0.0.[01]/`，与 exe 名无关。启动方式需要单机版自己的脚本（`Start-E2eLauncher` 写死了 `DfoLauncher.exe`），这属于 TASK-05 细化时的内容。
- **`.gitignore`**：`*.preferences.json` 不带斜杠，能匹配任意目录下的 `Launcher.preferences.json` 和 `Launcher.local.preferences.json`；`Launcher.ini` 已全局忽略。

---

## CH-1：AC-007 的游戏目录里，自包含的单机版会让框架依赖的假 `DNF.exe` 起不来，"假游戏记录到参数"无法达成，而且界面不会报错
- Risk: high-risk
- Failure and impact：
  - RQ-002 要求单机版自包含发布，AC-007 要求"用 mock 服务端与假 `DNF.exe` 组成游戏目录"。Plan 在 TASK-05 只写了"mock 服务端加 FakeGame"，没有说明两者如何在同一目录共存。
  - 自包含发布会在游戏目录根放 `hostfxr.dll`、`hostpolicy.dll`、`coreclr.dll`。`Dfo.Launcher.FakeGame` 是框架依赖的 `net10.0` 程序（输出 `DNF.exe`、`DNF.dll`、`DNF.runtimeconfig.json`）。apphost 会优先使用同目录的 `hostfxr.dll`，把游戏目录当作 .NET 安装位置，找不到 `shared/Microsoft.NETCore.App`，于是退出码 150，不写 `fake-dnf-launch.json`。这正是 Spec 挑战 CH-2 发现的机制，只是方向反过来。
  - 共享库 `GameLauncher` 只要 `Process.Start` 成功就返回成功，并不等待子进程。所以单机版照样显示启动成功并关闭窗口，界面上看不出任何异常。这个失败只会表现为"没有参数文件"，排查方向很容易偏到参数拼装或工作目录上。
  - 执行者最省事的绕法，是改用框架依赖的 Debug 构建来跑"开始游戏"这一段。这样 SC-7、AC-007 就不再验证 RQ-002 规定的实际部署形态；如果改 `Dfo.Launcher.FakeGame` 项目本身，又超出了 Scope In。这两种后果都应在 Plan 阶段就定下来，不应留到执行时临场处理。
- Evidence：
  - 实测（scratchpad `fdprobe2`）：一个 `AssemblyName=DNF` 的 `net10.0` 框架依赖控制台程序，单独运行时 exit 0，并记录了参数 `a|b`。在同目录放入本机 `C:\Program Files\dotnet\host\fxr\10.0.10\hostfxr.dll` 后报 "You must install or update .NET … .NET location: <app 目录> … No frameworks were found"，exit 150，参数文件没有生成。
  - `Launcher/Dfo.Launcher.FakeGame/Dfo.Launcher.FakeGame.csproj`：`OutputType Exe`、`TargetFramework net10.0`、`AssemblyName DNF`，没有 RID，也不是自包含。
  - `Launching/GameLauncher.cs`：`processStarter.Start(startInfo)` 之后立即 `return new(true, Exited: exited)`。
  - 现有 e2e（`Start-LocalEnvironment.ps1`）把联网版以 `--self-contained false` 发布，所以从来没有遇到过这个冲突，不能作为先例。
- Minimum correction：
  - 在 TASK-05（或它的单元计划）里写定假游戏的形态，要求它能与自包含运行时同目录运行。例如只用命令行参数把 FakeGame 发布成自包含单文件（`-r win-x64 --self-contained -p:PublishSingleFile=true`），输出到临时目录后再拷入，不改 FakeGame 项目。
  - 把"游戏目录中出现 `fake-dnf-launch.json`，并且参数与登录响应一致"写成这一步的通过条件。
  - 写明结束假游戏的方式：写入 `fake-dnf.stop`。它是单机版拉起的进程，不在 Plan 现有的"自己的进程"清单（mock 服务端、单机版）里，不处理就会残留，还会占着游戏目录，影响随后的覆盖部署步骤。

## CH-2：gate 客户端测试缺少对端，3xx、代理两项断言可能落在替身 handler 上而空转
- Risk: low-risk
- Failure and impact：
  - Plan 让单机版测试"引用 Mocks 作为 gate 对端"。但 `MockGameServerMode` 只有 Healthy、Unauthorized、Invalid、Down、RateLimited、NotReady、GateDisabled 这几种模式。AC-004、AC-005 要求的 3xx、500、其他状态码、非 JSON 错误体、超时，mock 都给不出。Mocks 又在本 Spec 的 Scope In 之外。
  - 执行者很可能照搬 `Updates.Tests/GatewayClientTests.RedirectIsNotFollowed` 的写法：用替身 `HttpMessageHandler` 直接返回 307。这种写法根本没有经过 `AllowAutoRedirect`，即使生产 handler 跟随跳转，测试也照样通过。N-1 的第二个用例也一样：如果客户端是用注入的 handler 构造的，而不是经过 `GateClientFactory.CreateHandler()` 的生产路径，"代理收不到请求"同样空转。
  - `HttpClient.DefaultProxy` 是进程级的静态属性。xunit 默认并行运行不同的测试类，测试期间其他用默认 handler 的请求（例如测试代码控制 mock 的 `HttpClient`）会被代理记下来，导致误报；也会被导到记录监听上而失败。
  - 超时固定为 10 秒。如果不能注入，超时用例每次要等 10 秒，或者干脆被省掉。
  - 这些都会在 TASK-02 细化时暴露出来，修起来也便宜，所以列为低风险。但 spec-review 已经点名 N-1 应在 Plan 评审时核对。
- Evidence：
  - `Dfo.Launcher.Mocks/MockGameServer.cs` 第 13–35 行，模式枚举。
  - `Dfo.Launcher.Updates.Tests/Updates/GatewayClientTests.cs` 第 162–177 行：`StubGatewayHandler` 返回 307，断言 `redirect_not_allowed`。
  - `Dfo.Launcher.Updates/Gateway/GatewayClient.cs` 第 97 行：生产 handler 只在 `Create` 中构造。
  - plan.md 中"`GateClientFactory.CreateHandler()` 单独公开，供测试断言……"一段，没有说明 `GateClient` 的生产构造是否使用它，也没有说明代理用例怎样构造客户端。
- Minimum correction：
  - TASK-02 的单元计划写明以下几点：
    - 3xx、500、非 JSON、挂起不响应这几种情况的对端，例如测试内的 Kestrel 或 `TcpListener`，并且这些用例要经过生产 handler；
    - 生产构造（如 `GateClient.Create`）必须使用 `CreateHandler()`，代理和跳转两个用例都经过这条路径；
    - 代理用例放进 `DisableParallelization` 的集合，结束后恢复 `DefaultProxy`；
    - 超时时间可以注入。

## CH-3：照抄 `GatewayConnection` 的"地址相同就不换"会让改过的 Token 在重试后不生效
- Risk: low-risk
- Failure and impact：
  - 联网版 `GatewayConnection.Configure` 在 `existing.BaseUrl == baseUrl` 时直接返回，Shell 的 `ReadConfiguration` 也只传 `BaseUrl`。Plan 要求单机版"照抄'按 ini 切换地址'模式，持有 `(BaseUrl, Token)`"，但没有写明切换的判定要同时比较 Token。
  - 如果照抄时只比较地址，用户把错误的 Token 改对以后点"重试"，客户端仍然带着旧 token，状态停在"token 错误"。这违反 RQ-004 的"重试会重新读取配置"。
  - AC-007 中"再把 token 改错，显示 token 错误"这一步：如果是在运行中改 ini 后点重试，会因为同样的原因仍然显示"服务器正常"，看起来像是 token 校验失效。
  - AC-005 的"重试会重新读取配置"只要求从配置错误恢复，覆盖不到"地址不变、只改 token"的情形。
- Evidence：
  - `Launcher/Dfo.Launcher/Gateway/GatewayConnection.cs` 第 45–49 行（`existing.BaseUrl == baseUrl` 时 return）；
  - `Shell/LauncherShell.cs` 第 737–756 行（`this.gateway.Configure(current.BaseUrl)`）；
  - plan.md 中"`Gate/GateConnection`：照抄联网版……持有 `(BaseUrl, Token)`"。
- Minimum correction：
  - Plan 写明 `GateConnection` 按 `(BaseUrl, Token)` 整体判断是否需要换客户端。
  - TASK-03 增加一个 Shell 用例：只改 Token，重试后请求携带的是新 token。

## CH-4：几处项目接线和组装细节没有落到任何单元，可能导致单元验证不覆盖新代码
- Risk: low-risk
- Failure and impact：
  - **解决方案**："Shared Decisions"写的是"加入 4 个新项目"，但只有 TASK-01 明确把两个项目加进 `slnx`；TASK-02 的交付清单没有加入单机版和单机版测试项目。Verification 规定每个单元都"跑 `dotnet build DNF-JP-86-Launcher.slnx` 和全量 `dotnet test`"。如果 TASK-02、TASK-03 没有把项目加进解决方案，这两个单元的"零警告、全部通过"就根本没有编译、运行新代码和新测试，单元评审依据的证据是空的。
  - **命令行解析**：联网版的 `LauncherArguments` 依赖 `Dfo.Launcher.Updates` 的 `LauncherSelfUpdater.FromUpdateArgument`，`PreviewOptions.Parse` 在 `PreviewServices.cs` 中。Plan 的单机版结构里没有参数解析，也没有决定是否保留 `--game-dir`。Spec 把游戏目录定为 `AppContext.BaseDirectory`，照抄就会多出一个 Spec 外的入口；如果漏掉，`--preview` 又会失效（RQ-010）。
  - **预览"不读"如何验证**：AC-006 要求预览运行时游戏目录中的 `Launcher.ini` 与偏好文件不被读写。NTFS 默认不可靠地更新访问时间，"不被读"无法靠文件时间戳证明，只能靠结构保证，例如预览工厂根本不接收游戏目录或文件路径。联网版的 `PreviewServices.Create(options, gameDirectory, window)` 是接收游戏目录的。Plan 只写了"预览不读写真实文件"，没有说明靠什么证明。
  - **其他**：单机版 csproj 一行没有列出 `InternalsVisibleTo Dfo.Launcher.Standalone.Tests`，而联网版复制过来的 `Components/Format.cs` 是 internal。AC-004 中"映射到 RQ-006 的状态与文字"这部分，文字其实在 TASK-03 的 Shell 里才有，表中却整条归给了 TASK-02。
- Evidence：
  - plan.md 的"其他"一节与 Work 表中 TASK-01、TASK-02 两行；`DNF-JP-86-Launcher.slnx`；
  - `Launcher/Dfo.Launcher/Hosting/LauncherArguments.cs` 第 3、29 行；`Preview/PreviewServices.cs` 第 24、53 行；`App.xaml.cs` 第 71 行；
  - 联网版 csproj 中的 `InternalsVisibleTo`。
- Minimum correction：
  - TASK-02 的交付写明把单机版和单机版测试项目加入 `slnx`。
  - Plan 补一行单机版的参数解析：只认 `--preview[=场景]`，并说明是否保留 `--game-dir`。
  - TASK-04 写明预览工厂不接收游戏目录或文件路径，作为"不读写"的结构性证明。

## CH-5：spec-review 的 N-4 没有落到任何单元，照抄联网版会与 Spec 的 500 规则相悖
- Risk: low-risk
- Failure and impact：
  - Plan 明确落实了 N-1、N-2、N-3、N-5，没有提到 N-4。N-4 指出 Spec RQ-007 的规定与新版有出入：
    - 500 带 JSON 消息时，Spec 规定显示 `操作失败，请重试。`，新版显示 `login.Message ?? GenericFailure`；
    - 400 `invalid_request` 不带 fieldErrors 时，按 Spec 落入兜底，显示通用文案。
  - Plan 让 Shell 从联网版 `LauncherShell` 复制后裁剪，又只写了"错误映射按 RQ-007"。复制来的 `ApplyAccountError` 很可能原样保留"有消息就显示服务端消息"的写法，与 Spec 不一致。
  - AC-005 只说"500"，如果用例用的是不带消息的 500，这种偏差就测不出来。
  - Spec 已经批准，以 Spec 为准即可，所以是低风险。但 Plan 应当明确作出取舍，不能沉默。
- Evidence：
  - `reviews/spec-review.md` 中的 N-4；
  - `Shell/LauncherShell.cs` 第 1130 行 `ApplyAccountError`，以及 `GenericFailure` 常量；
  - plan.md 中"错误映射按 RQ-007"，全文没有出现 N-4。
- Minimum correction：
  - Plan 写一句 N-4 的处理：按 Spec 执行，500 与不带 fieldErrors 的 400 一律显示通用文案。
  - TASK-03 的用例使用"500 带 JSON `message`"和"400 `invalid_request` 不带 fieldErrors"两种响应，断言显示的都是通用文案。
