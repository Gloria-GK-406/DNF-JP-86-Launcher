---
kind: rks-task-contract-review
contract_path: E:\Project\DNF\DNF-JP-86-Launcher\.rks-agent\tasks\gate-api-and-standalone-launcher\attempts\spec-002-launcher-gate-sync\TaskContract.md
contract_revision: 1
reviewer: independent general-purpose subagent (Opus 5.5)
selection_basis: 用户与项目策略未要求最强评审者，按风险选用称职的独立评审者；评审者未参与该子契约的建模、意图对齐或路由。
verdict: approved
---

# 子 TaskContract 评审：spec-002 启动器仓同步 gate 约定（revision 1）

## 权威来源集

- 父契约 `../../TaskContract.md`：revision 4，根评审 approved，其中转录了用户 2026-11-09 的逐字原话。
- 根 `multi-spec-map.md`：
  - Overall Direction，包括新增的"调用方按 `GateApi.md` 状态表处理"一条，来源为 spec-001 CH-1；
  - Spec Attempts 第 1 行：spec-001 completed，启动器仓 seal `e6f6631`，服务端 `e7a6e5a27`。
- spec-001 的 `spec-result.md`：交付内容、偏离说明、遗留风险，以及交给后续子 Spec 的约定。
- 服务端约定 `E:\Project\DNF\DNF-JP-86-Server-gate\Document\GateApi.md`：端点、认证表、status 字段、"调用方如何解读 status 结果"表、端口暴露口径。
- 启动器仓现状：
  - 当前分支 `task/gate-api-and-standalone-launcher`，HEAD `55ad3fb`。
  - 排除 `.rks-agent/**` 后，共 14 个文件、34 处引用 `internal/v1` 或 `api/launcher/v1`。
  - `GameServerClient.cs` 只把 401 单独分类，其余非 200 一律判为 `NotAServer`。
  - `MockGameServer.cs` 支持 `healthy`、`unauthorized`、`invalid`、`down` 四种模式。
  - 联网版 `LauncherShell.cs` 对转发回来的登录错误，只按 `invalid_credentials` 区分提示。
- 启动器仓 `AGENTS.md`、`README.md`，用户既有偏好，用户记忆中"脚本只结束自己的进程"一条。

## 与父契约的对应

| 父 SC-6 的要求 | 子契约位置 | 结论 |
|---|---|---|
| 网关使用 `api/gate/v1/status` | 子 SC-1 | 承接 |
| mock 实现 gate API，含 token 与两种 401 | 子 SC-3，另加"未配置 token 时返回 404" | 承接，且比父契约更具体 |
| 接口约定文档与设计稿已更新 | 子 SC-4 | 承接 |
| e2e 环境脚本能起好环境，status 为 ready，经网关能登录 | 子 SC-4，另加注册 | 承接 |
| 父 Constraints：网关现有行为不得被破坏，现有测试全部通过 | 子 Constraints、子 SC-5 | 承接 |

map 的 Overall Direction 要求网关按 `GateApi.md` 改正状态分类。子 SC-2 落实了这一条：401 与 429 都算 token 错误，404 与 503 各给出可区分的原因。分类与 `GateApi.md` 状态表一致。

`contributes_to: [SC-6]` 与 map 一致。

## 实质意图的处置核对

| 意图 | 处置 | 结论 |
|---|---|---|
| RI-4 网关一侧的约定同步 | in_scope，对应子 SC-1～SC-4 | 成立 |
| RI-1、RI-2、RI-3、RI-5、RI-9、RI-10 | preserved_upstream，由已封存的 spec-001 交付，父契约仍持有 | 合规。父契约 revision 4 仍在生效，是负责方；这些意图的交付证据在 map 第 1 行与 spec-001 `spec-result.md`；本子任务只使用其约定，没有拿它们冲抵自己的产出。 |
| RI-6、RI-7 | preserved_upstream，由父 SC-7、SC-8 / spec-003 承担 | 合规。map 的 Overall Direction 已分配给 spec-003，Scope Out 明确排除 |
| RI-8 联调 | not_applicable，依据父契约 Scope Out | 成立 |
| RI-11 启动器仓政策与界面偏好 | in_scope，对应 Constraints | 成立。token 不进仓库、提示不加解释性文字都已写明 |

每条实质意图只出现一次，没有 `unresolved` 行。

## Scope Out 交叉核对

| Scope Out 项 | 依据 | 结论 |
|---|---|---|
| 单机启动器与共享启动库 | spec-003 | 合规 |
| 与真实服务端联调 | 父契约 Scope Out | 合规 |
| 网关侧按玩家 IP 的登录限流 | 父契约 Scope Out | 合规 |
| 网关公开 API `/api/launcher/v2/*` | 父契约没有要求改动；`GateApi.md` 也只约束网关到服务端这一段 | 合规 |

没有发现静默排除或范围偷换。

## 授权核对

本子任务的 Scope In 只涉及启动器任务分支上的本地提交，以及 e2e 环境的启停，都在父契约 Authorization 的范围内。e2e 进程的结束限定为本环境自己启动、且已核实身份的进程，符合用户记忆中"脚本只结束自己的进程"的要求。

## 非阻塞意见

- **N-1 SC-1 的搜索口径与 Scope In 中"加失效说明"的选项不一致。**
  - `Document/LauncherAuthRunbook.md` 有 1 处旧路径，README 称它"保留历史流程"。如果选择"加失效说明"而不改写，旧路径仍会留在文中，与 SC-1 "排除历史任务资料后结果为空"冲突。
  - `Document/prototype/gateway-admin.html` 有 2 处旧路径，是否属于"设计稿"也没有写明。
  - 建议在 Spec 中写死排除清单：保留为历史的运行手册单列排除，原型页明确归入"要改"或"要排除"。这与 spec-001 处理 SC-4 的方式一致。
- **N-2 转发登录时遇到 token 失败。**
  - 网关原样转发服务端响应，联网版 `LauncherShell` 只区分 `invalid_credentials`。网关 token 失效（例如轮换后尚未重新绑定）的那段时间里，转发的登录可能拿到 401 `unauthorized` 或 429，玩家只会看到通用错误。
  - 网关只在服务端健康时才转发，所以这是窄窗口。子契约把网关公开 API 和其他现有行为列为不变，这样处理可以接受。
  - 建议在 Spec 中写明"保持现状"是有意的选择，或把它列为遗留风险，避免执行时被当作遗漏顺手修改。
- **N-3 `depends_on: []`。** spec-002 实际依赖 spec-001 落定的约定。spec-001 已封存，依赖已满足，所以不阻塞。写成 `depends_on: [spec-001]` 更准确。
- **N-4 mock 的状态模式。** 子 SC-3 要求 mock 支持未配置 token 时返回 404。SC-2 要覆盖 429 与 503 两种分类，可以用 Gateway.Tests 的 `ScriptedServers` 构造；如果希望 e2e 也能手动演示，可顺带给 mock 增加相应模式。这属于机制选择，留给 Spec 决定。

## 五维评估

| 维度 | 证据性质 | 证据 | 影响 |
|---|---|---|---|
| quality | proxy | 逐条对照了父契约 revision 4、map、spec-001 结果、`GateApi.md` 状态表。启动器仓的现状是直接核对的，属于 observed 子证据：旧路径分布、网关状态分类、mock 模式、联网版错误处理。父 SC-6 与 CH-1 的改正都已落到子 SC。 | 子契约完整承接父契约中启动器仓约定同步的部分，可以进入子 Spec。N-1 若不在 Spec 中写死，验收时会对搜索结果产生争议。 |
| efficiency | proxy | 范围限于启动器仓的约定、网关分类、mock、文档和一次 e2e 运行；依赖的 spec-001 已封存。 | 可以直接推进，不需要再与服务端仓来回协调。 |
| cost | proxy | 按现状规模估算：14 个文件、34 处旧路径需改，网关分类需改并补测试，另需一次 e2e 运行。 | 工作量小，边界清楚。 |
| cognitive burden | proxy | 约定的权威来源只有一个（`GateApi.md`），子 SC 与父 SC-6 一一对应，中文书写。 | 执行者不必回翻服务端代码；N-1、N-2 在 Spec 中写明后，可以避免执行时临场判断。 |
| actual human participation | proxy | 用户的裁定和"开始任务吧"由控制方逐字转交，评审者没有直接看到对话；子契约由控制方拆分，用户没有直接审阅过。 | 本评审不能替代用户的裁定。本子任务不涉及推送或 PR，用户真正参与要到联调阶段。 |
