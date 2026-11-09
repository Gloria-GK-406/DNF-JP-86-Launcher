---
kind: rks-verification
decision: pass
contract: ../TaskContract.md (revision 2)
head: 1c0f3e3
verified_at: 2026-11-09
---

# 完成验证

**结论**：在分支 `task/launcher-gateway-update-loop` 的 `1c0f3e3` 上，TaskContract 的 SC-1 至 SC-12 都有当前证据支持。完整结果评审第 2 轮为 approved（`../reviews/change-review.md`）。

## 本次重新运行的检查

| 检查 | 结果 | 证据 |
|---|---|---|
| `dotnet build DNF-JP-86-Launcher.slnx --no-incremental` | 退出码 0，0 警告 0 错误 | `build.log` |
| `dotnet test DNF-JP-86-Launcher.slnx` | 退出码 0；Gateway.Tests 328、Dfo.Launcher.Tests 163、Updates.Tests 688，全部通过，0 失败 0 跳过 | `test.log`、`trx/` |
| 不引用服务端仓、不跟踪敏感文件（`Launcher.ini`、偏好、密钥、数据库、`artifacts/`） | 都没有 | `constraints.txt` |
| 工作区状态 | HEAD `1c0f3e3`，检查时无未提交改动 | `head.txt` |

## 逐条成功条件

| SC | 结论 | 决定性证据 |
|---|---|---|
| SC-1 网关公开 API | 满足 | Gateway.Tests 的决策表（40 种组合）与转发测试（`test.log`）；e2e A-01 至 A-05、A-09（`../evidence/e2e/run.md`） |
| SC-2 绑定、轮询、PVF 兜底 | 满足 | Gateway.Tests 的绑定、轮询、新鲜度测试；e2e A-05、A-09（含 9.3 修复后的复验） |
| SC-3 后台页面 | 满足 | `../evidence/admin-ui/checks.md` 与 33 张截图；e2e C-01 至 C-09 中 8 步通过。C-05 的大小单位不一致不属于 SC-3 的要求，已列为待用户裁定（设计稿第 13 节待定项 5） |
| SC-4 接口约定文档与联调 | 满足 | `Document/GameServer-Interface.md`；mock 与网关的联调测试；e2e A-02 |
| SC-5 发布工具与签名 | 满足 | Updates.Tests 中的 ReleaseTool 与签名篡改测试；安装包地址规则已在三处统一（remediation 1）；e2e 全程使用发布工具产物 |
| SC-6 内容更新 | 满足 | Updates.Tests 中的检查、差异、下载、应用、路径防护、应用记录测试；e2e A-04、A-08、A-10、A-11、B-01 至 B-04 |
| SC-7 检查并修复 | 满足 | Updates.Tests 中的修复测试；e2e A-07 |
| SC-8 `Script.pvf` 启动校验 | 满足 | Updates.Tests 的 PVF 用例；e2e A-06 |
| SC-9 启动器自更新与回退 | 满足 | Updates.Tests 中的 SelfUpdate 与 BootstrapDecision 测试；e2e A-12（强制更新，引导器随包更新）、A-13（真实进程，连续失败 2 次后回退） |
| SC-10 启动器经网关形成闭环 | 满足 | Dfo.Launcher.Tests 163 个（含 preview 8 个场景、开始游戏前重查）；`../evidence/launcher-ui/`；e2e A-02（假 `DNF.exe` 记录到的参数） |
| SC-11 本地环境与 e2e | 满足 | `Tool/e2e/`；`Document/LauncherV2-E2E.md`；`../evidence/e2e/run.md`：15 个场景中 14 个通过，C-05 如实记为不通过并列为已知问题，符合 RQ-055 |
| SC-12 构建、测试与设计稿 | 满足 | 本次 `build.log`、`test.log`；设计稿第 12.1、13、14、15 节 |

## 交付时需告知用户的事项（不影响以上结论）

- **待用户裁定**（设计稿第 13 节）：
  - 待定项 4：坏的启动器版本会触发"回退后再次被强制更新"的循环；
  - 待定项 5：后台与启动器的大小单位不一致（C-05）；
  - 待定项 6：网关还没有游戏版本，或构建没有注入公钥时，不能开始游戏。
- **N-1**：第 13 节写的是"只有检查并修复才计算本地文件哈希"，但正常更新时，对大小相同的待下载文件和来自应用记录的删除项也会计算哈希（设计稿 14.3）。结果没有变化，交付时需点明。
- **已知问题**：
  - E2：资讯区不随进度区的"重试"重新加载；
  - E4：显示的文件数偏多；
  - 文件与目录互相转换时会出错；
  - 引导器的残留风险；
  - 部署事项（设计稿第 15 节）。
- **事故**：TASK-13 执行期间误结束了用户的 11 个 `msedge.exe` 进程，已修复，并已写入记忆。
