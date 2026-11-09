# Routing Decision

- TaskContract: `attempts/spec-001-server-gate-api/TaskContract.md`
- Contract revision: `2`（`task-contract-review.md` approved，绑定 revision 2）

## SDD Readiness

路径、认证方式、token 优先级、旧接口退役与调用方迁移都已裁定；子 SC-1～SC-6 可由自动测试、搜索与运行记录判定。执行方向沿用 issue #304 的中间件方案，在 `Dfo.Server.HttpApi` 内扩展。

## Structural Selection

- Selected workflow: `single-spec-workflow`
- Rationale: 本子任务只有一个验收边界：服务端功能分支上 gate API 可用，且旧接口已退役。按根路由，它是 Multi Spec 中的一个子 Spec。认证、限流、传输放行、调用方迁移这几件事互相耦合，必须在同一个分支上一起验收、一起回滚。
- Reroute conditions: 实现中发现 gate 字段必须偏离启动器仓接口约定第 3.1 节；或者旧接口的调用方无法在本仓内迁移。

## Controller Selection

- Controller: `sdd-governed`
- Profile source: `planned-delivery`
- Rationale:
  - 本子任务直接改变访问控制。它引入凭 token 访问的接口，并对带有效 token 的请求放开凭据传输的 HTTPS/loopback 限制。这属于 Governed 的硬性下限（credentials / access control）。
  - 可能的漏洞类型：token 比较泄露时序；未配置 token 时接口仍然可用；`X-Forwarded-For` 被伪造后用于限流或日志；中间件顺序错误导致传输放行先于认证。这些在普通评审中容易被忽略，需要独立对抗挑战。
  - 选 planned-delivery 是因为几项设计决定互相耦合，例如配置键、中间件顺序、限流位置、未配置时的状态码、旧接口退役的范围，值得先定 Plan。

## Execution Configuration

- Profile: `planned-delivery` with `sdd-governed`; long-running: `no`
- Spec baseline:
  - 过程资料：启动器仓 `task/gate-api-and-standalone-launcher` 上登记本行的 map 提交；
  - 产品改动：服务端仓 `feature/304-gate-api` 的 `a60a0a4002c04618242036abeba3f3b768f6a9e0`。
- Gates: spec-review auto; plan-review auto; implementation auto; drift-check auto; final-review auto; verification auto
- Bound methods: implementation: test-driven-development
- Artifact path overrides: none（过程资料都放在本子目录；产品改动在 `E:\Project\DNF\DNF-JP-86-Server-gate`）
- Parent controller: `../../multi-spec-map.md`
