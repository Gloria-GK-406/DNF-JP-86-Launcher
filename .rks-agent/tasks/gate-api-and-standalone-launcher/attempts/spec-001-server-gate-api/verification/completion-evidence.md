---
kind: rks-verification
decision: pass
contract: ../TaskContract.md (revision 2)
head: e7a6e5a27e8fb7048299797f52c19d3f2ef86db2
verified_at: 2026-11-09
---

# 完成验证：spec-001 服务端 gate API

**结论**：在服务端分支 `feature/304-gate-api` 的 `e7a6e5a27` 上，子契约 SC-1～SC-6 都有当前证据支持。漂移评审结果为 approved / aligned（`../reviews/drift-review.md`），终审结果为 approved（`../reviews/change-review.md`）。

## 本次重新运行的检查

| 检查 | 结果 | 证据 |
|---|---|---|
| `dotnet build Server/86JP.Server.slnx --no-incremental` | 0 警告，0 错误 | `build.log` |
| `dotnet test Server/86JP.Server.slnx`，不带 PVF | exit 0；9 个程序集，失败均为 0，跳过数与 TASK-03 相同 | `test.log` |
| Host.Tests 与 Networking.Tests，带 `PVF_ARCHIVE_PATH=E:/Project/DNF/DNFClient-A21-protocol/Script.pvf` | Host：242 通过，1 失败；Networking：200 通过，14 失败。PVF 用例中 status 与 server-info 的摘要一致性用例通过 | `test-pvf.log`、`pvf-failures-final.txt` |
| 主干 `a60a0a400` 上同一 PVF、同样两个程序集 | 失败用例集合与本分支完全相同（diff 为空），属于基线问题 | `baseline-main-pvf.log`、`pvf-failures-baseline-main.txt` |
| 工作区状态 | HEAD `e7a6e5a27`，检查时没有未提交改动 | `head.txt` |

## 逐条成功条件

| 子 SC | 结论 | 决定性证据 |
|---|---|---|
| SC-1 status、401、503、未配置时 404、环境变量优先 | 满足 | HttpApi.Tests 中的 `GateEndpointTests`、`GateAuthenticationTests`、`GateOptionsTests`；Host.Tests 中 `LauncherHttpHostStartupTests` 的 AC-001 子进程用例（另有变异测试证据，见 `../tasks/TASK-03.md`）；`test.log` |
| SC-2 register/login 与 v1 等价、凭 token 访问、明文 HTTP 放行、XFF 只对有效 token 采信 | 满足 | `HttpApiPipelineTests`（迁移后不弱化，见 TASK-03 快审）、`GateEndpointTests` |
| SC-3 按 IP 限流 | 满足 | `GateAuthenticationTests`（第 11 次返回 429、有效 token 放行、窗口边界、容量淘汰反例）；`GateEndpointTests` 端到端用例（含 `invalid_credentials` 不计数） |
| SC-4 删除 v1、无残留、工具实际运行 | 满足 | v1 返回 404 的用例；`../evidence/task-05/ev-004-search.txt` 搜索为空（两处 `RetiredPrefix` 已说明）；`../evidence/task-05/historical-scripts.md`；`../evidence/task-04/`（GameplayLoad 退出码 0；WireSmoke 的 gate 部分成功，退出码 1 由基线问题导致，见 spec-result） |
| SC-5 构建与测试通过；附录 B 已补 | 满足 | `build.log`、`test.log`；执行模型 spec 附录 A/B 的 diff（`2acaa00e3`）；`GmGameplayRouteTests` |
| SC-6 issue #304 | 满足 | `../evidence/task-05/ev-005-issue.md`、`issue-304-body-after.md` |

## 不影响结论、但需交付时告知的事项

见 `../spec-result.md` 的"偏离与说明"和"遗留风险"。
