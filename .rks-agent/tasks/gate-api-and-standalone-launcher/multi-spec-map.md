---
kind: rks-multi-spec-map
contract:
  path: ./TaskContract.md
  revision: 4
workspace:
  repository_root: E:/Project/DNF/DNF-JP-86-Launcher
  task_root: E:/Project/DNF/DNF-JP-86-Launcher/.rks-agent/tasks/gate-api-and-standalone-launcher
  code_root: E:/Project/DNF/DNF-JP-86-Launcher
  branch: task/gate-api-and-standalone-launcher
  baseline: 7cefb3e0552dca4580a46733f5edb08dfba96b59
  baseline_evidence: "git switch -c task/gate-api-and-standalone-launcher from claude/project-thread-550fso @7cefb3e; status clean except this task folder. Server: git worktree add -b feature/304-gate-api E:/Project/DNF/DNF-JP-86-Server-gate origin/main @a60a0a4 (clean)."
  secondary_workspace:
    repository_root: E:/Project/DNF/DNF-JP-86-Server
    code_root: E:/Project/DNF/DNF-JP-86-Server-gate
    branch: feature/304-gate-api
    baseline: a60a0a4002c04618242036abeba3f3b768f6a9e0
---

# Multi-Spec Map

## Multi-Spec Boundary

本任务分成三个结果，各自独立验收、独立回滚：

- **服务端 gate API**：在服务端仓的功能分支上实现，之后的 PR 要等用户实机测试。
- **启动器仓的约定同步**：网关、mock、文档和 e2e 环境跟随新约定。
- **共享启动库与单机启动器**：新增项目，与联网版的生命周期分开。

跨仓库的适配方式见 `routing-decision.md` 的"跨仓库适配"一节。

## Overall Direction

- 顺序：spec-001 服务端 gate API → spec-002 启动器仓约定同步 → spec-003 共享启动库与单机启动器。
- 共享约定以 spec-001 落定的 gate 接口为准（路径、`Authorization: Bearer`、两种 401 的 `code`、token 失败过多时的 429 `too_many_requests`、未配置 token 时的 404、状态字段）。启动器仓的 `Document/GameServer-Interface.md` 在 spec-002 中同步更新。
- spec-002/003 的调用方需按服务端 `Document/GateApi.md` 中的"调用方如何解读 status 结果"表处理状态码：
  - 401 与 429 都按 token 错误处理；
  - 404 表示未配置 token，或路径、端口不对；
  - 503 表示暂不可用。

  网关当前只把 401 判为 token 错误，需要在 spec-002 中改正（来源：spec-001 change-challenges CH-1）。
- 单机启动器只依赖 `Dfo.Launcher.Contracts` 和共享启动库。状态接口和登录接口直接用 Contracts 中的服务端模型，即 `GameServerStatus` 与登录请求、响应。

## Controller Progress

- Derive the root phase from this map, the attempt rows, child artifacts, and Git with `references/controller-transitions.md`.
- Commit this map alone after adding or sealing a row and after appending root review, verification, or block evidence.
- On interruption, finish a fully proven transition, restart work that left no mutation, or block when partial mutation cannot be classified.

## Success Condition Progress

| SC | Requirement | Progress | Evidence | Remaining gap | Constraint |
|---|---|---|---|---|---|
| SC-1 | gate status、token（环境变量优先于配置文件）、401、503、未配置 token 时不可用 | satisfied | spec-001（`attempts/spec-001-server-gate-api/verification/completion-evidence.md`；服务端 `e7a6e5a27`） | — | aligned |
| SC-2 | gate register/login 与 v1 一致；带 token 时放行非 loopback 的 HTTP；XFF 只对有效 token 采信 | satisfied | spec-001（`attempts/spec-001-server-gate-api/verification/completion-evidence.md`；服务端 `e7a6e5a27`） | — | aligned |
| SC-3 | 按 IP 对认证失败限流 | satisfied | spec-001（`attempts/spec-001-server-gate-api/verification/completion-evidence.md`；服务端 `e7a6e5a27`） | — | aligned |
| SC-4 | 删除 v1；在用的调用方已迁移；限定范围搜索无残留 | satisfied | spec-001（`attempts/spec-001-server-gate-api/verification/completion-evidence.md`；服务端 `e7a6e5a27`） | — | aligned |
| SC-5 | 服务端构建、测试通过；附录 B | satisfied | spec-001（`attempts/spec-001-server-gate-api/verification/completion-evidence.md`；服务端 `e7a6e5a27`） | — | aligned |
| SC-6 | 启动器仓的网关、mock、文档、e2e 同步 | satisfied | spec-002（`attempts/spec-002-launcher-gate-sync/verification/completion-evidence.md`；启动器 `d18ebee`） | — | aligned |
| SC-7 | 共享启动库，联网版行为不变 | satisfied | spec-003（`attempts/spec-003-standalone-launcher/verification/completion-evidence.md`；启动器 `8d14404`） | — | aligned |
| SC-8 | 单机启动器 | satisfied | spec-003（`attempts/spec-003-standalone-launcher/verification/completion-evidence.md`；启动器 `8d14404`） | — | aligned |
| SC-9 | issue #304 更新 | satisfied | spec-001（`attempts/spec-001-server-gate-api/verification/completion-evidence.md`；服务端 `e7a6e5a27`）；issue #304 | — | aligned |

## Spec Attempts

Only the final row may have an empty `Git result`; that row is the active child. Seal a row by writing its result path and its seal or rollback commit, and never reopen it.

| # | Attempt | TaskContract | Outcome | Affects | Result | Git result |
|---:|---|---|---|---|---|---|
| 1 | `spec-001` | `attempts/spec-001-server-gate-api/TaskContract.md` | 服务端 gate API、token 认证与限流、退役 v1 并迁移调用方、更新 issue #304 | SC-1, SC-2, SC-3, SC-4, SC-5, SC-9 | `attempts/spec-001-server-gate-api/spec-result.md`（completed） | 启动器仓 seal `e6f6631`；服务端 `feature/304-gate-api` `e7a6e5a27` |
| 2 | `spec-002` | `attempts/spec-002-launcher-gate-sync/TaskContract.md` | 启动器仓同步 gate 约定：Contracts 路径、网关状态分类、mock、文档、e2e | SC-6 | `attempts/spec-002-launcher-gate-sync/spec-result.md`（completed） | seal `5dde2f2` |
| 3 | `spec-003` | `attempts/spec-003-standalone-launcher/TaskContract.md` | 共享启动库与独立单机启动器（直连 gate，ini 配 token） | SC-7, SC-8 | `attempts/spec-003-standalone-launcher/spec-result.md`（completed） | seal `822f14d` |

## Root Review

- 评审：`reviews/root-review.md`，verdict **approved**，没有阻断项。
- 评审范围：
  - 服务端 `feature/304-gate-api`：`a60a0a400..e7a6e5a27`
  - 启动器仓 `task/gate-api-and-standalone-launcher`：`7cefb3e..e85ccaa`
- 结论：
  - 用户六条原话都已落实；
  - 跨仓库的 gate 约定（服务端代码、`GateApi.md`、`GameServer-Interface.md`、网关、mock、单机版客户端）逐项一致；
  - Constraints 与 Scope Out 都守住了。

## Root Verification

- 结论：**passed**（2026-11-09）
- 逐条 SC 的证据：
  - SC-1～SC-5、SC-9：spec-001 完成验证（服务端 `e7a6e5a27`）；根级评审时在同一提交上重跑服务端 9 个测试程序集，全部通过（不带 PVF）。
  - SC-6：spec-002 完成验证（`d18ebee`，含 e2e 复跑）。
  - SC-7、SC-8：spec-003 完成验证（`8d14404`，含单机版实测复跑 22/22）。
  - 根级在 `e85ccaa` 上重跑启动器仓全量测试：Launching 13、Updates 692、Gateway 341、Launcher 150、Standalone 229，全部通过（`reviews/root-launcher-tests.log`）。
- Constraints 均为 aligned：
  - token 不在两个仓库中，见根级评审的搜索结果；
  - 服务端版本号未改，没有 PR；
  - 联网版与网关的测试全部通过；
  - 文档为中文，放在 `Document/`。
- **既有测试缺陷，与本任务无关**：`Dfo.Launcher.Updates.Tests.Updates.ObjectDownloaderTests.DownloadsVerifiesAndStagesEveryObjectOnce`。
  - 现象：单独运行时稳定失败，全量运行时多数通过。
  - 原因：用 `Assert.Equal(result.Progress, last)` 比较两份进度快照，其中 `BytesPerSecond` 按真实耗时计算，两份不相等。
  - 本任务没有改动 `ObjectDownloader` 及其测试。在基线 `7cefb3e` 的临时 worktree 中单独运行 5 次，5 次都失败，确认是既有问题。
  - 另有两条偶发失败（见 spec-003 的 spec-result）。三条一并列为技术债，后续单独处理。
- 联调时需要告知用户的事项：见三个子 Spec 的 spec-result，以及 `reviews/root-review.md` 的非阻断项第 1、2、5 条。
- 服务端功能流程：用户实机测试与 PR 留到联调时处理，测试顺序见 spec-001 `spec.md` 的 Appendix U。
