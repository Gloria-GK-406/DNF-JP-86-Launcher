---
kind: rks-task-contract-review
contract_path: E:\Project\DNF\DNF-JP-86-Launcher\.rks-agent\tasks\gate-api-and-standalone-launcher\TaskContract.md
contract_revision: 4
reviewer: independent general-purpose subagent (Opus 5.5)
selection_basis: 用户与项目策略未要求最强评审者，按风险选用称职的独立评审者；评审者未参与该契约的建模、意图对齐或路由。
verdict: approved
---

# TaskContract 评审：gate API、退役旧登录 API、单机启动器（revision 4）

## 权威来源集

- 用户 2026-11-09 的七句逐字原话（由控制方转交，含"开始任务吧"），以及控制方注明的补充认可：两个启动器只共用 `Dfo.Launcher.Contracts` 与启动参数拼装库。
- 用户既有偏好：
  - 界面不放解释性文字，不编造示例值；
  - 不提交 token、密码、`Launcher.ini`、`preferences.json`；
  - 推送、PR、合并另行授权；
  - 文档用中文，放在 `Document/`。
- 启动器仓：
  - `AGENTS.md`、`README.md`；
  - 分支 `claude/project-thread-550fso` 的现状；
  - `main` 分支上的旧版 WPF 单机启动器：`Configuration/LauncherConfiguration.cs`、`MainWindow.xaml.cs`、`ViewModels/LauncherViewModel.cs`。
- 服务端仓：
  - `AGENTS.md`、`Document/FeatureDevelopment.md`；
  - `Server/src/Dfo.Server.HttpApi`、`Dfo.Server.Host/appsettings.json`；
  - `Tool/WireSmoke/README.md`、`Tool/GameplayLoad/`；
  - 执行模型规范附录 B（`.rks-agent/tasks/serial-gameplay-executor/spec.md` 的 RQ-011）。
- 服务端 issue #304 的旧方案草稿（scratchpad 中的 `issue-gateway-status.md`）。

## 历次意见的处理

| 意见 | 处理情况 | 结论 |
|---|---|---|
| B-1（rev 2）：SC-4 与仍在用旧接口的调用方 | Scope In 新增调用方迁移；SC-4 限定搜索范围、附排除清单、历史证据不改写；要求 GameplayLoad 与 WireSmoke 实际跑通的记录 | 已解决 |
| B-2（rev 3）：单机启动器放宽地址限制 | Assumptions 改为沿用旧版规则（`main` 分支 `LauncherConfiguration.cs`）：https 接受任意地址，http 仅限 loopback；放宽理由已删除 | 已解决，与"和之前版本的单机启动器应该是一致的"相符，不需要用户另作决定 |
| N-1～N-6 | 启动后关窗、执行顺序、RI-10 理由栏、API 分布表、启动器仓基线分支都已落实；N-5（限流）维持不变 | 可接受 |

逐段读过 revision 4 全文，与 revision 3 相比只改了上面这一条 Assumption。

## 实质意图的处置核对

- RI-1 至 RI-11 中，每条实质意图只出现一次。
- 没有 `unresolved` 行，也没有 `preserved_upstream` 行。
- RI-8"后续做联调"标为 `not_applicable`，有用户原话支撑：用户把联调放在本任务之后。
- RI-6 中"与旧版一致"的要求，现在已有对照基准：
  - 游戏启动后关闭窗口，与旧版 `MainWindow.xaml.cs` 一致；
  - 地址规则与旧版 `LauncherConfiguration.cs` 一致。
- 用户给出的执行顺序已写进 Constraints。

## Scope Out 交叉核对

| Scope Out 项 | 核对结论 |
|---|---|
| 联调（网关与真实服务端、单机启动器与真实服务端） | 有用户原话支撑 |
| 推送、PR、合并 | 与用户偏好及服务端流程一致，并在 Requires Confirmation 中再次列出 |
| 一键启动包写入 token、网关侧按玩家 IP 限流、注册开关与在线人数、HTTPS 证书部署 | 都不与用户原话冲突 |

没有发现静默排除或范围偷换。

## 授权核对

- **任务授权**：用户给出执行顺序并要求写契约，随后说"开始任务吧"。Authorization 列出的范围都在 Scope In 内，成立：两个仓库建分支或 worktree、实现、本地检查点提交、更新 issue #304。
- **仍需另行确认**：推送、PR、合并；停止或替换用户正在运行的服务。
- Assumptions 中不再有偏离用户要求的条目。

## 非阻塞意见

- SC-3 的按 IP 限流不是用户提出的。取消专用端口后接口对外暴露，作为防护合理，可以维持；阈值放进配置即可。
- SC-8 的"游戏启动后的行为都可用"，以 Assumptions 第 3 条（启动后关闭窗口）为验收基准。

## 五维评估

| 维度 | 证据性质 | 证据 | 影响 |
|---|---|---|---|
| quality | proxy | 逐句对照了用户原话、两仓政策、issue 草稿和旧版代码。其中两项是直接核对得到的（observed 子证据）：在服务端仓搜索 `launcher/v1` 的结果，以及旧版 `LauncherConfiguration.cs` 与 `MainWindow.xaml.cs` 的实际行为。两轮阻塞问题都已修正。 | 契约的意图、范围与验收都与用户裁定一致，可以交付路由。 |
| efficiency | proxy | 执行顺序和启动器仓基线分支已写明，联调与发布已经剥离。 | 路由后可以连续推进，不需要中途重新建模。 |
| cost | proxy | 按现状规模估算：服务端约 9 个测试文件和 2 个 Tool 需要迁移，并补跑 GameplayLoad 与 WireSmoke；启动器仓需新增独立项目和共享库。这些都已列入 Scope In。 | 工作量边界清楚，执行中途不会意外扩大范围。 |
| cognitive burden | proxy | 契约用中文写成，结构清晰，RI 与 SC 一一对应；"与旧版一致"的对照点注明了旧版文件位置。 | 执行者和用户都不必回翻对话。 |
| actual human participation | proxy | 用户的裁定和"开始任务吧"由控制方逐字转交，评审者没有直接看到对话，也无法确认用户是否看过 revision 4。 | 本评审不能替代用户的裁定。revision 4 已没有偏离用户要求的假设，B-2 采用了与用户原话一致的修正，不需要用户再作决定。推送、PR、合并仍需用户另行授权。 |
