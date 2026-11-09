---
kind: rks-spec-result
outcome: completed
terminal_stage: verification
---

# Spec Result：服务端 gate API 与退役旧登录接口（spec-001）

## 已交付

服务端仓功能分支 `feature/304-gate-api`，基线 `origin/main` `a60a0a400`，最终提交 `e7a6e5a27`，未推送：

| 提交 | 内容 |
|---|---|
| `8ccb5019b` | TASK-01：token 选项与校验、认证失败限流、认证中间件 |
| `07f42443f` | TASK-02：`/api/gate/v1` 三个端点；`ServerRuntimeInfo`、`HostStartTime`、`GateAdminAddress` |
| `2acaa00e3` | TASK-03：删除 `/api/launcher/v1/*` 和 `CredentialTransportGateMiddleware`；全部测试迁到 gate；AC-001 子进程测试 |
| `f59643cf0` | TASK-04：GameplayLoad 和 WireSmoke 迁到 gate，并实际运行验证 |
| `70b6bf33b` | TASK-05：新增 `Document/GateApi.md`，更新现行文档，发布包带上 GateApi.md |
| `e7a6e5a27` | remediation-1：处理整体对抗挑战 CH-1～CH-6 |

issue #304 的标题与正文已改为新方案：https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/304

过程资料在启动器仓 `task/gate-api-and-standalone-launcher` 分支的本目录下。

## 验证

- 完成验证见 `verification/completion-evidence.md`。
- 漂移评审 `reviews/drift-review.md`：approved / aligned。
- 终审 `reviews/change-review.md`：approved。

## 偏离与说明

- **配置优先级**：命令行与 `experience.json` 在配置管线中排在环境变量之后。用户原话是"环境变量优先"，实际只保证环境变量优先于 `appsettings*.json`。`GateApi.md` 已写明 token 只应放在 `appsettings*.json` 或环境变量里，联调交付时需要向用户说明。
- **"原样比较"的含义**：Spec 定义中写的是 token "原样（不 trim）"比较。中间件确实原样比较，但 Kestrel 会先去掉头值首尾的空白（CH-3）。文档和测试已按实际行为写。
- **AC-001 写入临时文件**：子进程用例需要把一次性随机 token 写进 Host 构建输出目录的 `appsettings.GateTokenTest<guid>.json`，用后删除，下一次测试进程启动时也会清理残留。这偏离了 RQ-012"不写入任何文件"，原因是 `ServerConfiguration` 从 `AppContext.BaseDirectory` 读取设置文件，不写文件就测不到文件这一侧的配置来源。
- **SC-4 的搜索口径**：两处测试用 `string.Join` 拼出旧路径前缀，用来断言 v1 已返回 404。因此 EV-004 搜索结果为空，这两处已在 `evidence/task-05/ev-004-search.txt` 中说明。
- **控制者直接做的改动**：
  - TASK-04：裁定 WireSmoke 的退出码 1 不构成阻塞；
  - TASK-05：补上发布包对 GateApi.md 的打包，修改 issue 标题，并按快审 R1 修正措辞。

## 遗留风险

- **WireSmoke 断言过期**：`Tool/WireSmoke/questprobe.py` 仍期望"重复接取任务 1016 幂等成功"，但服务端自 2026-10-20 实机确认后已改为拒绝（`00 12`）。这是基线问题，WireSmoke 因此退出码为 1，需另开 issue 跟进。
- **带 PVF 时的 15 个失败**：
  - 内容：14 条 Characterization 转录比对，1 条预热目录多出 `dark-elf-ruins`。
  - 在主干 `a60a0a400` 上用同一 PVF 运行，失败用例集合相同，与本分支无关。
- **测试并行的残留清理**：两个 Host.Tests 进程并行时，残留文件的清理可能删掉对方的临时设置文件，概率很低。
- **限流的并发边界**：并发失败恰好跨过阈值时，个别请求可能得到 401 而不是 429，在 RQ-004 的取舍之内。
- **admin 推导的局限**：`GmWeb:ListenUrl` 为通配地址时，推导出的 `admin` 不可达，需要显式配置 `LauncherAuth:AdminUrl`。
- **HTTPS 证书配置没有实机验证**：键是 `Kestrel:Certificates:Default:*`，列为联调的可选检查项。
- **一键启动包与旧版启动器不再能登录**：需改用单机启动器（spec-003）并配置 token。
- **用户实机测试**：按服务端新功能流程，用户测试与 PR 在联调时进行，测试顺序见 `spec.md` Appendix U。

## 交给后续子 Spec 的约定

见根 map 的 Overall Direction：gate 路径、Bearer、两种 401、429、404、503，以及服务端 `Document/GateApi.md` 中的"调用方如何解读 status 结果"表与端口暴露口径。

## 仓库结果

- 服务端改动范围：
  - `Server/src/Dfo.Server.HttpApi/`
  - `Server/src/Dfo.Server.GmWeb/GmWebModule.cs`、`GmServerInfoEndpoints.cs`
  - `Server/tests/`
  - `Tool/GameplayLoad/`、`Tool/WireSmoke/`、`Tool/Release/`
  - `Document/`、`README.md`、`AGENTS.md`
  - `.rks-agent/tasks/serial-gameplay-executor/spec.md` 的附录 A、B
- Spec 基线：
  - 服务端：`a60a0a400`；
  - 启动器仓过程资料：激活本行的 map 提交 `f24bb46`。
- 回滚：不适用（completed）。
