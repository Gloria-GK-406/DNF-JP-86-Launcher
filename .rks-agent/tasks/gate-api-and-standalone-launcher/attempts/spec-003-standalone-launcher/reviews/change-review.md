---
kind: rks-review
review: final-review
verdict: changes_required
remediation: bounded
remediation_target: >-
  Launcher/Dfo.Launcher.Standalone.Tests/Components/LauncherAppTests.cs 中
  Retry_clicked_during_an_automatic_refresh_checks_again_with_the_new_configuration：
  把对顶栏 `.srv span` 的断言并入前面的 WaitForAssertion（F-1）。
  可以顺带修 StandaloneShell.RunChecksAsync 的 finally，改用 Interlocked.Exchange 释放执行权（F-2，非阻断）。
target:
  repository: E:/Project/DNF/DNF-JP-86-Launcher
  branch: task/gate-api-and-standalone-launcher
  range: 2573275..06e56c2
  commits: [d666ebf, a5bf5cd, f79c331, c6417c8, 7829c69, 06e56c2]
  worktree: 干净（评审时 git status 无改动）
governing:
  child_contract: ./TaskContract.md (revision 2)
  spec: ./spec.md
  plan: ./plan.md
  challenges: ./reviews/change-challenges.md (CH-1～CH-4)
  remediation: ./reviews/remediation-1.md
  drift: ./reviews/drift-review.md (approved, aligned)
criteria: reviewing-work / Code + Deliverable（完整交付，代码与文档混合）
reviewer: 独立终审 subagent（Opus 5.5），未参与 Spec、Plan、实现、挑战与修复
---

# 终审：spec-003 共享启动库与单机启动器

## 结论

产品代码、文档和实测证据满足 RQ-001～RQ-012 与 AC-001～AC-007。CH-1～CH-4 的修复充分，力度合适。CH-2 的两处语义变化合理。

只有一处阻断：修复轮新增的 bUnit 用例 `Retry_clicked_during_an_automatic_refresh_checks_again_with_the_new_configuration` 会偶发失败，评审期间实际失败过 1 次（F-1）。这条用例是本交付新增的，直接影响 AC-008"全部测试通过"是否可靠。修复只需改一行断言的位置，属于 bounded。

## 本次执行的检查

- `git status`：工作区干净；HEAD = `06e56c2`。
- `git check-ignore -v`：`Launcher.local.preferences.json`（根目录与子目录）、`Launcher.ini`、`Launcher.preferences.json` 都命中。
- `dotnet test Launcher/Dfo.Launcher.Standalone.Tests`：229/229 通过，连续 7 次。
- `dotnet test Launcher/Dfo.Launcher.Launching.Tests`：13/13。
- `dotnet test DNF-JP-86-Launcher.slnx` 共运行 11 次（第 1 次与最后 6 次包含构建），构建日志 0 个 warning（`Launcher/Directory.Build.props` 启用了 TreatWarningsAsErrors）。
  - 第 1 次：Standalone.Tests 228/229，失败的是 `LauncherAppTests.Retry_clicked_during_an_automatic_refresh_checks_again_with_the_new_configuration`，耗时 457 ms。当时的输出过滤只保留了汇总行，失败消息没有留下。
  - 另一次：Updates.Tests 691/692，失败的是 `ContentApplierTests.DefaultProbeRecognizesGameRunningFromThisDirectory`（Updates 项目，本 Spec 未改动）。
  - 其余 9 次全部通过。
- 只跑 4 条修复轮新增用例，6 个进程并发，共 30 次：全部通过。
- 对照：`main:Launcher/Dfo.Launcher`（旧版单机）、联网版 `Launcher/Dfo.Launcher`（互斥体 `Local\DfoLauncher-`、WebView2 目录 `DfoLauncher\WebView2`、偏好文件 `Launcher.preferences.json`）、`evidence/task-05/`。
- 没有启动带窗口的单机版。

## 阻断发现

### F-1：修复轮新增的组件用例偶发失败（测试同步问题）

- **事实**：首次全量运行中，这条用例失败 1 次，耗时 457 ms，远小于 bUnit 默认的 1 秒等待上限，所以不是等待超时，而是某条断言立刻失败。之后 10 次全量运行、30 次并发单跑都通过。
- **原因（推断，置信度 High）**：
  - 用例在 `WaitForAssertion` 里只等底部进度区（ActionBar）的 `.pl b` 与 `.sub button`，等到之后，才在外面断言顶栏（TopBar）的 `.srv span == "服务器正常"`。
  - TopBar 与 ActionBar 是两个组件，各自在 `Shell.Changed` 时经 `InvokeAsync` 重绘，重绘时读取的是当时的 Shell 状态。补查发生在线程池上，渲染器忙时，这些重绘会排队执行：
    1. ActionBar 由 `Checking` 那次变化排入的重绘，可能在状态已经变为 Ready 之后才执行，于是先渲染出"服务器正常"，`WaitForAssertion` 随即通过；
    2. TopBar 由 Ready 那次变化排入的重绘，这时还在队列里。
  - 这时去断言 `.srv span`，读到的仍是"正在连接服务器…"。
  - remediation-1 第一次 GREEN 时，这条用例就出过同类问题：方向相反，等的是 TopBar，断言的是 ActionBar。那次只把进度区的断言并入了等待，顶栏的断言仍留在外面。
- **后果**：修复轮新增的用例本身不稳定。verification 阶段重跑全量测试时可能偶发失败（AC-008），以后在 CI 里也会出现找不到原因的红灯。产品行为不受影响。
- **最小修正**：把 `Assert.Equal("服务器正常", app.Find(".srv span").TextContent)` 移进前面的 `WaitForAssertion` 块，与 `.pl b`、`.sub button` 一起等。断言内容不放宽。改完后在全量 `dotnet test DNF-JP-86-Launcher.slnx` 下多跑几次。

## 非阻断发现

### F-2：`RunChecksAsync` 交出执行权时缺少完整内存屏障，"交出后再争取"的分支理论上仍可能丢掉一次重试（Low）

- 持有者执行 `Volatile.Write(ref checking, 0)` 之后，紧接着执行 `Volatile.Read(ref retryPending)`。这是"先写后读"，而 Volatile 不禁止"写后读"重排，x86 的 TSO 也允许这种重排。
- 重试方先写 `retryPending = 1`，再用 `Interlocked.CompareExchange` 争取执行权。重试方这一侧有完整屏障，持有者一侧没有。于是存在一个极窄的交错：
  - 持有者读到 `retryPending == 0`；
  - 重试方的 CAS 读到 `checking` 仍为 1（持有者写入的 0 还在写缓冲区里）；
  - 双方都退出，这次重试丢失。
- 后果只是一次"重试"点了没反应。60 秒的自动刷新同样会重新读取配置，所以影响很小。
- 修正：把 `finally` 中的 `Volatile.Write(ref this.checking, 0)` 改为 `Interlocked.Exchange(ref this.checking, 0)`。
- remediation-1 已登记这个分支"没有确定性用例，靠代码审查承担"。代码审查的结论是：控制流正确，只缺这一道屏障。可以与 F-1 一起修，不单独阻断。

### F-3：WebView2 数据目录的生产路径只有代码检查（Low，与 CH-3 相同）

- `MainWindow` 构造函数中 `BlazorWebViewInitializing += (_, e) => e.UserDataFolder = webViewDataFolder;` 正确。
- `App` 经 `StandaloneIdentity.WebView2DataDirectory(...)` 传入这个目录，有源码文本测试确认。
- `MainWindow` 中的这一行没有任何测试。实测用环境变量覆盖了数据目录，所以也没有运行过这条生产路径。
- 按控制者对 CH-3 的裁定，作为残余风险写进 spec-result 即可。

## CH-1～CH-4 裁定

| 挑战 | 严重度裁定 | 修复是否充分 | 是否适度 |
|---|---|---|---|
| CH-1 一键包依赖、前提与不可撤销 | **confirmed，low**。一键包的 `Start-OneKey.ps1` 按名字依赖 `Dfo.Launcher.exe`，文档点名了一键包场景却没有交代 | **充分**。新增"先确认服务端已有 gate"的前置步骤；脚本由 `Remove-Item` 改为 `Move-Item` 进 `OldLauncher-backup-<时间>`，并写明回退方法；写明一键脚本中两处要改名。求清单的逻辑未变；备份目录名不匹配语言目录正则，重复运行不会误处理；`deps.json` 不存在时脚本在任何移动之前就报错 | 适度。没有修改仓外的一键包（Scope Out） |
| CH-2 进度区"重试"消失或被吞掉 | **confirmed，low→medium**。RQ-006 要求非就绪时进度区显示提示并带"重试"，原实现在"启动失败"之后会违反这一点，属于真实的需求偏离 | **充分**，见下节；有 RED/GREEN 证据，变异检查证明两处实现各自被用例约束 | 适度。只改 Shell，ActionBar 逻辑未动；去掉了多余的 `serverCheck` 锁 |
| CH-3 WebView2 隔离缺少运行证据 | **confirmed，low**。隔离代码正确，缺的是能区分对错的证据 | **部分**。文档补充了环境变量覆盖的说明；运行证据与 `MainWindow` 的测试都没有补。按控制者裁定，转为残余风险（F-3） | 可以接受 |
| CH-4 文档第 9 节与实现不一致 | **confirmed，low** | **充分**。核对 `GateClient` 第 155 行（`(400,"invalid_request")` → Failed，不看 fieldErrors）、`ApplyAccountError`、`StartGameAsync` 第 403–414 行，与第 9 节新表述一致；Spec 字面上的偏离以 TASK-02 F-5 为依据 | 适度 |

### CH-2 两处语义变化的判断

**(a) 清除条件放宽到"状态有任何变化"（`SetServer` 中 `state != Server` 时清 `launchError`），getter 只在 Ready 时返回。**

合理。理由如下：

- 非就绪期间 getter 本来就返回 null。所以放宽之后，唯一多出来的可见效果是：从非就绪恢复为 Ready 时，不再显示旧的启动错误。
- 这与已有语义一致：手动重试（Ready→Checking→Ready）本来就会清除启动错误，自动刷新途经非就绪再回来，现在与它表现相同。
- 若只在"Ready→非 Ready"时清除，会漏掉"登录在途时服务器变为非就绪，随后登录返回 500"这条时序：错误在非就绪期间写入，恢复后会冒出一条过时的"启动失败"。新增用例 `A_launch_error_that_arrives_after_the_server_stopped_being_ready_is_never_shown` 覆盖了这条时序。
- 代价是：像"缺少 DNF.exe"这类持续存在的本地错误，在服务器状态闪断一次后提示会消失。用户再点"开始游戏"，同样的错误会立即再出现，不丢失信息，也不会误导。
- Ready→Ready（就绪期间的自动刷新）不清除，开始游戏失败的提示仍能留在进度区。
- 胶囊的悬停提示、账号区的 `accountErrorFromServer` 逻辑都未受影响。

**(b) 初始化等待补查完成之后，才加载记住的账号并创建定时器。**

合理。理由如下：

- 初始化原本就是"先检查，再加载偏好"，现在只是多等了期间记下的补查。
- 界面上触发不到这种情况：进入 Checking 时 ActionBar 不给出"重试"，TopBar 也没有重试入口。只有代码直接调用 `RetryAsync` 时才会走到。
- 每次补查都受 10 秒超时约束；多次点击只置同一个标记；`Dispose` 会终止循环。所以初始化不会无限挂起。
- 加载偏好处有 `!IsSignedIn` 守卫，补查期间用户若已手动登录，不会被覆盖。
- 另一种情况：重试先拿到执行权，初始化拿不到。这时初始检查交给持有者完成，初始化直接去加载偏好、创建定时器，行为正确。
- 唯一的瑕疵是 F-2 那道内存屏障，不影响语义判断。

## 需求与验收对照

| 项 | 结果 | 依据 |
|---|---|---|
| RQ-001 / AC-001 | 满足 | `GameLauncher.cs` 以重命名方式迁移，内容零改动；测试只改了命名空间；共享库 csproj 只引用 Contracts；联网版只多一条项目引用，`Launching/` 目录已不存在；Launcher.Tests 150/150，Launching.Tests 13/13 |
| RQ-002 / RQ-003 / AC-002 | 满足 | `AssemblyName=DfoLauncherLocal`；项目引用只有 Contracts 与 Launching（测试项目另引用 Mocks 作对端，单机版本身未引用）；`StandaloneIdentity` 提供互斥体前缀、WebView2 目录、偏好文件名，`HostingTests` 有断言；`AppCompositionTests` 确认 `App` 中没有内联拼接；`check-ignore` 命中 |
| RQ-004 / AC-003 | 满足 | 解析器按单节、两键、注释、重复键、未知键、空值、URL 与 token 规则实现；`ToString` 打码；错误消息只带键名；示例文件中 `Token` 只是注释占位 |
| RQ-005 / RQ-006 / AC-004 | 满足 | Bearer；`UseProxy=false`；`AllowAutoRedirect=false`；超时 10 秒；限制响应体大小；`Resolve` 拒绝离开 `BaseUrl` 主机与端口的 `login` 前缀；状态映射与 Spec 的文案一致；每 60 秒刷新 |
| RQ-007 / AC-005 | 满足（含已裁定偏离） | 错误分类与 Shell 映射一致；400 不带 fieldErrors 时判为账号错误，依据 TASK-02 F-5，文档第 9 节已同步 |
| RQ-008 | 满足 | 只在 `CanStart` 时可点；不支持的启动方式在登录前就报错，不浪费票据；启动成功后经 `BeginInvoke` 关闭窗口 |
| RQ-009 / RQ-010 / AC-006 | 满足 | 组件只有 TopBar、AccountCard、Messages、ActionBar；预览使用内存假实现，不接收游戏目录；有排除清单的 DOM 测试 |
| AC-007 | 满足 | run.md 中 R-1～R-10、T-1～T-3、C-1～C-3、D-1～D-3 都通过；mock 记录注册 201、登录 200 各 1 次；证据中 token 命中 0 处 |
| RQ-011 | 满足 | 文档覆盖 Spec 列出的全部要点；README 项目表已加入两项；部署边界表与联网版的实际标识一致 |
| RQ-012 / AC-008 | **待 F-1 修复后由 verification 重跑** | 构建 0 warning；Standalone 新增用例有偶发失败（F-1）；Updates 的两个偶发失败与本 Spec 无关 |

## 代码与文档层面

- **凭据**：token 只出现在 `Authorization` 头里；配置对象的 `ToString` 打码；异常与界面文字不含 token；Shell 不显示 `GateResult.Message`，只在不可达时显示客户端的常量文字；`NullLauncherEventLog` 不落盘。密码只在内存与记住账号的明文 JSON 中，与旧版、新版一致，Spec 已登记。证据文件已打码。
- **正确性**：防重入（`TryBeginAccountOperation`）、启动后关窗、单实例（按目录哈希，在取锁线程上释放）都正确；`GateConnection` 按 `(BaseUrl, Token)` 整体比较，只改 token 也会换客户端。
- **隔离**：编译期引用图满足约束；运行时三项标识都与联网版不同。
- **测试有效性**：修复轮做了 RED 与变异检查，证明新增用例能区分对错；问题只在 F-1 的同步方式。
- **文档与代码一致**：第 4 节的错误提示与解析器的字符串逐条一致；第 7 节的标识与两边代码一致；第 9 节与 ActionBar（Checking 时不带"重试"，ConfigError 带）、Shell 一致。
- **覆盖脚本**：
  - 只移动旧版 `deps.json` 推导出的文件，以及与这些程序集同名的语言资源，不删除文件；
  - 只删除移空了的语言目录；
  - 缺少 `deps.json` 时在任何移动之前就失败；
  - 回退方法已写明。
  - 唯一的小缺口：D-1～D-3 的实测针对的是改动前的删除版脚本，改动后的移动版只在 scratchpad 验证过（400/400）。求清单的逻辑未变，可以接受。

## 遗留项判断

| 遗留项 | 判断 |
|---|---|
| 服务端回显 token | **可接受**。只有账号类错误会显示服务端消息，而服务端本来就持有 token，属于受信方；这是服务端的缺陷面，不是启动器的。在 spec-result 中登记为残余风险即可 |
| ticket 只核对了格式 | **可接受**。R-7 已形成证据链：mock 只记到 1 次登录（200）、第 2、3 槽位的地址与端口、mId、假游戏的身份核对。由此可以推出 ticket 来自本次登录；逐字比对属于加强项，不是必需 |
| 两步登录流程需在联调时请用户确认 | **可接受**。TaskContract 的 Assumptions 已明确推迟到联调，联调属于 Scope Out。需要写进联调待办，不能遗失 |
| 旧版"记住账号"不迁移 | **可接受**。RQ-003 规定了新的文件名，文档第 6 节第 6 步写明了，用户只需重新输入一次。旧版与新版的偏好格式相同（`LoginId`/`Password`/`Remember`），以后若要迁移，成本很低；本 Spec 不要求 |
| `WEBVIEW2_USER_DATA_FOLDER` 会覆盖数据目录 | **可接受**。这是 WebView2 平台本身的行为，文档第 7 节已写明；生产路径缺少运行证据，见 F-3 |
| 交出执行权后再争取的分支没有确定性用例 | **可接受**，但建议同时修 F-2 的内存屏障。这个分支的控制流已经过审查，是正确的 |
| `MockCdnTests` 偶发失败（Updates 项目） | **可接受**，不在本 Spec 范围内。本次评审还观察到 Updates 项目的 `ContentApplierTests.DefaultProbeRecognizesGameRunningFromThisDirectory` 偶发失败 1 次，同样与本 Spec 无关。verification 阶段遇到时应按"与本 Spec 无关的已知偶发失败"处理，并单独登记为技术债 |

## 复审范围

修复 F-1（以及可选的 F-2）后，复审只需看：

- 这两处 diff；
- 全量 `dotnet test DNF-JP-86-Launcher.slnx` 多次运行的结果。

其余结论沿用本次评审，不需要重新评审。
