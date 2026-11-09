---
kind: rks-task-contract-review
contract_path: E:\Project\DNF\DNF-JP-86-Launcher\.rks-agent\tasks\gate-api-and-standalone-launcher\attempts\spec-003-standalone-launcher\TaskContract.md
contract_revision: 2
reviewer: independent general-purpose subagent (Opus 5.5)
selection_basis: 用户与项目策略未要求最强评审者，按风险选用称职的独立评审者；评审者未参与该子契约的建模、意图对齐或路由。
verdict: approved
---

# 子 TaskContract 评审：spec-003 共享启动库与单机启动器（revision 2）

## 权威来源集

- **父契约** `../../TaskContract.md` revision 4（根评审 approved）：
  - Source Request 中关于单机启动器的原话；
  - 补充约定：两个启动器只共用 Contracts 与启动参数拼装；
  - Scope In 中的单机部分，以及 SC-7、SC-8；
  - Assumptions 中"游戏启动后关闭窗口""地址沿用旧版规则"两条。
- **根 `multi-spec-map.md`**：Overall Direction；Spec Attempts 第 1、2 行（spec-001、spec-002 已封存）。
- **spec-002 `spec-result.md`**：mock 新增的 gate 状态码模式，以及接口约定文档的改写。
- **启动器仓 `Document/GameServer-Interface.md`**：第 2 节（绑定地址不带路径）、第 3.3 节（错误语义）。
- **旧版单机启动器**（`git show main:` 读取）：`LauncherViewModel.cs`、`LauncherConfiguration.cs`、`MainWindow.xaml.cs`、`App.xaml.cs`。
- **启动器仓当前分支**：
  - 联网版 `App.xaml.cs` 和 `Configuration/LauncherConfiguration.cs`：从游戏目录读 `Launcher.ini`，只接受唯一的 `BaseUrl`；
  - `Launching/GameLauncher.cs`：只依赖 Contracts；
  - `.gitignore`。
- **工作区现有客户端目录的 `Launcher.ini`**：都写的是 `BaseUrl=http://127.0.0.1:18080/`。

## 相对 revision 1 的核对

| 上轮意见 | revision 2 的处理 | 结论 |
|---|---|---|
| B-1 两个启动器共用"游戏目录/Launcher.ini" | Assumptions 新增：单机版与联网版不部署在同一游戏目录，两者的 `Launcher.ini` 内容互不兼容，并写明原因；单机版文档写明这一点。SC-6 的条件与证据都加上"文档写明部署边界" | 已解决。冲突已显式写成部署边界，并有可观察的验收证据；同时保留了用户说的"ini"和旧版的文件名 |
| N-1 两步登录流程 | Assumptions 新增"联调时请用户确认" | 已解决 |
| N-2 根路径 `/` | Scope In 写明"只有根路径 `/` 的地址视为不带路径，可以接受" | 已解决，与现有 ini 的写法兼容 |
| N-3 记住密码 | Scope In 写明同时保存账号和密码，保存方式沿用新版 | 已解决，与旧版一致 |
| N-4 `depends_on` | 不改。按 Multi Spec 规则，只列尚未完成的外部前置；已封存的子 Spec 不列 | 可以接受。依赖关系已写在 Current Situation 和 map 中，不影响路由 |

revision 2 全文已逐段读过。除上表各项外，其余内容与 revision 1 相同。

## 两条取舍的忠实度（维持上轮结论）

- **两步登录流程**：忠实于用户原话。
  - "给予新版启动器"定的是界面与交互的底子；"除此之外……一致"中的"此"指直链 gate、不判断版本、ini 配 token 这几点，"一致"要求的是功能集合不变。
  - 两步流程没有增减任何功能，父 SC-8 也把各项功能分开列出。
  - 这个流程改变了旧版用户的操作习惯，revision 2 已安排在联调时请用户确认。
- **地址不允许带路径**：这是 gate 约定（接口约定第 2 节）带来的必要收窄。
  - 这条约定由用户"统一放到 `/api/gate/` 下"的裁定派生而来。
  - 根路径 `/` 的写法仍然接受，现有客户端目录里的写法不受影响。

## 实质意图的处置核对

| 意图 | 处置 | 结论 |
|---|---|---|
| RI-6 | in_scope，落在子 SC-2～SC-5 | 成立 |
| RI-7 | in_scope，落在子 SC-1、SC-6 和 Constraints | 成立；隔离的验收缺口已由 SC-6 补齐 |
| RI-1、2、3、5、9、10 | preserved_upstream，由已封存的 spec-001 交付，父契约持有 | 合规 |
| RI-4 | preserved_upstream，由已封存的 spec-002 交付（map 第 2 行），父契约持有 | 合规 |
| RI-8 | not_applicable，依据父契约 Scope Out | 成立 |
| RI-11 | in_scope，落在 Constraints 和 SC-6 | 成立 |

每条实质意图都只出现一次，没有 `unresolved` 行。

## Scope Out 交叉核对

- 联调、一键包写入 token：与父契约 Scope Out 一致。
- 安装包、自更新、引导器：与父契约"不包含更新、自更新"一致；安装包和引导器父契约本来就没有要求。
- 联网版改动（抽库除外）：与父 SC-7"联网版行为不变"一致。

未发现静默排除或范围偷换。

## 授权核对

本子任务的 Scope In 只涉及启动器任务分支上的本地提交，以及在本地运行单机版和 mock 服务端，都在父契约 Authorization 的范围内。

## 非阻塞意见

- Goal 第 2 条"与联网版互不干扰"所列的标识里没有部署边界，但这一点已经在 Assumptions 和 SC-6 中写明，不影响验收。如果想让 Goal 与 SC-6 的文字一一对应，可以顺带补一句。

## 五维评估

| 维度 | 证据性质 | 证据 | 影响 |
|---|---|---|---|
| quality | proxy | 已逐条对照父契约 revision 4、map、spec-002 结果与接口约定。新旧两版的 ini 读取与解析规则、`GameLauncher` 的依赖、现有 ini 的写法，都是直接核对的（observed 子证据）。上轮的阻塞问题与 N-1～N-3 均已修正。 | 子契约完整承接父 SC-7、SC-8，可以进入子 Spec。 |
| efficiency | proxy | 依赖的两个子 Spec 已封存，mock 已具备 gate 各状态码模式，界面以新版为底复制。 | 可以直接推进。 |
| cost | proxy | 按现状规模估算：新增一个共享库和一个 WPF + Blazor 项目，迁移启动参数拼装的测试，新增配置、客户端与 Shell 测试，再做一次实际运行。 | 这是三个子 Spec 中工作量最大的一个，但边界清楚，安装包与引导器已排除在外。 |
| cognitive burden | proxy | 契约用中文写成，结构清晰；各项取舍写在 Assumptions 中并附理由，对照点指向旧版文件。 | 执行者不必回头翻对话，也不需要临场做判断。 |
| actual human participation | proxy | 用户的裁定与"开始任务吧"由控制方逐字转交，评审者没有直接看到对话；子契约由控制方拆分，用户没有直接审阅过。两步登录流程已安排在联调时请用户确认。 | 本评审不替代用户裁定。联调时需要用户实际确认两步登录流程。 |
