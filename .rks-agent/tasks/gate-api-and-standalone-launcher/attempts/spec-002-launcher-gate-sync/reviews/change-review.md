---
kind: rks-review
verdict: approved
round: 2
target: d18ebee (task/gate-api-and-standalone-launcher)
baseline: 6ac9644
scope: complete change (spec-002-launcher-gate-sync, sdd-lite review stage)
criteria: reviewing-work / Code + Deliverable
---

# spec-002 整体结果评审（第 2 轮）

## 评审对象与依据

- 目标：启动器仓 `6ac9644..d18ebee`，即实现提交 `b2fe5e0` 加修正提交 `d18ebee`（remediation-1）。受评的 `Launcher`、`Tool`、`Document` 下没有未提交的改动。
- 依据与第 1 轮相同：
  - `TaskContract.md`（revision 1）、`spec.md`、`routing-decision.md`、`evidence/e2e-run.md`；
  - 根 map 的 Overall Direction；
  - 服务端 `feature/304-gate-api`（`e7a6e5a27`）的 `Document/GateApi.md`，以及 `Dfo.Server.HttpApi` 中的 gate 中间件与端点。
- 本轮做法：
  - 重新审第 1 轮的两项阻断（F1、F2）；
  - 检查修正有没有带来直接回归；
  - 核对已处理的非阻断项。
  - 第 1 轮中没有变化的结论沿用原证据，不再复述。

## 本人运行的检查（第 2 轮）

| 检查 | 结果 |
|---|---|
| `dotnet build DNF-JP-86-Launcher.slnx --no-incremental` | 0 警告 0 错误（只用时约 2.4 秒，偏快，零警告以完成验证为准） |
| `dotnet test Launcher/Dfo.Launcher.Gateway.Tests` | 341/341 通过（第 1 轮为 338，新增 3 个） |
| `dotnet test Launcher/Dfo.Launcher.Updates.Tests` | 692/692 通过（第 1 轮为 691，新增 1 个） |
| AC-001 搜索：`git grep -n -E "internal/v1\|api/launcher/v1" HEAD -- ':!.rks-agent' ':!artifacts'` | 只剩 `Document/LauncherAuthRunbook.md:3` 的失效说明 |
| `d18ebee` 中 8 个文件的 BOM 与 CRLF | 都没变：md、cs 无 BOM 加 CRLF，`E2eApi.ps1` 为 UTF-8 BOM 加 CRLF（`LauncherV2-Design.md` 末行原本就没有换行，没有改动） |

## 第 1 轮阻断的复审

### F1（AC-002 缺超时用例）：已解决

- 新增用例 `FreshnessAndProbeTests.StatusTimeoutIsUnreachable`：
  - 用 `ScriptedServer` 让请求挂起，直到连接中止，宿主的 `ServerTimeoutSeconds` 为 3；
  - 断言 `Outcome == Unreachable`、`Detail == "超时（3 秒）。"`，并断言轮询分类为 `ServerHealth.Unreachable`。
  - 这个用例能区分对错：如果超时被改判为别的类别或换了原因文本，测试会失败。
- 另外新增 `OtherServerErrorsAreNotAServer(500/502)`，断言结果为 `http 500`、`http 502`。这补上了第 1 轮非阻断第 5 条，证明新的 `switch` 不会吞掉其他 5xx。
- 至此，AC-002 列出的 401、429、404、503、其他状态码、连接失败、超时都有断言分类与原因的用例。

### F2（设计稿保留旧方案、14.1 表过时）：已解决

- `LauncherV2-Design.md:73` 改为 gate 口径：凭 token 访问，不设网关专用端口；只用网关时可以只对网关开放，有单机启动器直连时按它所在的网络开放。这与 GateApi.md 的"端口暴露"一节一致，也与同文第 4.3 节和第 10 节不再矛盾。
- 第 14.1 节"状态接口的判定"补上了 401/429 判为 token 被拒、404 判为未启用 gate 或地址不对、503 判为未就绪，三者轮询时都判为无效。
- 第 14.1 节"失败原因"补上了三条新原因短句，与 `ServerProbeResult` 中的常量逐字一致。
- 我在 `Document`、`Launcher`、`Tool` 中搜索"只对网关开放"的旧口径，已没有残留。

## 修正带来的变化与回归检查

- **mock 的 `NotReady` 改为先认证。**
  - 状态接口：先判 `Unauthorized` 模式或 token 错误，返回 401；之后才返回 503。
  - register、login 共用的 `Reject`：顺序相同，在 401 之后、请求体校验之前返回 503。
  - 这与服务端的顺序一致：`GateAuthenticationMiddleware` 先认证，`GateEndpoints` 后判就绪。
  - 新增 `NotReadyModeAuthenticatesFirst` 断言错误 token 时，状态接口和 login 都返回 401。
  - 原有的 `GateRefusalModesAnswerAllThreeEndpoints`（带正确 token）仍断言三个端点都是 503 `service_unavailable`，网关对 mock 的联调用例（`GateRefusalsAreClassified`、`PollingGateRefusalsAreInvalidWithTheirReason`、`GateRefusalsReportTheirStatus`）都通过。
  - `RateLimited` 和 `GateDisabled` 仍在认证之前返回：
    - `GateDisabled` 与服务端一致：未配置 token 时直接 404。
    - `RateLimited` 的作用是模拟"网关持有的 token 已被限流"，对正确 token 也返回 429，服务端则对有效 token 一律放行。这只是 mock 的简化，枚举注释写明了用途，不影响网关的分类。
- **token 被拒的绑定提示改为 `{Detail}。`。** 改后提示为 `token 被拒（401）。` 或 `token 被拒（429，失败次数过多）。`，不再写死 401，也没有重复。`GateRefusalsReportTheirStatus` 断言的错误码和状态码文本仍然成立。后台页面直接显示 `err.message`，不受影响。
- **文档与脚本中的列表已更新。**
  - `LauncherV2-E2E.md:179` 的 mock 模式补全为 7 个，与 `E2eApi.ps1` 的 `ValidateSet` 一致；
  - `E2eApi.ps1:139` 的注释补上了 `server_not_ready`。
- **旧手册第 3 步去掉了代码块**，只留一行说明。这一节已经有文首的失效说明，处理方式合理。

## 结论

第 1 轮的两项阻断都已解决，修正没有带来回归，范围仍在 Spec 内：没有改 `/api/launcher/v2/*`、`Dfo.Launcher` 界面和服务端仓。代码与文档都和服务端 GateApi.md 一致。在本评审范围内没有未解决的阻断缺陷。

## 遗留事项（不阻断，交给完成验证）

- **e2e 取证基线**：`evidence/e2e-run.md` 是在 `6ac9644` 加未提交改动上跑的，早于 `d18ebee`。`d18ebee` 改了 mock 的 `NotReady` 检查顺序和绑定提示文本，所以完成验证时需要在最终提交上复跑 `Tool/e2e`，才能作为 AC-005 的有效证据。协调方也已计划这样做。
- **整体测试**：AC-006 要求的 `dotnet test DNF-JP-86-Launcher.slnx` 整体测试，本轮没有运行。
- **Spec 已接受的风险**：网关原样转发服务端的 401/429，玩家看到的是通用错误。这一条维持不变。

本评审通过不代表完成验证已经完成。
