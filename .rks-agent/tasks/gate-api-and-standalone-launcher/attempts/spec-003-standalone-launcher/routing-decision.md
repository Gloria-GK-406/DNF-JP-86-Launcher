# Routing Decision

- TaskContract: `attempts/spec-003-standalone-launcher/TaskContract.md`
- Contract revision: `2`（`task-contract-review.md` approved，绑定 revision 2）

## SDD Readiness

单机版的功能基准已核实（旧版 `main` 分支加上调研报告），新版界面的取舍清单、gate 约定（spec-001/002）和共享库的依赖也都已核实。子 SC-1～SC-8 可以用测试、实际运行记录和 `git check-ignore` 判定。剩下要定的只有 Plan 层的实现取舍，比如共享库的命名和预览是否保留。

## Structural Selection

- Selected workflow: `single-spec-workflow`
- Rationale: 本子 Spec 只有一个验收边界：共享启动库加上独立的单机启动器。它是根 Multi Spec 的第三个子 Spec。抽库和新项目必须一起验收：单机版依赖共享库，联网版的回归也要在同一次构建中证明。
- Reroute conditions：
  - 单机版必须引用联网版或 Updates 才能实现；
  - gate 约定需要改；
  - 用户改变单机版的功能基准。

## Controller Selection

- Controller: `sdd-governed`
- Profile source: `planned-delivery`
- Rationale:
  - 单机版直接处理凭据：从 ini 读取 gate token，经网络以 Bearer 发送；保存账号与密码。这触及 Governed 的硬下限（credentials/secrets）。
  - 具体的泄露路径包括：地址规则放宽，导致 token 经明文 HTTP 发往远端；token 进入日志、异常或界面；示例文件或测试中带入 token。普通评审容易漏掉这几类问题，需要独立对抗挑战。
  - 抽库、新项目、gate 客户端和 Shell 裁剪四件事互相耦合，适合用 planned-delivery。

## Execution Configuration

- Profile: `planned-delivery` with `sdd-governed`; long-running: `no`
- Spec baseline: 启动器仓 `32e6865`（登记本行的 map 提交）
- Gates: spec-review auto; plan-review auto; implementation auto; drift-check auto; final-review auto; verification auto
- Bound methods: implementation: test-driven-development
- Artifact path overrides: none
- Parent controller: `../../multi-spec-map.md`
