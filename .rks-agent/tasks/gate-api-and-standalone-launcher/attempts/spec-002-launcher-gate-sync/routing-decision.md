# Routing Decision

- TaskContract: `attempts/spec-002-launcher-gate-sync/TaskContract.md`
- Contract revision: `1`（`task-contract-review.md` approved，绑定 revision 1）

## SDD Readiness

服务端约定已经由 spec-001 交付，以服务端 `Document/GateApi.md` 为权威。需要同步的位置都已核实：Contracts 路由常量、网关的状态分类、mock、14 个含旧路径的文件。子 SC-1～SC-5 都可以用测试、搜索和 e2e 运行记录来判定。

## Structural Selection

- Selected workflow: `single-spec-workflow`
- Rationale: 只有一个验收边界：启动器仓对齐 gate 约定。它是根 Multi Spec 中的第二个子 Spec。约定同步最容易出的问题是漏改或改错某处，比如网关的分类只改了一半、mock 与服务端不一致。用 Spec 固定判定表，再对整体结果做一次评审，就能拦住这类问题。
- Reroute conditions: 同步时发现服务端约定本身需要修改（这时要回到 spec-001 的后继），或者网关公开 API 必须改。

## Controller Selection

- Controller: `sdd-lite`
- Profile source: `focused-delivery`
- Rationale:
  - 执行方向明确，改动是对既有结构的局部修改，不涉及新的访问控制，token 认证已在 spec-001 中按 Governed 交付。
  - 网关的分类由测试逐一覆盖，单独做一份 Plan 不会带来实质收益。
  - Lite 提供 Spec 与整体结果评审，足以防住漏改。
  - Standard 多出的 Plan 和更强的评审，对这个规模不划算。

## Execution Configuration

- Profile: `focused-delivery` with `sdd-lite`; long-running: `no`
- Spec baseline: 启动器仓 `8b53086`（登记本行的 map 提交）
- Gates: implementation auto; review auto; verification auto
- Bound methods: implementation: test-driven-development
- Artifact path overrides: none
- Parent controller: `../../multi-spec-map.md`
