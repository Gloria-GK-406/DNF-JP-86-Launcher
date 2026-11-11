---
kind: rks-task-contract-review
contract_path: E:\Project\DNF\DNF-JP-86-Launcher\.rks-agent\tasks\gate-api-and-standalone-launcher\attempts\spec-001-server-gate-api\TaskContract.md
contract_revision: 2
reviewer: independent general-purpose subagent (Opus 5.5)
selection_basis: 用户与项目策略未要求最强评审者，按风险选用称职的独立评审者；评审者未参与该子契约的建模、意图对齐或路由。
verdict: approved
---

# 子 TaskContract 评审：spec-001 服务端 gate API 与退役旧登录接口（revision 2）

## 权威来源集

- 父契约 `../../TaskContract.md`：revision 4，根评审 approved，绑定 revision 4；其中转录了用户 2026-11-09 的逐字原话。
- 根 `multi-spec-map.md`：Multi-Spec Boundary、Overall Direction、Success Condition Progress。
- 根 `routing-decision.md`：跨仓库适配一节。
- 服务端仓 `AGENTS.md`、`Document/FeatureDevelopment.md`。
- 服务端功能 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`：分支 `feature/304-gate-api`，HEAD `a60a0a4`（0.2.13）。
- 启动器仓 `Document/GameServer-Interface.md` 第 3.1 节和第 3.3 节。

## 相对 revision 1 的核对

| 上轮意见 | revision 2 的处理 | 结论 |
|---|---|---|
| B-1：RI-10 在 Constraints 中没有落点 | Constraints 第 1 条恢复为"按 `FeatureDevelopment.md` 第 1～3 步进行"，写明实现前读 `Architecture.md`、`ArchitectureReview.md` 及涉及的专项文档、方案说明职责归属与复用点、止于自动验证通过的功能分支 | 已解决 |
| N-1：三条 preserved_upstream 合在一行 | 拆成三行，各自写明承担的 spec 和对应的父 SC | 已解决 |
| N-2：子 SC 与父 SC 编号不一致 | SC 表前加了对应关系说明 | 已解决 |
| N-3：未配置 token 时返回哪个状态码 | 不改，留到 Spec 定 | 可接受。接口约定第 3.3 节把 404 和 5xx 都判为"不是合法的服务端"，选哪个都不影响网关的判定；这属于机制选择，留给 Spec 符合"重结果轻机制"。前提是 Spec 必须写定一个状态码，供测试断言。 |
| N-4：用户测试记录的位置 | 留到联调阶段 | 可接受。用户实机测试本来就在本子任务的 Scope Out 里 |

逐段读过 revision 2 全文，除上表各项外，其余内容与 revision 1 相同。

## 实质意图的处置核对

| 意图 | 处置 | 结论 |
|---|---|---|
| RI-1、RI-2、RI-3、RI-5 | in_scope，对应子 SC-1～SC-4 | 成立 |
| RI-9 | in_scope，对应子 SC-6（父 SC-9） | 成立 |
| RI-10 | in_scope，对应 Constraints 第 1 条 | 成立 |
| RI-4 | preserved_upstream，由父 SC-6 / spec-002 承担 | 合规 |
| RI-6 | preserved_upstream，由父 SC-8 / spec-003 承担 | 合规 |
| RI-7 | preserved_upstream，由父 SC-7、SC-8 及父 Constraints / spec-003 承担 | 合规 |
| RI-8 | not_applicable，依据父契约 Scope Out | 成立 |
| RI-11 | 未列 | 合理的窄化：本子任务不改启动器仓，也没有界面；"token 不进仓库"已写入 Constraints |

### preserved_upstream 合规性

- 三条都指向同一个仍有效的上级：父契约 revision 4 已通过评审，这三条在父契约中是 in_scope。
- 承担它们的 spec-002、spec-003 已在 map 的 Overall Direction 和 SC 进度表中登记。
- 子契约的 `contributes_to` 不含父 SC-6、SC-7、SC-8，Scope Out 也排除了启动器仓的任何改动，所以没有拿这三条去冲抵本子任务自己的产出。
- RI-4 的服务端一侧（状态字段对齐第 3.1 节，`login` 前缀为 `/api/gate/v1`）留在本子任务的 Scope In 内，与上游的分工清楚。

## Scope Out 交叉核对

- 用户实机测试、推送、PR：与父契约的 Constraints 和 Requires Confirmation 一致。
- 注册开关、在线人数：与父契约的 Scope Out 一致。
- 启动器仓的改动：由 spec-002、spec-003 承担。
- 改写历史证据：与父 SC-4 一致。

未发现静默排除或范围偷换。

## 授权核对

本子任务的 Scope In 包括功能分支上的本地提交和编辑 issue #304，都在父契约 Authorization 的范围内。推送和 PR 在 Scope Out。Constraints 写明不停止、不改动用户正在运行的服务端进程。

## 非阻塞意见

- Spec 必须写定"未配置 token 时不可用"的具体状态码，并在测试里断言它，否则子 SC-1 中的这一项无法判定是否通过。
- `FeatureDevelopment.md` 第 2 步还要求方案说明验证方法和用户测试顺序。Spec 和 Plan 天然会覆盖验证方法；用户测试顺序可以在 Spec 中先列出来，联调时直接用。

## 五维评估

| 维度 | 证据性质 | 证据 | 影响 |
|---|---|---|---|
| quality | proxy | 已逐条对照父契约 revision 4、map、routing-decision、接口约定和服务端流程文档；worktree 的分支与基线是直接核对的（observed 子证据）。上轮的阻塞问题已修正。 | 子契约完整承接父契约中服务端的那部分意图与验收，可以进入子 Spec。 |
| efficiency | proxy | 服务端部分是独立 Spec，不依赖其他子任务，可以在功能分支上单独回滚。 | 可以作为第一个子 Spec 直接推进。 |
| cost | proxy | 按现状规模估算：约 9 个测试文件和 2 个 Tool 需要迁移，并补跑 GameplayLoad 与 WireSmoke，这些都已列入 Scope In。 | 工作量边界清楚。 |
| cognitive burden | proxy | 意图逐行列出，SC 与父 SC 的对应关系已写明。 | 根控制器回填进度时不需要自己换算编号。 |
| actual human participation | proxy | 用户的裁定和"开始任务吧"由控制方逐字转交，评审者没有直接看到对话；子契约由控制方拆分，用户没有直接审阅过。 | 本评审不能替代用户的裁定。用户实机测试和推送、PR 仍要由用户另行参与。 |
