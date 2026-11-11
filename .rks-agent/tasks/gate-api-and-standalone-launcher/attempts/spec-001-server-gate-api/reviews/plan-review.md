---
kind: rks-review
verdict: approved
---

# Plan 评审：spec-001 服务端 gate API 与退役旧登录接口（复审）

- **目标**：`attempts/spec-001-server-gate-api/plan.md` 第 3 版（`mode: task-units`，`state: ready`）。上一轮评审的对象是第 2 版，结论为 changes_required（bounded，plan），本文件覆盖那一轮。
- **顺带核对**：`spec.md` 中 RQ-012 新增的说明 A-1。
- **阶段**：Governed 流程 plan-review。评审者独立于 Spec、Plan 和挑战集的作者。
- **适用准则**：reviewing-work `references/plan.md`，按 task-units 高层 Plan 的分辨率评审。
- **治理依据**：`spec.md`（含 A-1）、`TaskContract.md`（revision 2）、`reviews/spec-review.md`。
- **挑战集**：`reviews/plan-challenges.md`，未重新生成。本轮修正没有改变中心方案和风险基础，沿用上轮的裁定，只更新受影响的条目。
- **对照代码**：`E:\Project\DNF\DNF-JP-86-Server-gate` @ `a60a0a4`，与上轮相同，上轮核对过的证据按引用保留。本轮只读代码，没有运行构建或测试。
- **复审范围**：
  - 上轮阻断发现 F-1、F-2、F-3 的修正；
  - 这些修正是否引入回归；
  - A-1 是否改变 Spec 的验收语义。

## 结论

**approved**。三项阻断发现都已解决，修正没有引入新的阻断问题。

A-1 是对 RQ-012 的收窄性澄清，没有改变任何 AC 的验收语义。处置见下文"A-1 核对"。可以进入 TASK-01。

## 上轮发现的处理

### F-1（已解决）

迁移表现在这样替代 bootstrap 探针：

| 调用方 | 新探针 |
|---|---|
| `EndToEndHostHarness` | 带 token 的 `POST /api/gate/v1/login {}` |
| `ComponentLifecycleTests`、`LauncherHttpHostStartupTests` 中运行游戏服务的用例 | 同上，`login {}` |
| 只开 HTTP 的用例 | `register {}` |
| `CharacterizationHost` | 先确认有没有 PVF，再选探针 |

核对结果：
- **`login {}` 的就绪语义成立。** `LoginAsync` 先检查 `HttpApiReadiness` 和 `IGameServerReadiness`，两者都满足才读请求体。`{}` 缺 `LoginId`，`ReadCredentialsAsync` 返回 null，于是返回 400。整个过程不进执行器，不调用凭据读取器，也不依赖 PVF。
- **请求带有效 token，不进限流计数。** 不会干扰 AC-004 的用例。
- **`ComponentLifecycleTests` 的两种组合各有正确探针。**
  - `(true, false)` 用 `register {}`：只看 HTTP 就绪，返回 400；
  - `(true, true)` 用 `login {}`：两个就绪标志都满足，返回 400。
  - 两者都不受"本机无 PVF"影响。
- **`CharacterizationHost` 两种选择都可行。** 它在缺 PVF 时直接抛异常（`CharacterizationHost.cs:64-65`），能运行就一定有 PVF。

### F-2（已解决）

Plan 写明不复用 `ChannelListenerOptions`，理由是无效值记为 0、没有默认值，与 `server-info` 口径不同，复用会违反 RQ-007 和 RQ-015。`ServerRuntimeInfo` 保持现有口径：只取合法值，没有值时默认 `[10011]`。TASK-02 还会补一条默认配置下 `gamePorts` 的回归用例，现有测试没有覆盖的默认值从此有了保护。修正充分且适度。

### F-3（已解决）

迁移表新增 `Tool/GameplayLoad/HostProcess.cs` 和 `Tool/WireSmoke/capture.py`，就绪探针改为轮询 status。核对确认，两个工具都必须有真实 PVF：

- GameplayLoad：`Program.cs:68` 在找不到 PVF 时抛异常，`HostProcess.cs:95` 把 PVF 路径传给 Host；
- WireSmoke：`capture.py:57,64,119-130` 会把 PVF 路径交给 Host。

因此用 status 合理，也符合 A-1。

## A-1 核对

**改动**：RQ-012 原写"需要游戏服务也就绪的场景，用 status"，现改为：

- 需要游戏服务就绪、并且确有 PVF 的场景，用 status；
- 不保证有 PVF 的测试，用 gate login 的就绪行为；
- 附理由：RQ-008 规定没有 PVF 摘要时 status 恒为 503。

**是否改变验收语义：没有。**

- RQ-012 的上位要求"改用一个等价的、带 token 的检查"没有变；A-1 只是在这条要求之下修正了一条具体指引，原指引与 RQ-008 在无 PVF 环境里互相矛盾。
- AC-001～AC-016 没有一条以探针选择为验收对象。与之相关的 AC-009、AC-011、AC-014 的判据和证据（EV-001～EV-005）都没有变化。
- RQ-008 的 503 语义、AC-008 的三种 503 情形都保持原样。A-1 只是承认这一语义的后果，没有放宽它。
- 改动没有新增范围，没有放宽任何对外接口，也没有触及启动器仓的约定（map 的共享约定）。

**是否需要独立复审：不需要另走一轮完整的 spec-review。**

- 改动是对单条要求内部的澄清，消除了它与另一条要求的冲突，验收面没有变化。
- 本次复审已经由独立评审者读过改动后的原文，并对照代码核实了成立依据（login 的就绪检查顺序、两个工具都必须有 PVF）。
- 建议控制者在 Spec 或任务记录中留一笔修正记录，写明 A-1 的改动日期、原因（plan-review F-1）和"验收语义不变、已在 plan-review 复审中核对"。

如果本 Governed profile 规定"已批准的 Spec 任何改动都要过 spec-review 门"，由控制者按 profile 执行。本评审的判断是：按内容不需要。

另注：RQ-012 这一行仍是单个表格行，没有引入上轮 spec-review N-1 那样的表格断行问题。

## 非阻断观察（Task Unit 细化时注意）

- **N-1（新增）**：迁移表把 login 和 register 探针的终止条件写成"直到返回非 503"。harness 自己的 token 如果接错，探针会在 401 时提前结束，后面的用例再以较难理解的方式失败。建议细化时把终止条件写成"等到 400"，其他非 503 状态立即报错。
- **N-2（沿用）**：AC-001 写的 `--contentRoot` 不影响 `ServerConfiguration.Load` 的配置读取位置（它固定 `SetBasePath(AppContext.BaseDirectory)`）。应选 Plan 自带的另两条路：复制一份构建产物，或者在 bin 目录写入唯一命名的文件并在用后清理。
- **N-3（沿用）**：`HttpApiPipelineTests.ApiHarness` 没有注册 `TimeProvider`。TASK-01 需要在 `HttpApiModule` 中 `TryAddSingleton(TimeProvider.System)`，或在 harness 里补注册。
- **N-4（沿用）**：AC-008 的"返回 null"用例在 TASK-02 中明确写出。`pvfSha256` 非 64 位十六进制的情况只影响测试替身。
- **N-5（沿用）**：`GateAdminAddress` 出现多个值时的取舍，可以在 TASK-02 中顺手定下来；目前只有一个注册点。
- **N-6（残留风险）**：LauncherAuth 和 GmWeb 都关闭时，不会执行 token 校验，不合法的 token 也不会让 Host 启动失败。此时 token 不起作用，没有实际后果。

## 挑战裁定（更新）

| ID | 原风险 | 裁定 | 修正是否充分、适度 |
|---|---|---|---|
| CH-1 | high | confirmed | 充分。status 在 PVF 摘要为 null、空串或抛异常时返回 503；它与测试探针之间的冲突（上轮 F-1）已由 login/register 探针和 A-1 解决。 |
| CH-2 | high | confirmed | 充分且适度。选了子进程路径；配置目录的选法见 N-2。 |
| CH-3 | low | confirmed | 充分。拆分已调整；bootstrap 替代逐个列出，覆盖测试与工具；两处语义改写已标出。 |
| CH-4 | low | confirmed | 充分。遗留 `TimeProvider` 注册的同类问题，见 N-3。 |
| CH-5 | low | confirmed | 充分。startedAt 在 Host 启动时取值；`GateAdminAddress` 不走 `IHttpApiFeature` 的理由成立；`ServerRuntimeInfo` 已写明不复用 `ChannelListenerOptions` 的理由，并补了回归用例。 |
| CH-6 | low | confirmed | 充分且适度。 |

## 覆盖与依赖

上轮的核对结论不变：
- RQ-001～RQ-015 全部落到单元；
- 迁移清单覆盖 EV-004 范围内的全部 9 个测试文件和 2 个工具；
- 五个单元依次依赖，各自能单独构建并通过测试。

本轮修正只改动了迁移表和 `ServerRuntimeInfo` 的说明，单元边界和依赖都没有变。下一个单元是 TASK-01。
