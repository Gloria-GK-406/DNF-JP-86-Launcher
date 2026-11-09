# EV-004 历史脚本判定表

范围：服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`（`feature/304-gate-api`，HEAD `f59643cf0`）中，EV-004 排除目录内引用旧路径 `api/launcher` 的脚本文件（.ps1/.py/.sh/.bat/.cmd/.cs）。文件清单与命令见同目录 `ev-004-search.txt` 第 3 节。

判定标准（Spec RQ-012）：现行文档（`Document/*.md` 顶层、`Docs/`）、`AGENTS.md`、`README.md` 或 `Tool/` 仍引用并要求运行的，迁移；其余为历史资料，不改动。

引用检查命令：对每个脚本的文件名，在 `Tool AGENTS.md README.md Docs Document/*.md` 中 `git grep -l -F <文件名>`，并在排除范围之外 `git grep -n -F <文件名> -- . ':!Document/tasks' ':!Document/Verification' ':!Document/deployments' ':!Document/outputs' ':!.rks-agent' ':!protocol'`。

| 脚本 | 最后提交 | 旧路径用法 | 引用它的位置 | 判定 |
|---|---|---|---|---|
| `.rks-agent/tasks/party-directory-completion/attempts/spec-003-native-party-directory-runtime/evidence/runtime/start_directory_runtime.ps1` | `c5f76f68a` 2026-09-13 | 第 173 行轮询 bootstrap 就绪 | 无 | 历史资料（已完成 Spec 的运行证据） |
| `Document/tasks/circus/launch_probe_client.ps1` | `129bf61fc` 2026-10-27 | 第 7 行调 v1 login 取票据，连本任务探查服务 22080 | 无（任务目录外无引用） | 历史资料。#166 README 记载玩法尚未完成；该任务恢复时需在其工作区改用 gate login 并带 token |
| `Document/tasks/giant-dragon/Smoke.ps1` | `6eb1414f1` 2026-10-27 | 第 46 行轮询 bootstrap 就绪 | `Document/tasks/giant-dragon/README.md`（同为任务资料）。现行文档 `Document/DungeonAdmission.md` 链接该 README 只为说明巨龙领域服务，不要求运行此脚本 | 历史资料（#167 已经 PR #221 收尾） |
| `Document/tasks/giant-dragon/Start-TestHost.ps1` | `bf886a626` 2026-10-27 | 第 34 行轮询 bootstrap 就绪 | 无 | 历史资料（同上） |
| `Document/tasks/gm-web-admin/attempts/spec-001-project-foundation/verification/static-smoke.py` | `0630348d2` 2026-10-02 | 第 40 行断言 Launcher 关闭时 bootstrap 返回 404 | 同目录 `completion-evidence.md`（任务资料） | 历史资料（已完成 Spec 的验证脚本） |
| `Document/tasks/usage-quota-direct-events-20261010/deploy.ps1` | `4aaedfc12` 2026-10-10 | 第 83 行轮询 bootstrap 就绪 | 同目录 `spec-result.md`（任务资料） | 历史资料（一次性部署脚本） |

结论：6 个脚本都不被现行文档、`AGENTS.md`、`README.md` 或 `Tool/` 要求运行，全部判为历史资料，不迁移、不改动。
