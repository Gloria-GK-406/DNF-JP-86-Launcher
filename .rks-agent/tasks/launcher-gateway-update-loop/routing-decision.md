# Routing Decision

- TaskContract: `E:\Project\DNF\DNF-JP-86-Launcher\.rks-agent\tasks\launcher-gateway-update-loop\TaskContract.md`
- Contract revision: `2`（独立评审 `task-contract-review.md`：approved，contract_revision 2）

## SDD Readiness

意图、范围与验收已稳定：行为约定集中在用户逐条裁定过的设计稿第 4–8、10、13 节与定稿原型；两项范围分歧（后台页面、e2e 形式）已由用户回答。执行方向已知（.NET 10 / ASP.NET Core / 现有 Blazor Hybrid 启动器），实现层面的选择（存储、签名与压缩库、后台页面技术）属于用户授予的裁量，不改变任务语义。

## Structural Selection

- Selected workflow: `single-spec-workflow`
- Rationale: 用户明确要求"用任务契约来跑"，表明接受 SDD 的时间成本以换取一次跑完的完整度。Direct 的具体失败路径是：跨网关、共享契约、发布工具、启动器更新子系统、引导器、后台页面、mock 环境的大体量工作在多次上下文压缩中遗漏设计稿细则（如维护与服务端无关、PVF 两处校验、protect 与路径防护、强制自更新与回退）或让三方对接口格式理解漂移。Spec 固定验收、高层 Plan 按依赖排序、完整结果的独立评审能有效拦截这类遗漏，代价值得。三步共享同一套接口与文件格式契约，e2e 依赖前两步共同成立，不存在可独立验收、独立回滚的边界，因此用一个 Spec。
- Reroute conditions: 若执行中发现某部分（例如后台页面）可以且需要独立验收与回滚，或设计稿的已定决定与现实冲突需要用户改决定，则停下重新路由或回到意图对齐。

## Controller Selection

- Controller: `sdd-standard`
- Profile source: `long-running`
- Rationale: Lite 没有 Plan，无法管理十余个有先后依赖的工作单元（共享契约必须先定，网关与启动器依赖它，e2e 最后），也没有跨压缩的目标检查；Standard 的高层 Plan + 渐进 Task Units + 偏离时的回顾评审正对应注意力丢失风险。Governed 的独立挑战与审批不必要：本任务不部署、不接触生产密钥或真实玩家数据（用户明确"这就是测试用的"），签名校验与路径防护的风险由 Spec 验收项、自动化测试与完整结果评审覆盖，没有 Standard 无法保护的高后果逃逸路径。

## Execution Configuration

- Profile: `long-running` with `sdd-standard`; long-running: `yes`（`compose_profile.py long-running --controller sdd-standard`，attention_review: on-drift）
- Spec baseline: `2ab06c002705db7932881c58a3fcdae033c57b4f`（任务分支 `task/launcher-gateway-update-loop`，自 `claude/project-thread-550fso` 当前 HEAD 创建）
- Gates: `spec: none; plan: none; implementation: auto; review: auto; verification: auto`
- Bound methods: `implementation: test-driven-development; review: reviewing-work（mixed：代码 + 文档 + 后台页面）`
- Artifact path overrides: `none`
