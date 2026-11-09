---
kind: rks-verification
decision: pass
contract: ../TaskContract.md (revision 2)
head: 8d14404
verified_at: 2026-11-09
---

# 完成验证：spec-003 共享启动库与单机启动器

**结论**：在启动器仓 `task/gate-api-and-standalone-launcher` 的 `8d14404` 上，子 SC-1～SC-8 都有当前证据支持。评审结论：漂移评审 approved / aligned（`../reviews/drift-review.md`），终审第 2 轮 approved（`../reviews/change-review.md`）。

## 本次重新运行的检查

| 检查 | 结果 | 证据 |
|---|---|---|
| `dotnet build-server shutdown` 后执行 `dotnet build DNF-JP-86-Launcher.slnx -t:Rebuild` | 15 个项目全部输出，0 警告 0 错误 | `build.log` |
| `dotnet test DNF-JP-86-Launcher.slnx` | exit 0：Launching 13、Gateway 341、Launcher 150、Updates 692、Standalone 229，全部通过 | `test.log` |
| 实际运行（AC-007），在 HEAD 上用 `Run-StandaloneAcceptance.ps1` 复跑 | 22 项全部通过。覆盖部署执行的是文档第 6 节当前的"移入备份"脚本：旧文件 400 个从游戏目录移出，`DNF.exe`、`Launcher.ini` 保留。随后依次验证：服务器正常 → 注册 → 登录（记住）→ 开始游戏，假游戏收到 A21 参数，单机版关窗。token 错误时显示正确的胶囊与提示。没有写入真实的 `%LOCALAPPDATA%\DfoLauncherLocal`。证据中 token、密码、ticket 命中 0。只结束了已核实身份的自有进程 | `acceptance-final/run.md` 及同目录截图、DOM、`processes.json` |
| 工作区 | HEAD `8d14404`，检查时无未提交的产品改动 | `head.txt` |

## 逐条成功条件

| 子 SC | 结论 | 决定性证据 |
|---|---|---|
| SC-1 共享启动库 | 满足 | `Dfo.Launcher.Launching.Tests` 13 个（原 `GameLauncherTests` 全部迁入）；联网版 `Dfo.Launcher.Tests` 150 个通过；共享库只引用 Contracts（TASK-01） |
| SC-2 配置 | 满足 | Standalone.Tests 中的配置用例（AC-003 全部情况，以及 `ToString` 不含 token） |
| SC-3 直连 gate | 满足 | 客户端用例：Bearer、状态码分类、不跟随 3xx；代理用例通过设置 `HttpClient.DefaultProxy` 断言请求不走代理（与设置 `HTTP_PROXY` 为同一机制，见 TASK-02 快审 F-3）；Shell 用例区分 token 错误与账号错误 |
| SC-4 记住账号、开始游戏、关窗 | 满足 | Shell 用例；`acceptance-final` R-* 项 |
| SC-5 不含更新与资讯类功能 | 满足 | 引用图（只有 Contracts、Launching）；组件用例覆盖 RQ-009 的排除清单 |
| SC-6 隔离与忽略 | 满足 | 标识用例与 `AppCompositionTests`；`git check-ignore`（TASK-02 Result）；文档第 7 节写明部署边界 |
| SC-7 实际运行 | 满足 | `acceptance-final/` |
| SC-8 构建与测试 | 满足 | `build.log`、`test.log` |
