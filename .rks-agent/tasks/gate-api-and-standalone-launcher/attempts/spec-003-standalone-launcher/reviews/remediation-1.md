---
kind: rks-remediation
round: 1
challenges: ./change-challenges.md（CH-1～CH-4）
target:
  repository: E:/Project/DNF/DNF-JP-86-Launcher
  branch: task/gate-api-and-standalone-launcher
  base_revision: 7829c69
  state: 工作区未提交改动（按控制者要求不提交、不推送、不切分支）
executor: remediation worker subagent（Opus 5.5）
---

# 修复记录 1：spec-003 交付挑战 CH-1～CH-4

## 改动文件

| 文件 | 涉及 |
|---|---|
| `Launcher/Dfo.Launcher.Standalone/Shell/StandaloneShell.cs` | CH-2(a)(b) |
| `Launcher/Dfo.Launcher.Standalone/Components/ActionBar.razor` | CH-2(a)，只改 `Describe()` 的文档注释，逻辑未改 |
| `Launcher/Dfo.Launcher.Standalone.Tests/Shell/StandaloneShellTests.cs` | CH-2：新增 4 个用例；1 个已有用例只改注释 |
| `Launcher/Dfo.Launcher.Standalone.Tests/Shell/ShellTestDoubles.cs` | CH-2：`FakeGate` 新增可选的 `StatusFor`（按发起请求时的配置作答） |
| `Launcher/Dfo.Launcher.Standalone.Tests/Components/LauncherAppTests.cs` | CH-2：新增 2 个 bunit 用例 |
| `Document/StandaloneLauncher.md` | CH-1（第 6 节）、CH-3（第 7 节）、CH-4 与 CH-2 行为说明（第 9 节） |

所有改动都用精确替换完成，原文件的编码、换行与 BOM 未变（`git diff --stat` 只有改动行；`git diff --check` 无输出）。没有改动 `evidence/task-05/` 下的任何文件。

## CH-2：进度区"重试"消失或点了没反应（改代码）

### (a) 启动错误不再挡住服务器状态

**选择的做法：只改 Shell，ActionBar 的显示逻辑不动。** 理由如下。

- 控制者给的两条规则（"只在 Ready 时显示 `LaunchError`"与"离开 Ready 时清除"）单靠其中一个改动都覆盖不全：
  - 只在 `SetServer` 中清除，挡不住这条时序：登录在途时自动刷新把服务器改成非就绪，随后登录返回 500，`LaunchError` 在非就绪期间才被写入。
  - 只在 ActionBar 加判断，挡不住"恢复就绪后又显示过时的启动错误"。
- 两条规则都放在 Shell 里，语义集中在一处。Shell 是界面状态模型，ActionBar 与测试读到的是同一个值，`VisibleTexts` 等反射检查也自动一致。

具体改动：

1. `LaunchError` 改为由私有字段 `launchError` 支撑。getter 只在 `Server == Ready` 时返回该字段，否则返回 null；setter 不变（仍是 private）。
2. `SetServer` 在服务器状态发生变化时（`state != this.Server`）清掉 `launchError`。这个条件比"由 Ready 变为非 Ready"略宽：非就绪之间切换、以及由非就绪恢复为 Ready 时也会清除。这样上面那条时序写入的错误在恢复就绪后也不会冒出来。Ready→Ready（就绪期间的自动刷新）不清除，开始游戏失败的提示仍能留在进度区。
3. ActionBar 的 `Describe()` 仍是"启动错误优先"，只把注释改成说明 Shell 只在就绪时给出启动错误。

### (b) 检查进行中点"重试"不再被吞掉

- 原实现有两把锁：
  - `refreshing`：自动刷新与重试共用；
  - `serverCheck`：只锁 `CheckStatusAsync`，初始检查也经过它。
- 在途时手动重试会直接返回。初始检查期间重试会先换上新配置，但检查本身被 `serverCheck` 跳过，最后落地的是旧配置的结果。
- 现在合并为一把锁 `checking` 加一个标记 `retryPending`，统一经过 `RunChecksAsync(first)`：
  - 初始检查（`InitializeAsync`）与自动刷新以 `first` 的形式进入。拿不到执行权时：自动刷新就此跳过，与原行为相同；初始检查只可能与一次已在进行的重试冲突，由那次重试负责读配置并检查。
  - `RetryAsync` 先置 `retryPending = 1`，再尝试取执行权。取不到就立即返回，由持有者处理。
  - 持有者跑完 `first` 后，循环 `Interlocked.Exchange(ref retryPending, 0)`，每取到一次就按手动重试的语义跑一次：胶囊回到"正在连接"，重新读配置，再检查。多次点击只置同一个标记，所以只补查一次。
  - 交出执行权后再看一眼 `retryPending`。如果在"最后一次检查标记"与"交出执行权"之间又有人点了重试，就重新争取执行权，避免这个窗口里的点击丢失。
- `serverCheck` 已无并发可防，删除。`CheckStatusAsync` 的注释写明只在持有执行权时调用。
- 重读配置的语义不变：每次补查都经过 `ReadConfiguration()`，配置错误时仍不发请求。
- 行为上的一处副作用：
  - `InitializeAsync` 现在要等初始检查期间记下的重试补查完，才去加载记住的账号。
  - 初始检查期间进度区处于"正在连接"，不显示"重试"按钮，界面上触发不到这种情况；它只在代码直接调用 `RetryAsync` 时出现。

### 用例与 TDD 证据

新增用例：

| 用例 | 覆盖 |
|---|---|
| `StandaloneShellTests.A_retry_during_the_first_check_checks_again_with_the_new_configuration_afterwards` | (b) 初始检查在途时重试，结束后按新 token 再查，最终就绪，status 共 2 次 |
| `StandaloneShellTests.Retries_during_an_automatic_refresh_are_merged_into_one_check_with_the_new_configuration` | (b) 自动刷新在途时连点 3 次重试：每次都立即返回，在途期间不发请求；放行后只补查 1 次（共 3 次），并用新 token |
| `StandaloneShellTests.A_launch_error_is_dropped_when_the_server_stops_being_ready_and_does_not_return_after_recovery` | (a) 登录 500 得到 `LaunchError`。自动刷新得到 token 错误后，`LaunchError` 为 null、提示为 token 提示；再恢复就绪后，`LaunchError` 仍为 null，`CanStart` 为 true |
| `StandaloneShellTests.A_launch_error_that_arrives_after_the_server_stopped_being_ready_is_never_shown` | (a) 登录在途时服务器变为未就绪，随后登录 500：非就绪时不显示，恢复就绪后也不显示 |
| `LauncherAppTests.A_server_problem_after_a_launch_error_takes_the_progress_area_with_retry` | (a) bunit：进度区先是"启动失败"。自动刷新得到 token 错误后，标题为 `token 错误`，详情为 token 提示，带"重试"；恢复就绪后，标题为 `服务器正常`，没有详情与"重试" |
| `LauncherAppTests.Retry_clicked_during_an_automatic_refresh_checks_again_with_the_new_configuration` | (b) bunit：自动刷新在途时点进度区"重试"并改好 token，放行后变为 `服务器正常`，status 共 3 次 |

为了让"在途请求用旧配置作答"可测，`FakeGate` 新增了 `StatusFor`：在发起请求那一刻记下当时的配置，按它作答，与真实 `GateConnection` 的语义一致。未设置时，行为与原来完全相同。

**RED**：先写用例，在实现前的源码（`7829c69` 的 Shell 与 ActionBar）上运行。

- 命令：`dotnet test Launcher\Dfo.Launcher.Standalone.Tests\Dfo.Launcher.Standalone.Tests.csproj --filter "FullyQualifiedName~retry_during|FullyQualifiedName~Retries_during|FullyQualifiedName~launch_error_is_dropped|FullyQualifiedName~launch_error_that_arrives|FullyQualifiedName~server_problem_after|FullyQualifiedName~Retry_clicked_during"`
- 退出码 1，结果：`失败: 6，通过: 0，总计: 6`。
- 失败原因与缺陷一致，不是用例本身写坏：
  - 初始检查用例：`Assert.Equal() Failure: Values differ`，服务器状态停在旧配置的 token 错误。
  - 两个 (a) Shell 用例：`Assert.Null() Failure: Value is not null`，`Actual: "操作失败，请重试。"`。
  - bunit (a)：`.pl b` 的 `Actual: "启动失败"`。
  - bunit (b)：等待 `服务器正常` 超时。
  - 合并重试用例：等待就绪 10 秒超时，重试被吞掉。

**GREEN**：实现之后，同一测试项目全部通过，`失败: 0，通过: 229，总计: 229`，连续运行 5 次都通过。

- 第一次 GREEN 时，bunit (b) 有一处断言因渲染时序失败。它先等到顶栏胶囊变为 `服务器正常`，再断言进度区没有按钮，而这时 ActionBar 可能还没重绘。
- 修正方法：改为在同一个 `WaitForAssertion` 内等待进度区的 `.pl b` 与按钮。这是测试同步方式的修正，没有放宽断言。

**变异检查**：证明 (a) 的两处实现各自被用例约束。

| 变异 | 结果 |
|---|---|
| getter 去掉 Ready 判断（直接返回字段） | `A_launch_error_that_arrives_after_the_server_stopped_being_ready_is_never_shown` 失败（`Actual: "操作失败，请重试。"`），共 1 个失败 |
| `SetServer` 不再清除 `launchError` | 两个 (a) Shell 用例与 bunit (a) 用例失败，共 3 个失败 |

两次变异都已还原；还原后全量测试通过（见下文"检查"）。

"交出执行权后重新争取"的分支只在极窄的交错时序下才会走到，没有确定性用例覆盖，靠代码审查承担。

### 已有用例的调整

- `StandaloneShellTests.A_refresh_does_not_start_while_the_previous_one_is_still_running`：断言一条未改，只改两处注释。
  - 原注释说重试"不再发请求"，现改为"在途期间不再发请求（只记下待重试）"。
  - 原注释说收尾之后"定时触发才会再查"，现改为"补查待重试，或之后的定时触发"。
  - 原用例断言的是：在途时不重入，重试立即返回，在途期间 status 仍为 2 次，放行后至少 3 次。新行为下这些都成立，所以语义未变。第 3 次请求现在由补查的重试产生，原断言 `>= 3` 照样满足。
- 其他已有用例未改。

## CH-1：第 6 节覆盖旧版的前提、一键脚本依赖与不可撤销（改文档）

处理方式：

- **前提**：步骤新增第 1 步，要求先确认服务端已经提供 gate 接口：
  - 向管理员要到 token；
  - 在游戏目录之外的发布目录里写好 `Launcher.ini`，运行新版，顶栏显示 `服务器正常` 后再继续；
  - 显示 `服务端未启用 gate 接口或地址不对` 时不要覆盖。
- **改脚本，不再删除**：
  - 原脚本对每个清单文件执行 `Remove-Item -Force`。现在改为把文件按原相对路径 `Move-Item` 进游戏目录下新建的 `OldLauncher-backup-<yyyyMMdd-HHmmss>` 目录。
  - 求清单的部分一字未改。移空的语言目录仍会删除，它们是空目录，不丢失内容。
  - 备份目录名不符合脚本中语言目录的正则 `^[a-z]{2}(-[A-Za-z]{2,4})?$`，再次运行脚本也不会把它当成语言目录。
  - 新增第 7 步：确认新版可用后再删备份目录，并写明回退方法。
  - 因为改为移入备份，"删除不可撤销"的问题已不存在，文档不再写删除警告。
- **一键启动包**：文档写明包内 `Server\Start-OneKey.ps1` 把 `Dfo.Launcher.exe` 列为必需文件，并按这个名字查找和启动启动器。覆盖后要把这两处改成 `DfoLauncherLocal.exe`，否则 `一键启动.bat` 会报 `Required file is missing` 并退出。一键包不在仓库内，没有改动。
- 步骤编号由 5 步变为 7 步；"删旧文件"等措辞改为"移出"。

**脚本验证**（只在 scratchpad 中进行，不碰任何客户端目录）：

- 准备：
  - 从 `DNFClient-OneKey` 只读复制 `Dfo.Launcher.deps.json`；
  - 按 deps.json 与语言目录建立旧版占位文件，共 400 个；
  - 另放 `DNF.exe`、`Launcher.ini`、`ImagePacks2\a.NPK` 三个游戏侧文件。
- 执行：从改后的文档中原样抽出脚本，只替换 `$game`，再执行。
- 结果：
  - 备份目录内 400 个文件，与附录的数量一致；
  - 游戏目录只剩 `DNF.exe`、`Launcher.ini`、`ImagePacks2\a.NPK`；
  - 语言目录已移除。

**与运行证据的关系**：

- `evidence/task-05/` 的覆盖部署实测（D-1～D-3）是按改动前的脚本原文执行的，证据保持原样未动。
- 改动后，求清单的逻辑不变，变化只在于清单内文件的去向：由"删除"改为"移入备份目录"。游戏目录中留下的文件集合与改动前相同，上面的 scratchpad 验证也确认了这一点。
- 因此 D-1～D-3 对"覆盖后新版能正常启动、游戏文件不受影响"的结论仍然适用。不过，它对应的是改动前的脚本文本。

## CH-3：WebView2 数据目录（只改文档，不改代码）

- 第 7 节"部署边界"的标识表之后加了一句：设置了环境变量 `WEBVIEW2_USER_DATA_FOLDER` 时，WebView2 改用它指向的目录，程序设置的 WebView2 用户数据目录不再生效。
- 按控制者裁定，残余风险由控制者写进 spec-result，本次没有补运行证据，也没有改 `AppCompositionTests`。

## CH-4：第 9 节错误对照与实现一致（改文档）

动笔前已核对 `GateClient` 的分类：

- `(400,"invalid_request")` 判为 `Failed`，不看 `fieldErrors`；
- 401 `invalid_credentials` 与 409 `account_exists` 同属 `Failed`。

也核对了 Shell 的 `StartGameAsync`、`ApplyAccountError`、`ApplyServerRejection` 与相应用例。

- 第一行改为：`invalid_credentials`、400 `invalid_request`（带或不带 `fieldErrors`）显示服务端消息，带 `fieldErrors` 时改为逐个字段显示，服务器状态不变。这与 `ApplyAccountError` 一致：带字段时 `AccountError` 为 null，`FieldErrors` 按键序列出。
- 表后补了"开始游戏与注册的区别"：
  - 登录遇到账号类错误时，账号卡换回登录表单，账号保留、密码清空（`StartGameAsync` 中 `Failed` 分支）。
  - 登录遇到 3xx、500 等通用失败时，`操作失败，请重试。` 显示在进度区的 `启动失败` 下，不在账号区。缺少 `DNF.exe`、不支持的启动方式也显示在这里；账号卡保持登录，可直接再点。
  - 结合 CH-2(a)：`启动失败` 只在服务器正常时显示，服务器状态一变化就改为服务器状态与"重试"。
- 第 9 节首段补了一句 CH-2(b) 的行为：检查未结束时点"重试"，会在这次检查结束后按重新读取的配置再查一次，多次点击只补查一次。
- Spec RQ-007 的字面写法与实现的偏离，按挑战建议以 TASK-02 F-5 为依据，本次不改 Spec。

## 检查

- `dotnet build DNF-JP-86-Launcher.slnx`：`已成功生成`，`0 个警告`，`0 个错误`。
- `dotnet test DNF-JP-86-Launcher.slnx`（最后一次完整运行，含构建）：

  | 测试项目 | 通过 / 总计 |
  |---|---|
  | Launching.Tests | 13 / 13 |
  | Launcher.Tests | 150 / 150 |
  | Gateway.Tests | 341 / 341 |
  | Updates.Tests | 692 / 692 |
  | Standalone.Tests | 229 / 229（原 223，新增 6） |

  全部通过。
- 另记一处与本次无关的偶发失败：
  - 在此之前的一次全量 `--no-build` 运行中，`Dfo.Launcher.Updates.Tests.Mocks.MockCdnTests.DeletedFileReturnsNotFound` 失败 1 次。
  - 随后单独重跑 Updates.Tests 3 次、再全量跑 1 次，都通过。
  - 本次没有改动 Updates 项目及其依赖（改动只在单机版、单机版测试与文档），判断为该用例自身偶发失败，未做排查。
- 约束核对：
  - 单机版 csproj 的项目引用未改动，仍只有 Contracts 与 Launching；
  - 未提交、未推送、未切分支；
  - 未启动带窗口的单机版，也未启动 e2e 环境。
