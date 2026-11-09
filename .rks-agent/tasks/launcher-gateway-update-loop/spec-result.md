---
kind: rks-spec-result
outcome: completed
terminal_stage: verification
---

# Spec Result：启动器网关与更新闭环

## 已交付

**网关 `Dfo.Launcher.Gateway`**
- 公开 API：状态判断顺序为维护 → 服务端 → PVF → ready；公告取最新 5 条；活动、版本与更新日志；注册和登录转发给游戏服务端。
- 服务端绑定与轮询：健康 / 无效 / 失联三种状态，快照有新鲜度要求，失败原因用中文分类。
- 维护开关与 PVF 兜底检查。
- 版本只能新增：添加时校验签名、版本号、CDN 抽查，并计算差异与旧对象清单。
- 公告、活动、操作记录。
- 后台单账号，含登录限流与会话密钥持久化。
- 后台真实页面，从定稿原型移植而来。

**共享与工具**
- 共享契约 `Dfo.Launcher.Contracts`：数据模型、Ed25519 签名、版本文件结构规则、启动器保留区、安装包地址规则。
- 游戏服务端接口约定文档：`Document/GameServer-Interface.md`。
- 发布工具 `Dfo.ReleaseTool`：生成密钥、发布内容、发布启动器；生成的产物先经共享规则校验。

**启动器**
- 更新子系统 `Dfo.Launcher.Updates`，包括：
  - 只比较版本号的检查；`Script.pvf` 校验；差异计算。
  - 并发下载、断点续传、暂停、限速、重试。
  - 应用文件；用应用记录取并集，处理中断后有效版本变化的情况。
  - 检查并修复；路径防护。
  - 自更新：版本化目录、`current.json`、确认、清理。
- NativeAOT 引导器 `DfoLauncher.exe`：启动、回退、指针恢复，并随启动器包一起更新。
- 启动器只与网关通信。状态提示、开始游戏前重查、强制自更新横幅、资讯区"公告 / 活动"、更新日志、限速与修复入口都已接线；`--preview` 有 8 个场景。

**测试与文档**
- 本地 e2e 环境 `Tool/e2e`：启动、停止、自检、CDP 驱动，结束进程时会核对身份。
- e2e 验收流程 `Document/LauncherV2-E2E.md`，执行记录 `evidence/e2e/run.md`。
- 设计稿第 12.1、13、14、15 节，以及 README。

## 验证

- `verification/completion-evidence.md`（decision: pass，HEAD `1c0f3e3`）
- 完整结果评审：`reviews/change-review.md`（第 2 轮 approved），修复记录见 `reviews/remediation-1.md`。

## 仓库结果

- 改动路径：`Launcher/`（新增 Contracts、Updates、Bootstrapper、Gateway、ReleaseTool、Mocks、FakeGame 及三个测试项目，并修改启动器）、`Tool/e2e/`、`Document/`、`README.md`、`DNF-JP-86-Launcher.slnx`，以及本任务目录。
- Spec 基线：`2ab06c002705db7932881c58a3fcdae033c57b4f`
- 回滚：不适用（completed）
- 是否需要父级回滚：否

## 产物

- 各单元的执行记录与快速评审：`tasks/TASK-01.md` 至 `TASK-14.md`（TASK-11、TASK-12 是评审跟进单元）。
- 证据：`evidence/admin-ui/`、`evidence/launcher-ui/`、`evidence/e2e/`。
