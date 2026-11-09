---
kind: rks-review
review: final-review
round: 2
verdict: approved
target:
  repository: E:/Project/DNF/DNF-JP-86-Launcher
  branch: task/gate-api-and-standalone-launcher
  range: 2573275..8d14404
  commits: [d666ebf, a5bf5cd, f79c331, c6417c8, 7829c69, 06e56c2, 8d14404]
  round_2_delta: 06e56c2..8d14404（remediation-2）
  worktree: 干净（复审时 git status 无改动）
governing:
  child_contract: ./TaskContract.md (revision 2)
  spec: ./spec.md
  plan: ./plan.md
  challenges: ./reviews/change-challenges.md (CH-1～CH-4)
  remediation: ./reviews/remediation-1.md；remediation-2 见提交 8d14404
  drift: ./reviews/drift-review.md (approved, aligned)
  previous_round: 本文件第 1 轮（verdict changes_required，bounded），原文见提交 8d14404 中的版本
criteria: reviewing-work / Code + Deliverable（完整交付，代码与文档混合）
reviewer: 独立终审 subagent（Opus 5.5），未参与 Spec、Plan、实现、挑战与修复
---

# 终审：spec-003 共享启动库与单机启动器（第 2 轮）

## 结论

第 1 轮唯一的阻断发现 F-1 已经解决，非阻断发现 F-2 也一并修正，修复没有引入新的回归。第 1 轮对其他各项的结论不变，详见下文。整个交付在本次评审范围内**没有未解决的阻断缺陷**。

这里的 approved 不代替 verification 阶段的完成验证。AC-008 的全量构建与测试仍应在 verification 阶段重跑并留下记录。

## 第 2 轮：复审 remediation-2（`06e56c2..8d14404`）

### 改动

| 文件 | 改动 |
|---|---|
| `Launcher/Dfo.Launcher.Standalone.Tests/Components/LauncherAppTests.cs` | `Retry_clicked_during_an_automatic_refresh_checks_again_with_the_new_configuration`：`.srv span` 的断言并入 `.pl b`、`.sub button` 所在的同一次 `WaitForAssertion`。`A_server_rejection_while_starting_shows_on_the_signed_in_card_and_in_the_progress_area`：顶栏、账号卡、进度区的四条断言并入同一次等待 |
| `Launcher/Dfo.Launcher.Standalone/Shell/StandaloneShell.cs` | `RunChecksAsync` 的 finally 由 `Volatile.Write(ref checking, 0)` 改为 `Interlocked.Exchange(ref checking, 0)` |
| `reviews/change-review.md` | 提交了第 1 轮评审（本文件已覆盖为第 2 轮） |

### 判定

- **F-1 已解决。**
  - 跨组件（TopBar 与 ActionBar）的断言现在都在同一次等待中，断言内容没有放宽。
  - 第二条用例中留在等待之外的只有 `.sub button`（与 `.pl b` 同属 ActionBar，在同一次渲染中产生）和 `harness.Game.Launched`（不依赖渲染），没有跨组件的时序依赖。
  - 我逐条检查了文件中其余"等一处、再断言另一组件"的写法，即第 30、48、123、146、161、258、314 行附近。这些用例的状态变化都在渲染器的调度上下文内同步完成：fake gate 同步返回，或者 `Clock.FireAll` 在测试线程上同步执行，所以 `Click`、`Submit`、`FireAll` 返回时，所有组件都已重绘。不存在 F-1 那种"线程池上的状态变化与各组件排队重绘交错"的情况，无需修改。
- **F-2 已修正。** 释放执行权改为完整屏障的原子操作，"先写 `checking`、再读 `retryPending`"的 Dekker 交错不再可能丢失补查。返回值被丢弃，没有产生编译警告。语义与第 1 轮审过的控制流相同，没有其他改动。
- **回归**：改动只涉及两条用例的同步方式和一处屏障，没有触及产品行为。

### 本轮执行的检查

- `git status`：干净；HEAD = `8d14404`。
- `dotnet test DNF-JP-86-Launcher.slnx`（含构建）连续 5 次，每次：
  - Launching 13/13
  - Launcher 150/150
  - Gateway 341/341
  - Updates 692/692
  - Standalone 229/229

  合计 1425 个全部通过；构建输出 0 个 warning。
- 修改过的两条用例，加上 CH-2 的两条 Shell 用例，用 6 个进程并发、共 30 次：全部通过。

第 1 轮中 F-1 在 11 次全量运行里出现过 1 次。本轮 5 次全量加 30 次并发都没有复现。考虑到原因已在结构上消除，这样的运行次数足以作为佐证。

## 维持第 1 轮的结论

### CH-1～CH-4

| 挑战 | 裁定 | 修复 |
|---|---|---|
| CH-1 一键包依赖、前提与不可撤销 | confirmed，low | 充分、适度：增加了 gate 前置确认；改为移入备份目录；写明了回退方法和一键脚本的两处改名 |
| CH-2 进度区"重试"消失或被吞掉 | confirmed，严重度上调为 medium（原实现违反 RQ-006） | 充分、适度。两处语义变化都合理：<br>(a) 清除条件放宽为"状态有任何变化"，唯一多出的可见效果是恢复就绪时不再显示过时的"启动失败"，与手动重试的已有语义一致；<br>(b) 初始化等补查完成，这在界面上触发不到，每次补查有 10 秒超时，还有已登录守卫 |
| CH-3 WebView2 隔离缺少运行证据 | confirmed，low | 只补了文档，转为残余风险 F-3（写入 spec-result） |
| CH-4 文档第 9 节与实现不一致 | confirmed，low | 充分；Spec 字面上的偏离以 TASK-02 F-5 为依据 |

### 需求与验收

- **RQ-001～RQ-011、AC-001～AC-007**：满足，依据见第 1 轮。要点如下：
  - 共享库零改动迁移；
  - 单机版只引用 Contracts 和 Launching；
  - 隔离标识与联网版不同；`check-ignore` 命中；
  - 配置规则与打码；
  - Bearer、不走代理、不跟随 3xx、10 秒超时、`login` 前缀不能离开 BaseUrl；
  - 状态与错误映射；
  - DOM 排除清单与预览；
  - 实测记录 run.md 全部通过，证据已打码。
- **RQ-012 / AC-008**：本轮实测构建 0 警告、1425 个测试全部通过；正式记录留给 verification。

### 非阻断与遗留项（写入 spec-result）

- **F-3**：`MainWindow` 中设置 WebView2 `UserDataFolder` 的那一行没有测试，也没有不设环境变量时的运行证据，只有代码检查。
- **服务端回显 token**：可接受，服务端是受信方，这是服务端的缺陷面。
- **ticket 只核对了格式**：可接受。R-7 的证据链（mock 只记到 1 次登录、端点、mId、假游戏身份核对）已足以说明 ticket 来自本次登录。
- **两步登录流程**：可接受，但必须写进联调待办，请用户确认。
- **旧版"记住账号"不迁移**：可接受，文档已说明。新旧偏好格式相同，以后迁移成本很低。
- **`WEBVIEW2_USER_DATA_FOLDER` 会覆盖数据目录**：可接受，这是平台行为，文档已写明。
- **交出执行权后再争取的分支**：可接受。控制流经审查正确，F-2 补上了屏障；该分支仍没有确定性用例。
- **Updates 项目的偶发失败**：可接受，不在本 Spec 范围内。共两条：`MockCdnTests.DeletedFileReturnsNotFound`，以及第 1 轮观察到的 `ContentApplierTests.DefaultProbeRecognizesGameRunningFromThisDirectory`。建议单独登记为技术债；verification 阶段遇到时，按与本 Spec 无关的已知偶发失败处理。
