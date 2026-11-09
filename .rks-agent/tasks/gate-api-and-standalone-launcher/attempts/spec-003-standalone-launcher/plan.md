---
kind: rks-plan
spec:
  path: ./spec.md
mode: task-units
state: ready
---

# Implementation Plan：共享启动库与单机启动器

## Planning Choice

选 task-units，原因有三：
- 改动跨两个新项目和一个新测试项目，还要改联网版；
- 先抽库、再做单机核心、再做 Shell 和界面，后一步依赖前一步的接口，按单元提交便于恢复和逐个评审；
- 各单元都能单独构建、通过测试。

## Approach and Shared Decisions

### 新项目

| 项目 | TFM / SDK | 引用 |
|---|---|---|
| `Launcher/Dfo.Launcher.Launching` | `net10.0-windows`（继承 Directory.Build.props），普通类库 | Contracts |
| `Launcher/Dfo.Launcher.Launching.Tests` | 与现有测试项目同模板（xunit），不需要 WPF | 共享库 |
| `Launcher/Dfo.Launcher.Standalone` | `Microsoft.NET.Sdk.Razor`，TFM `net10.0-windows10.0.17763.0`，`UseWPF`，`AssemblyName=DfoLauncherLocal`，`RootNamespace=Dfo.Launcher.Standalone` | Contracts、共享库、包 `Microsoft.AspNetCore.Components.WebView.Wpf` |
| `Launcher/Dfo.Launcher.Standalone.Tests` | 复制 `Dfo.Launcher.Tests.csproj` 模板（bunit、xunit、`UseWPF`、`FrameworkReference Microsoft.AspNetCore.App`） | 单机版、Mocks（只在测试中用，作为 gate 对端） |

### 单机版内部结构

单机版的命名空间是 `Dfo.Launcher.Standalone.*`。代码从联网版复制后裁剪，不跨项目引用联网版。

- **`Hosting/StandaloneIdentity`**（静态类）
  - `MutexName(gameDirectory)`：前缀为 `Local\DfoLauncherLocal-`，哈希算法照抄联网版 `SingleInstance`。
  - `WebView2DataDirectory(localAppData)`：返回 `…\DfoLauncherLocal\WebView2`。
  - `PreferencesFileName = "Launcher.local.preferences.json"`。
  - `App` 只通过这个类取得以上三项。
- **`Hosting/SingleInstance`**：去掉 fromUpdate 的等待逻辑。
- **`Configuration/StandaloneConfiguration`**
  - 形式为 `sealed record (Uri BaseUrl, string Token)`，重写 `ToString` 与 `PrintMembers`，不输出 token。
  - `StandaloneConfigurationParser` 负责解析 ini，规则按 RQ-004。错误消息指出具体是哪个键，不带值。
  - `Launcher.ini.example` 复制到输出目录。
- **`Gate/GateClient`**
  - 接口为 `IGateClient`，提供 `GetStatusAsync`、`RegisterAsync`、`LoginAsync`。
  - `HttpClient` 使用 `SocketsHttpHandler`，设置 `UseProxy=false`、`AllowAutoRedirect=false`，超时 10 秒。
  - 结果类型 `GateResult<T>` 带分类 `GateOutcome`，可能取值为：Ok、TokenRejected、GateDisabled、NotReady、Unreachable、InvalidResponse、Failed（用于账号错误或其他错误），另带 `ApiError` 与 `HttpStatus`。
  - 状态码分类按 gate 约定第 3.3 节。
  - 骨架参照 `Dfo.Launcher.Updates/Gateway/GatewayClient.cs` 和网关的 `GameServerClient`，不引用它们。
  - `GateClientFactory.CreateHandler()` 单独公开，生产构造只走这条路径。
  - 代理与跳转测试（N-1、plan-challenges CH-2）：
    - 断言 `UseProxy == false`。
    - 用例显式设置 `HttpClient.DefaultProxy` 为一个记录请求的本地代理，断言它收不到请求。`DefaultProxy` 是进程级状态，这些用例放进 `[Collection]` 并禁止并行。
    - 3xx 用例使用真实的本地 Kestrel 测试服务端（`WebApplication` + 随机端口）作为对端，经 `CreateHandler()` 构造的客户端访问，断言不跟随跳转、结果为响应无效。500、非 JSON、挂起超时同样用这个测试服务端。
    - 超时时间可以注入，测试中设为 1 秒。
- **`Gate/GateConnection`**：沿用联网版 `GatewayConnection` 的"按 ini 切换"模式。判断是否需要切换时，用 `(BaseUrl, Token)` 整体比较：只改 Token 也要换用新客户端（plan-challenges CH-3），对应的 Shell 用例放在 TASK-03。
- **`Preferences/LauncherPreferencesStore`**：照抄联网版，文件名改用 `StandaloneIdentity.PreferencesFileName`。
- **`Shell/StandaloneShell`**
  - 从联网版 `LauncherShell` 复制后删掉更新、自更新、资讯、设置、修复相关的部分（清单见调研报告与 Spec RQ-009）。
  - `ServerState` 改为：Checking、Ready、TokenRejected、GateDisabled、NotReady、Unreachable、InvalidResponse、ConfigError。
  - 胶囊文字和提示按 RQ-006；Checking 沿用联网版的 `正在连接服务器…`（N-2）。
  - 游戏启动后固定请求关闭窗口。
  - 错误映射严格按 RQ-007。3xx、500、其他状态码，以及非 JSON 错误体，一律显示 `操作失败，请重试。`，即使服务端给了消息也不显示。不照抄联网版的 `Message ?? GenericFailure` 写法（spec-review N-4，plan-challenges CH-5）。
  - 依赖注入 `TimeProvider`，60 秒刷新。
- **界面**
  - `App.xaml(.cs)`、`MainWindow.xaml(.cs)`：从联网版复制后裁剪；Title 为 `DNF Launcher`，与联网版相同；去掉 `OpenFolder`。
  - 组件：`LauncherApp.razor`（只有 TopBar、AccountCard、Messages、ActionBar）、`TopBar.razor`（去掉导航）、`AccountCard.razor`、`Messages.razor`、`ActionBar.razor`（只有服务器状态、启动、运行中、启动错误与"开始游戏"，没有齿轮菜单）、`ShellComponent.cs`。
  - `wwwroot`：`index.html` 与图片复制过来，css 删除不用的选择器。
  - 进度区：标题用胶囊文字，详情用提示，带"重试"；就绪时不显示重试（N-2）。
- **`Hosting/StandaloneArguments`**：只解析 `--preview[=场景]`，不支持 `--game-dir`；游戏目录固定为 `AppContext.BaseDirectory`。
- **`Preview/`**：重写为最小实现，包括内存假 `IGateClient`、内存偏好存储、不取锁，场景为 ready、token、offline、config。预览的工厂方法不接收游戏目录参数，也不构造任何文件型存储，从结构上保证不读写真实文件。测试再断言预览构造前后，临时游戏目录的内容不变（plan-challenges CH-4）。
- **测试访问**：单机版 csproj 加 `InternalsVisibleTo Dfo.Launcher.Standalone.Tests`。

### 联网版的改动

只做两件事：删除 `Launching/GameLauncher.cs`；在 csproj 中加入对共享库的项目引用。`using Dfo.Launcher.Launching` 不变。`Dfo.Launcher.Tests` 中的 `GameLauncherTests` 迁到共享库测试项目，其余测试照常引用。

### 其他

- **.gitignore**：加入 `*.preferences.json` 与 `Launcher.local.preferences.json`。
- **解决方案**：加入 4 个新项目。

## Work and Dependencies

| 单元 | 交付 | 覆盖 | 依赖 |
|---|---|---|---|
| TASK-01 | 共享启动库与它的测试项目；联网版改为引用该库，删除原文件，迁移 `GameLauncherTests`；`slnx` 加入这两个项目 | RQ-001、AC-001 | — |
| TASK-02 | 单机版项目骨架，此时能构建，但 `App` 只是空壳；测试项目；两者都加入 `slnx`；`StandaloneArguments`；`StandaloneIdentity`、`SingleInstance`、`StandaloneConfiguration` 与解析器、`Launcher.ini.example`；`GateClient`、`GateConnection`、`LauncherPreferencesStore`；配置、客户端、标识、偏好的测试，含 N-1 的代理测法与 N-3 的补充用例；`.gitignore` | RQ-002～RQ-005、AC-002（标识部分）、AC-003、AC-004 | TASK-01 |
| TASK-03 | `StandaloneShell` 及测试：状态映射、账号流程、错误映射、记住账号、开始游戏、关窗请求、60 秒刷新、配置错误时零请求、界面文字属性中不含 token | RQ-006～RQ-008、AC-005 | TASK-02 |
| TASK-04 | 界面：`App`、`MainWindow`、组件、`wwwroot`、`Preview`；组件测试（DOM 排除清单、四个预览场景、预览不读写真实文件）；代码检查 `App` 只通过 `StandaloneIdentity` 取标识 | RQ-002、RQ-003、RQ-009、RQ-010、AC-002（App 部分）、AC-006 | TASK-03 |
| TASK-05 | 文档 `Document/StandaloneLauncher.md` 与 README（含 N-5：删除清单以旧版 deps.json 为准，并说明旧 ini 必须改写）。实际运行 AC-007：mock 服务端加 FakeGame；覆盖部署一次，token 写错一次；截图或 DOM 记录。实际运行的细节见下文"AC-007 的运行方式" | RQ-011、AC-007、AC-008 | TASK-04 |

拆分理由：
- TASK-01 可以独立证明联网版没有回归。
- TASK-02 把与界面无关、对安全最敏感的部分（配置、客户端）单独评审。
- TASK-03 的 Shell 是行为核心。
- TASK-04 是展示层。
- TASK-05 需要真实进程与环境。

### AC-007 的运行方式（plan-challenges CH-1）

- **假游戏的形态**：单机版自包含发布后，游戏目录根上会有 `hostfxr.dll`。框架依赖的 .NET 程序放在这个目录里会启动失败。真实的 `DNF.exe` 是原生程序，不受影响；但假游戏 `Dfo.Launcher.FakeGame` 是 .NET 程序，所以实测时用命令行参数把它发布成自包含单文件（`-r win-x64 --self-contained true -p:PublishSingleFile=true`），产物名就是 `DNF.exe`（项目 `AssemblyName` 为 DNF），不改 FakeGame 项目本身。
- **通过条件**：游戏目录中生成了 `fake-dnf-launch.json`，并且其中的参数符合 A21 格式，mId 和 ticket 来自本次登录。只看到单机版关窗不算通过。
- **结束假游戏**：写入 `fake-dnf.stop`，让它自己退出；然后核实它的 PID、创建时间、路径都已不在。
- **自有进程**：mock 服务端、单机版、假游戏三者都要记录 PID、创建时间与路径，只结束这三个。
- **文档补充**：自包含发布会在游戏目录放入 .NET 运行时文件，同目录中框架依赖的 .NET 程序会受影响。这一点写进文档的部署边界。

## Verification

- 每个单元都跑 `dotnet build DNF-JP-86-Launcher.slnx`，要求零警告，以及相关的测试项目。从 TASK-01 起每个单元都跑全量 `dotnet test`。
- 实际运行只启动、停止自己的进程（mock 服务端、单机版、假游戏），记录 PID、创建时间和路径；不触碰用户的 `Dfo.Server.Host` 与 msedge 进程。
- 最终验证在 `verification/` 中收集 AC-001～AC-008 的证据。

## Next Planning Boundary

下一个单元是 TASK-01。TASK-02 在 TASK-01 提交后细化，此后每个单元都在前一个单元提交后细化。
