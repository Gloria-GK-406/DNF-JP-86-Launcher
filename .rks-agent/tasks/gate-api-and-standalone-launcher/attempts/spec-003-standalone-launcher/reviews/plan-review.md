---
kind: rks-review
gate: plan-review
target: ../plan.md
target_revision: "第 2 版（mode task-units，state ready；针对挑战集修正后；未提交，sha256 7dead697…98d683ae5，mtime 2026-11-09 13:51；启动器仓 task/gate-api-and-standalone-launcher @32e6865）"
reviewer: 独立评审 subagent（Opus 5.5），未参与 Spec、Plan 与挑战集写作
criteria: reviewing-work / references/plan.md（task-units 高层 Plan）
verdict: approved
---

# Plan 评审：spec-003 共享启动库与单机启动器（第 2 版）

```yaml
kind: rks-review
verdict: approved
```

## 依据与核对范围

- **治理依据**：同目录 `spec.md`（已批准，绑定 TaskContract revision 2）、`reviews/spec-review.md`（N-1～N-5）、`TaskContract.md`（revision 2）。
- **挑战集**：`reviews/plan-challenges.md`，CH-1～CH-5，针对 Plan 第 1 版生成；本评审按第 2 版逐条复核。
- **评审层级**：高层 Plan（task-units）。只判总体路线、覆盖、拆分理由、共享决定、依赖、集成检查与下一个单元；Task 级实现细节不计为缺陷。
- **直接读过的代码与资料**：
  - `DNF-JP-86-Launcher.slnx`（现有 11 个项目）、`Launcher/Directory.Build.props`（`net10.0-windows`、TreatWarningsAsErrors）、`Directory.Packages.props`、`.gitignore`（只有 `Launcher.ini`、`preferences.json`）；
  - 联网版 `Dfo.Launcher.csproj`（引用 Updates，`InternalsVisibleTo Dfo.Launcher.Tests`）、`Dfo.Launcher.Tests.csproj`、`Tests/Usings.cs`；
  - `Launching/GameLauncher.cs`：9 个类型全部 `public`，只依赖 `Contracts.Gateway` 与 BCL；联网版中 `App.xaml.cs`、`PreviewServices.cs`、`LauncherShell.cs`、`ShellTestDoubles.cs` 对它们的使用都走公开成员，迁库后不需要 `InternalsVisibleTo`；
  - `Hosting/LauncherArguments.cs`（依赖 `LauncherSelfUpdater.FromUpdateArgument` 与 `PreviewOptions`）、`Shell/LauncherShell.cs` 的 using 列表（Settings、Updates、SelfUpdate）；
  - `Dfo.Launcher.Contracts`（`net10.0`）`GameServerRoutes.Status/RegisterPath/LoginPath`；
  - `Dfo.Launcher.Mocks`（`net10.0` Exe，带 FakeGame 构建顺序引用；`MockCli` 的 token 可经环境变量 `DFO_MOCK_SERVER_TOKEN` 注入，Bearer 严格比较）；`Dfo.Launcher.Updates.Tests` 引用 Mocks 的先例；
  - `Dfo.Launcher.FakeGame`（`net10.0`、`AssemblyName DNF`，在工作目录写 `fake-dnf-launch.json`、轮询 `fake-dnf.stop`）；
  - `Document/GameServer-Interface.md` 第 3.3、4 节（login 的 401 同时有 `unauthorized` 与 `invalid_credentials` 两个 code）。
- **本评审的实测**（scratchpad `fgprobe`）：把 FakeGame 源码按 Plan 写法 `dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=true` 发布，输出只有 `DNF.exe`（+pdb）；另把一个自包含控制台程序发布进"游戏目录"（含 `hostfxr.dll`、`hostpolicy.dll`、`coreclr.dll`、`System.Private.CoreLib.dll`），再把单文件 `DNF.exe` 拷入并以该目录为工作目录运行：正确写出 `fake-dnf-launch.json`（参数 `a?b` 原样记录），写入 `fake-dnf.stop` 后进程以 exit 0 退出、stop 文件被删。CH-1 的修正方案在真实形态下可行。
- 另读了挑战者的 `proxyprobe`：用 `new WebProxy(本地监听)` 设为 `HttpClient.DefaultProxy` 后，`UseProxy=true` 发往 `127.0.0.1` 的请求会经过代理（.NET 的 `WebProxy` 默认不对回环旁路），`UseProxy=false` 则不经过。N-1 选定的测法能区分实现对错。

## 结论摘要

第 2 版 Plan 覆盖了 Spec 全部 RQ 与 AC，五个单元构成一条线性依赖链，每一步都能独立构建并跑全量测试；共享决定（项目、TFM、引用、标识类型、gate 客户端的 handler 路径与结果分类、配置对象、预览的结构隔离）足以让后续单元互不返工；安全路径（token 不泄露、不走代理）都落到了具体单元和具体测法上。五条挑战的修正都直接针对失败路径，且没有扩大范围。没有阻断性发现。

## 覆盖核对

| Spec | 落点 | 判定 |
|---|---|---|
| RQ-001 / AC-001 | TASK-01 | 覆盖。类型均为 public，迁库后联网版与 `ShellTestDoubles` 只用公开成员；`GameLauncherTests` 辅助类型在文件内，可整体迁移。 |
| RQ-002 | TASK-02（项目、引用、AssemblyName）、TASK-04（App）、TASK-05（自包含发布、实际运行） | 覆盖。 |
| RQ-003 / AC-002 | TASK-02（`StandaloneIdentity`、`SingleInstance`、`.gitignore`、标识测试）、TASK-04（App 只经标识类型取值的代码检查） | 覆盖。 |
| RQ-004 / AC-003 | TASK-02（配置与解析器、`PrintMembers`/`ToString`、`Launcher.ini.example`、N-3 补充用例） | 覆盖。 |
| RQ-005 / AC-004 | TASK-02（`GateClient`、`CreateHandler`、代理与跳转测法、可注入超时）；界面文字属性无 token 在 TASK-03 | 覆盖。AC-004 中"映射到 RQ-006 文字"的部分实际由 TASK-03 的状态映射承接，覆盖列只写了 TASK-02，属记录粒度问题，不影响交付。 |
| RQ-006 | TASK-03（状态与文字、60 秒刷新、保存 launch/login/registration）、TASK-04（进度区，就绪不带重试，标题用胶囊文字） | 覆盖，N-2 三点都已写定。 |
| RQ-007 / RQ-008 / AC-005 | TASK-03（错误映射按 RQ-007 且显式拒绝 `Message ?? GenericFailure`、记住账号、开始游戏、关窗请求、只改 Token 的重试用例）；TASK-04（表单与窗口关闭接线） | 覆盖。 |
| RQ-009 / RQ-010 / AC-006 | TASK-04（裁剪后的组件、DOM 排除清单、四个预览场景、预览工厂不接收游戏目录 + 目录内容前后不变）；`StandaloneArguments` 在 TASK-02 | 覆盖。 |
| RQ-011 | TASK-05（文档、README、N-5 删除清单以旧 deps.json 为准、旧 ini 须改写、自包含运行时影响同目录框架依赖程序） | 覆盖。 |
| RQ-012 / AC-008 | 每个单元 `dotnet build` 零警告 + 全量 `dotnet test`；最终在 `verification/` 汇总 | 覆盖。 |
| AC-007 | TASK-05 与"AC-007 的运行方式" | 覆盖，见 CH-1。 |

spec-review 的 N-1～N-5 均有明确落点（N-1、N-3 在 TASK-02；N-2、N-4 在 Shell/界面决定与 TASK-03；N-5 在 TASK-05）。

## 拆分与依赖

- TASK-01 → 05 为线性依赖，后一单元只消费前一单元已提交的接口，拆分理由（回归隔离、安全敏感部分单独评审、行为核心、展示层、需真实环境的运行）成立。
- **每个提交能否构建、通过全部测试**：
  - TASK-01：`net10.0-windows` 类库引用 `net10.0` Contracts、被 `net10.0-windows10.0.17763.0` 的联网版引用，兼容；联网版测试经传递引用拿到共享库类型。
  - TASK-02：Razor SDK + `UseWPF` + 空壳 `App` 的零警告构建已由挑战者实测；两个单机项目在本单元就加入 `slnx`（CH-4 已修），所以 TASK-02、TASK-03 的"全量构建与测试"确实编译并运行了新代码。测试项目引用 `net10.0` Exe 的 Mocks 有 `Updates.Tests` 先例。
  - TASK-03、TASK-04：只在单机项目内增加代码与测试，不影响其他项目。
- 下一个单元 TASK-01 定得合理，"每个单元在前一单元提交后细化"与 task-units 模式一致。

## 共享决定与隔离

- 单机版只引用 Contracts、共享库和 WebView 包；测试项目才引用 Mocks。代码从联网版复制后裁剪，命名空间 `Dfo.Launcher.Standalone.*`，不与联网版类型同处一个编译单元。
- 四项隔离标识（exe 名、互斥体、WebView2 目录、偏好文件名）集中在 `StandaloneIdentity`，`App` 只经它取值并有代码检查；`SingleInstance` 按进程名激活，exe 改名后不会误激活联网版。
- `StandaloneArguments` 只认 `--preview`，不保留 `--game-dir`，与 Spec"游戏目录 = `AppContext.BaseDirectory`"一致，也切断了对 `Updates.SelfUpdate` 的依赖。
- `GateConnection` 以 `(BaseUrl, Token)` 整体判定是否换客户端，满足"重试会重新读取配置"。

## 安全路径

- **token 不泄露**：配置 record 重写 `ToString` 与 `PrintMembers`，解析错误只报键名（TASK-02）；客户端日志与异常无 token（TASK-02）；Shell 暴露给界面的全部文字属性无 token（TASK-03）。
- **不走代理、不跟随跳转**：`SocketsHttpHandler { UseProxy=false, AllowAutoRedirect=false }`，生产构造只经 `GateClientFactory.CreateHandler()`；测试既断言属性，又经同一条生产路径对真实本地 Kestrel 对端验证 3xx 不跟随、`DefaultProxy` 记录监听收不到请求，并用禁止并行的集合隔离进程级 `DefaultProxy`（TASK-02）。测法能区分实现对错（见上文 proxyprobe）。

## 测试与实际运行的可行性

- 单元测试：Kestrel `WebApplication` 随机端口 + 可注入超时（1 秒），bUnit 组件测试与 `FrameworkReference Microsoft.AspNetCore.App` 均沿用联网版测试模板，可行。
- 实际运行：mock 服务端支持经环境变量注入运行时生成的 token、严格比较 Bearer，并提供注册与登录；FakeGame 自包含单文件形态已由本评审实测可在自包含运行时目录中工作；通过条件要求真实的 `fake-dnf-launch.json` 且 mId、ticket 来自本次登录，不再以"窗口关闭"冒充通过；三个自有进程都记录身份并只结束自己的。CDP 驱动沿用 `launcher_cdp.py`（只按 BlazorWebView 页面地址匹配，与 exe 名无关）。

## 挑战逐条判定

| ID | 原风险 | 本评审判定 | 修正是否充分、适度 |
|---|---|---|---|
| CH-1 | high | **confirmed**，第 2 版已解决 | **充分、适度**。写定 FakeGame 以命令行参数发布为自包含单文件、不改项目本身；通过条件改为参数文件内容；用 `fake-dnf.stop` 结束并核实；假游戏纳入自有进程清单；文档补充自包含运行时对同目录框架依赖程序的影响。本评审实测该形态可行。小瑕疵（不阻断）："再改名为 `DNF.exe`"是多余步骤（`AssemblyName` 已是 `DNF`）；Verification 一节的自有进程只列了 mock 服务端与单机版，与"AC-007 的运行方式"列出的三者不一致，执行时以后者为准，细化 TASK-05 时顺手对齐。 |
| CH-2 | low | **confirmed**，第 2 版已解决 | **充分**。真实 Kestrel 对端、生产 handler 路径、禁止并行的集合、可注入超时四点全部写入。建议 TASK-02 细化时补两点（不阻断）：用例结束后恢复 `DefaultProxy`；代理用例带一个 `UseProxy=true` 的正对照，证明记录监听本身能收到请求。 |
| CH-3 | low | **confirmed**，第 2 版已解决 | **充分、适度**。`(BaseUrl, Token)` 整体比较，并在 TASK-03 加"只改 Token、重试后带新 token"的 Shell 用例。 |
| CH-4 | low | **confirmed**，第 2 版已解决 | **充分**。TASK-02 把两个单机项目加入 `slnx`；新增 `StandaloneArguments`（不支持 `--game-dir`）；预览工厂不接收游戏目录、不构造文件型存储，作为"不读"的结构性保证，另加目录内容前后不变的断言；补了 `InternalsVisibleTo`。AC-004 文字部分的归属见覆盖核对，不阻断。 |
| CH-5 | low | **confirmed**，第 2 版已解决 | **充分**。Plan 明确取 Spec：3xx、500、其他状态码与非 JSON 错误体一律显示通用文案，不照抄 `Message ?? GenericFailure`。建议 TASK-03 细化时按挑战集点名的两种响应写用例（500 带 JSON `message`；400 `invalid_request` 不带 fieldErrors），否则偏差可能测不出来。 |

## 非阻断意见（交给单元细化）

1. **login/register 的 401 按 `code` 区分**：Plan 写"状态码分类按 gate 约定第 3.3 节"，那是 status 接口的规则。登录的 401 同时可能是 `unauthorized`（token 错误）和 `invalid_credentials`（账号或密码错误），`GateOutcome` 的归类必须看 `ApiError.Code`，不能只看状态码。AC-005 的"`invalid_credentials` 与 `unauthorized` 给出不同提示"会兜住，但 TASK-02/03 细化时应写明分类放在哪一层。
2. **`StandaloneArguments` 与预览场景类型**：TASK-02 解析 `--preview[=场景]`，而 `Preview/` 在 TASK-04；场景的解析类型需在 TASK-02 就存在（或只解析为字符串）。属单元内细节。
3. **AC-007 的运行脚本放在哪里**：现有 `Start-E2eLauncher` 写死 `DfoLauncher.exe`。TASK-05 细化时决定是新增脚本还是只在 `evidence/` 留运行记录；Spec Scope 没有把 `Tool/e2e` 列入包含项，倾向于不改现有 e2e 脚本。

## 残留风险（不阻断）

- 自包含 RID 发布首次可能需要还原 WindowsDesktop 运行时包；本机已缓存 NETCore 运行时包，OneKey 中也有旧版自包含产物，预计可行，若失败属执行期环境问题。
- `dotnet publish -r win-x64` 直接对仓库内 FakeGame 项目执行时会改写其 `obj/project.assets.json`；随后的无 RID 构建会重新还原，通常无影响。若出现 NETSDK1047 一类问题，可把发布输出与中间目录放到临时位置，或在源码副本上发布（本评审即如此实测）。
