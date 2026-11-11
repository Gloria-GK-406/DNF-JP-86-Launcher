# Routing Decision

- TaskContract: `.rks-agent/tasks/gate-api-and-standalone-launcher/TaskContract.md`
- Contract revision: `4`（评审 `task-contract-review.md`，verdict approved，绑定 revision 4）

## SDD Readiness

接口路径、token 来源与优先级、旧接口退役、单机版的隔离方式和功能基准，用户都已逐条裁定。契约 SC-1 到 SC-9 都可以观察验收，唯一有歧义的单机地址规则也已在 revision 4 定为沿用旧版。执行方向是明确的：服务端按 issue #304 的中间件方案改造；启动器仓沿用已有的网关、mock 和启动器结构。

## Structural Selection

- Selected workflow: `multi-spec-workflow`
- Rationale: 用户一直按 SDD 推进这条线，并要求做完即可联调，所以接口约定的精度是首要的。如果直接做，最可能出的问题是服务端与网关、mock、单机版对 gate 约定的理解不一致（路径、两种 401、token 头），或者遗漏旧接口的调用方，这些都要到联调时才暴露。用 Spec 固定约定、做整体评审，可以在本地就把这类问题拦下来，值得多花的时间。本任务包含三个可以独立验收的结果，所以拆成 Multi Spec：
  - 服务端 gate API，在服务端仓功能分支上独立回滚，服务端 PR 另走用户测试；
  - 启动器仓的约定同步；
  - 共享启动库加单机启动器。

  后两者都在启动器仓，但验收和回滚边界不同：约定同步只改网关和 mock，单机版是新项目。
- Reroute conditions:
  - 服务端实现中发现 gate 约定必须改字段或语义，需要回到契约；
  - 单机版发现无法只靠 Contracts 和共享启动库实现，需要引用联网版项目；
  - 用户改变执行顺序或范围。

## 跨仓库适配

`multi-spec-workflow` 默认只有一个根任务工作区。本任务跨两个仓库，按以下方式适配，并在根 map 里记录：

- 根控制器和所有子 Spec 的过程资料，都放在启动器仓任务分支 `task/gate-api-and-standalone-launcher` 的本任务目录下；根 map 的提交也在这条分支上。
- 服务端子 Spec 的产品改动，放在服务端仓功能 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`（分支 `feature/304-gate-api`，基线 `origin/main` `a60a0a4`）。这是服务端仓新功能流程的要求。
  - 产品改动的检查点提交落在服务端分支上。
  - 同一子 Spec 的过程资料提交落在启动器任务分支上。
  - 子 Spec 的 `spec-result.md` 同时记录两边的提交。
- 回滚：服务端子 Spec 只回退服务端功能分支上属于它的提交；启动器侧的过程资料保留不动。
