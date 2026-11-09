---
kind: rks-review
review: drift-check
verdict: approved
disposition: aligned
target:
  repository: E:/Project/DNF/DNF-JP-86-Launcher
  branch: task/gate-api-and-standalone-launcher
  range: 2573275..7829c69
  commits: [d666ebf, a5bf5cd, f79c331, c6417c8, 7829c69]
governing:
  child_contract: ./TaskContract.md (revision 2)
  spec: ./spec.md
  plan: ./plan.md (mode: task-units)
  parent_contract: ../../TaskContract.md (revision 4)
  map: ../../multi-spec-map.md
---

# 漂移评审：spec-003 共享启动库与单机启动器

## 评审对象与方法

- **评审者**：独立评审，未参与本 Spec、Plan 或任何单元的实现。
- **评审范围**：启动器仓 `2573275..7829c69` 的累积改动（5 个提交，78 个文件），对照子契约 revision 2、`spec.md`、`plan.md`、父契约 revision 4 中用户原话，以及根 map。`TASK-01.md`～`TASK-05.md` 只用来核对控制者的裁定和偏离被接受的情况。
- **采用的准则**：reviewing-work 的 Drift 准则。本评审判断的是累积结果是否仍在已批准的边界和路线内，不代替最终评审，也不代替完成验证。
- **独立复核**：
  - `git diff --stat`/`-M`：
    - 联网版只改了两处：`Dfo.Launcher.csproj` 加了一行对共享库的项目引用，`Launching/GameLauncher.cs` 原样移走（相似度 100%）。
    - `Dfo.Launcher.Tests` 只迁出了 `GameLauncherTests.cs`。
    - Gateway、Updates、Mocks、Contracts、`Tool/` 都没有改动。
  - `dotnet test DNF-JP-86-Launcher.slnx`（HEAD `7829c69`）：全部通过，共 1419 个。其中 Launching.Tests 13、Gateway.Tests 341、Updates.Tests 692、Standalone.Tests 223、Launcher.Tests 150；构建没有警告。
  - 阅读了以下文件：四个新 csproj；单机版的 `App.xaml.cs`、`AccountCard.razor`、`ActionBar.razor`、`Launcher.ini.example`；`Document/StandaloneLauncher.md` 全文；README 的 diff；`.gitignore`、`slnx` 的 diff；`evidence/task-05/` 中的运行记录与已脱敏文件。
  - 在单机版源码中检索 `pvf|version|update|Updates|Gateway|maintenance`：命中的只有 WebView2 运行时检查、Contracts 的命名空间 `Dfo.Launcher.Contracts.Gateway`，以及预览中假 status 的字段值。没有任何版本比较或更新逻辑。
  - `git ls-files` 中没有被新增忽略规则 `*.preferences.json` 误伤的已跟踪文件。
  - 对照了 `main` 分支旧版单机启动器 `LauncherViewModel.cs` 的功能，核对功能是否一致。

## 问题 1：累积结果是否仍朝着目标推进，有没有偏离用户裁定

结论：**仍在路线上，没有偏离用户裁定。**

| 用户裁定（父契约原话） | 累积结果 | 判断 |
|---|---|---|
| "直链 gate api" | `GateClient` 直接访问 `{BaseUrl}api/gate/v1/status`；register/login 使用 status 返回的 `login` 前缀。`UseProxy=false`，不跟随跳转。没有任何网关、CDN 路径 | 一致 |
| "只需要在ini配一个token" | `Launcher.ini` 的 `[Launcher]` 节只有 `BaseUrl` 与 `Token` 两个键；示例文件中 Token 一行是注释占位。实际运行中 token 在运行时生成，evidence 中检索不到 | 一致 |
| "不需要判断版本啥的。直接就是可用" | 单机版不引用 Updates；源码里没有版本比较、pvf 比对或更新流程。status 只做 `GameServerStatusValidator` 的结构校验，这是协议一致性校验，不是版本判断 | 一致 |
| "和之前版本的单机启动器应该是一致的" | 旧版有的功能都在：服务器状态、注册（确认密码、本地校验）、登录、记住账号和密码、同目录 `DNF.exe`、启动后关窗、`BaseUrl` 的 https 与 loopback 规则。差异只在子契约 Assumptions 已登记的几处（见下方"已登记的差异"） | 一致 |
| "写一份独立的项目……最开始就隔离开"；只共用 Contracts 与启动参数拼装 | 单机版 csproj 只引用 Contracts 与 `Dfo.Launcher.Launching`；`Launching` 只引用 Contracts。详见问题 4 | 一致 |

**已登记的差异**：以下几处与旧版不同，都是子契约 revision 2 的 Assumptions 或 Spec 的明确要求，经过了契约评审，不算漂移：

- **两步登录**：先在本地登录，点"开始游戏"时再联网登录。旧版是一步完成的"登录并启动"。子契约写明要在联调时请用户确认。
- **单实例**：这是新版启动器的行为，旧版没有。
- **偏好文件改名**：为与联网版隔离，单机版的偏好文件为 `Launcher.local.preferences.json`（RQ-003），所以旧版记住的账号不会被迁移。文档第 6 节已写明。

## 问题 2：范围蔓延、遗漏、单元之间的矛盾

**遗漏**：Spec 的 RQ-001～RQ-012 都有落点：

- TASK-01 覆盖 RQ-001；
- TASK-02 覆盖 RQ-002～RQ-005；
- TASK-03 覆盖 RQ-006～RQ-008；
- TASK-04 覆盖 RQ-009、RQ-010；
- TASK-05 覆盖 RQ-011 与 AC-007。

AC-008 在本评审中复核通过。父 map 中 SC-7、SC-8 仍是 `not_started`，这是因为封存时才回写，不算遗漏。

**范围蔓延**：没有实质的蔓延。各单元超出计划字面的地方都是对已批准目标的加固，不改变路线：

- TASK-02：`login` 前缀同源防护；register/login 按"状态码 + code"联合分类。
- TASK-04：`StandalonePreview.Create` 增加可选的 `window` 参数。
- TASK-05：删除清单增加了 156 个语言资源文件；运行脚本直接执行文档第 6 节的脚本原文。

**单元之间的矛盾**：没有。

- TASK-02 交接给 TASK-03 的约定都被遵守了：配置只从 `IStandaloneConfigurationSource` 进入；界面按 Outcome 显示 Spec 规定的文案。
- TASK-03 交接给 TASK-04 的约定也已落实：已登录卡片显示 `AccountError`；进度区展示 `ServerLabel`/`ServerMessage`，并且启动错误优先。
- TASK-04 留给 TASK-05 的实际运行检查项，已在 `run.md` 的 R-1～R-10、T-1～T-3 中完成。

## 问题 3：控制者的裁定与控制者亲自做的修改

- **TASK-04 R-1："返回登录"在忙时禁用**
  - 现状：HEAD 中 `AccountCard.razor` 为 `disabled="@Shell.IsAccountBusy"`，与联网版写法一致。
  - 与 N-3 的关系：N-3 场景是"注册被服务端拒绝之后"，那时 `IsAccountBusy` 已经是 false，按钮可以点。对应的组件用例在本次全量测试中通过（Standalone.Tests 223 个）。
  - 与 Plan 的关系：Plan 第 8 步字面写的是"始终可以点"，修正后与这句字面不同。但这句话的来源 N-3 要解决的是"拒绝后无法返回"，这一点已经解决。修正还消除了"请求进行中点击无反应"的问题，用户实际看到的效果更好。
  - **判定为不漂移。**
  - 记录上的瑕疵：TASK-04 Result 正文仍写着"去掉 `disabled`，始终可点"，与代码不符。Controller Disposition 记录了这次修正，所以仍可追溯。
- **TASK-05 N-1：文档第 9 节的措辞**
  - 现状：HEAD 中写的是"出错或未就绪时带'重试'，正在连接时不带"。
  - 核对：与 `ActionBar.Describe()` 一致。Ready 和 Checking 不带重试，NotReady 带重试但不标红，其余非就绪状态带重试并标红。
  - **判定为不漂移。**
- **各单元被接受的偏离**：逐条复核了 TASK-02 的 F-1～F-6、TASK-03 的 7 条偏离与 N-1～N-3、TASK-04 的 8 条偏离与 R-1、R-2、TASK-05 的偏离与 N-1～N-3。
  - 所有偏离都在 Spec 允许的范围内，而且都朝更严或与联网版一致的方向走，没有放宽安全规则，也没有加入用户没要求的功能。
  - 接受这些偏离的裁定，没有一条与用户的四项裁定冲突。
- **控制者修改未经独立复审**：两处控制者修改都没有再经独立复审。本评审已就这两处做了核对和全量测试，修改很小，没有发现问题。

## 问题 4：两个启动器是否真正隔离，联网版有没有被意外改动

- **引用图**：
  - `Dfo.Launcher.Standalone` 只引用 Contracts 和 Launching；
  - `Dfo.Launcher.Launching` 只引用 Contracts；
  - `Dfo.Launcher.Standalone.Tests` 额外引用了 Mocks，只作为测试对端，Plan 允许这样做。
  - TASK-04 记录的发布产物中，`deps.json` 里的 `Dfo*` 条目只有 Contracts、Launching 和单机版自己。
- **标识**：两个启动器的标识全部不同：

  | 标识 | 单机版 | 联网版 |
  |---|---|---|
  | exe 名 | `DfoLauncherLocal` | 联网版 exe |
  | 互斥体前缀 | `Local\DfoLauncherLocal-` | `Local\DfoLauncher-` |
  | WebView2 用户数据目录 | `%LOCALAPPDATA%\DfoLauncherLocal\WebView2` | `%LOCALAPPDATA%\DfoLauncher\WebView2` |
  | 偏好文件 | `Launcher.local.preferences.json` | `Launcher.preferences.json` |

  - 互斥体前缀之后紧跟 `-` 与哈希，两者不会互相串号。
  - `ActivateOtherInstance` 按本进程名查找已有窗口，不会激活联网版。
  - `App` 只通过 `StandaloneIdentity` 取得这些标识，`AppCompositionTests` 守护这一点。
- **部署边界**：
  - 两者都读 `Launcher.ini`，但内容不兼容。
  - 单机版是自包含发布，会把运行时文件放进游戏目录。
  - 文档第 3、7 节写明了这两点，并要求单机版与联网版不部署在同一目录。
- **联网版**：
  - 改动只有项目引用和共享库的原样迁移，命名空间仍是 `Dfo.Launcher.Launching`。
  - 联网版的 150 个测试、网关的 341 个测试、Updates 的 692 个测试都通过。
  - 仓库里没有写死的发布文件清单。检索 `Dfo.Launcher.*.dll` 只命中新文档，所以联网版发布时多出的 `Dfo.Launcher.Launching.dll` 不会被任何清单拒绝。

## 问题 5：最早偏离点与纠正起点

没有发现漂移，因此没有偏离点，也不需要纠正起点。

## 非阻断事项（交给控制者在 spec-result 或最终验证中延续）

1. **两步登录流程待用户确认**：子契约 Assumptions 要求在联调时请用户确认，应当写进 spec-result 和最终交接，以免丢失。
2. **残余风险：服务端在错误消息中回显 token**：来自 TASK-03 N-1，控制者已裁定写入 spec-result。另外，TASK-05 N-2 记录 ticket 只核对了格式，这一项也应写入。
3. **旧版记住的账号不会被迁移**：升级后用户需要重新输入账号密码。这是 RQ-003 隔离要求的直接后果，文档已写明。建议在联调时向用户提一句，作为与旧版"一致"的已知差异。
4. **最终验证需注明代理测法**：最终验证对照 AC-004 时，应注明代理测试用的是 `HttpClient.DefaultProxy`，而不是设置 `HTTP_PROXY`（TASK-02 F-3）。
5. **TASK-04 Result 正文与代码不符**：正文中关于"返回登录"的描述已被控制者修正取代，最终证据引用时以 Controller Disposition 为准。

```yaml
kind: rks-review
verdict: approved
disposition: aligned
```
