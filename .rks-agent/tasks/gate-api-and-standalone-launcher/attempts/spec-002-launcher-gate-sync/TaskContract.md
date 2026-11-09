---
kind: rks-task-contract
revision: 1
state: ready
parent: ../../TaskContract.md
contributes_to: [SC-6]
depends_on: []
---

# TaskContract：启动器仓同步 gate 约定（spec-002）

## Context

### Source Request

本子契约来自根契约 `../../TaskContract.md`（revision 4）Scope In 中的"启动器仓——约定同步"，以及父 SC-6。用户原话是"先将和网关约定的gate api完成"，这句话也包括网关一侧要同步到新约定。

### Current Situation

- spec-001 已封存。服务端分支 `feature/304-gate-api`（`e7a6e5a27`）提供以下行为：
  - 三个接口：`GET /api/gate/v1/status`、`POST /api/gate/v1/register`、`POST /api/gate/v1/login`。
  - 认证：请求头 `Authorization: Bearer`；token 错误返回 401 `unauthorized`，失败次数过多返回 429 `too_many_requests`，未配置 token 时返回 404；登录时账号或密码错误返回 401 `invalid_credentials`。
  - 未就绪时 status 返回 503。
  - `/api/launcher/v1/*` 已删除。

  约定的权威说明是服务端仓 `Document/GateApi.md`。其中有一张"调用方如何解读 status 结果"表，并写明了端口暴露口径。

- 启动器仓（分支 `task/gate-api-and-standalone-launcher`）仍按旧约定实现：
  - `Launcher/Dfo.Launcher.Contracts/GameServer/GameServerStatus.cs` 中 `GameServerRoutes.Status = "internal/v1/status"`，注释示例也是旧前缀。
  - 网关 `Launcher/Dfo.Launcher.Gateway/Servers/GameServerClient.cs` 只把 401 判为 token 错误，其他非 200 状态码一律判为"不是合法的服务端"。
  - mock 服务端 `Launcher/Dfo.Launcher.Mocks/MockGameServer.cs` 实现的是 `/internal/v1/status` 加 `/api/launcher/v1`。
  - 测试夹具和接口约定文档 `Document/GameServer-Interface.md` 都是旧口径。设计稿 `Document/LauncherV2-Design.md`、e2e 文档 `Document/LauncherV2-E2E.md` 中也有相关段落。
  - 网关自身的公开 API `/api/launcher/v2/*` 与本任务无关，不改。

## Goal

启动器仓的网关、共享约定、mock 服务端、测试与文档全部对齐服务端 gate 约定，本地 e2e 环境在新约定下能够起好：网关 status 为 ready，经网关能够登录。

## Scope

### In

- `GameServerRoutes.Status` 改为 `api/gate/v1/status`，注释与示例中的前缀改为 `/api/gate/v1`。
- 网关对服务端 status 结果的分类按 `GateApi.md` 的表处理：
  - 401 与 429 都算 token 错误；
  - 404 与 503 各自给出可区分的中文原因；
  - 绑定时的提示与轮询状态都要跟着改。
- mock 服务端实现 gate 约定：路径、Bearer 校验、两种 401、未配置 token 时返回 404。
- 同步现有测试；新增覆盖上述分类的测试。
- 文档：
  - `Document/GameServer-Interface.md` 改为 gate 约定，并引用服务端 `GateApi.md`；
  - 设计稿与 e2e 文档中相关的段落随之更新；
  - 已失效的 v1 运行手册加上失效说明或改写。
- 用 `Tool/e2e` 的环境脚本实际起一次环境：网关 status 为 ready，经网关能够注册和登录。保存运行记录。

### Out

- 单机启动器与共享启动库（spec-003）。
- 与真实服务端联调。
- 网关侧按玩家 IP 的登录限流。
- 网关公开 API（`/api/launcher/v2/*`）的任何改动。

## Root Intent Coverage

| Intent ID | Source anchor and material intent | Disposition | Contract location or distinct active owner / authority | Rationale and evidence |
|---|---|---|---|---|
| RI-4 | "先将和网关约定的gate api完成"，即网关一侧的约定同步 | in_scope | SC-1～SC-4 | — |
| RI-1、RI-2、RI-3、RI-5、RI-9、RI-10 | 服务端 gate API、退役 v1、issue、服务端流程 | preserved_upstream | 已由 spec-001 完成并封存（根 map 第 1 行）；根契约仍持有这些意图 | 本子任务只消费已交付的约定 |
| RI-6、RI-7 | 单机启动器及其与联网版的隔离 | preserved_upstream | 根契约父 SC-7、SC-8，由 spec-003 承担 | 不同的验收边界 |
| RI-8 | 联调 | not_applicable | 根契约 Scope Out | 用户把联调放在本任务之后 |
| RI-11 | 启动器仓政策：不提交秘密，界面不放解释性文字 | in_scope | Constraints | — |

## Constraints

- 只改启动器仓。不引用服务端仓的代码，服务端只作为接口约定的依据。
- token 不进仓库；测试和 e2e 环境使用运行时生成的 token。
- 网关的现有行为除状态分类之外保持不变，现有测试全部通过。
- e2e 运行只结束本环境自己启动、且已核实身份的进程（见 `Tool/e2e` 现有的停止脚本）。
- 中文提示简洁，不加解释性文字。

## Success Conditions

| ID | Observable condition | Required evidence |
|---|---|---|
| SC-1 | 共享约定的状态路径为 `api/gate/v1/status`，注释与示例中不再出现旧路径 | Contracts 测试；在启动器仓搜索 `internal/v1` 与 `api/launcher/v1`，排除历史任务资料后结果为空 |
| SC-2 | 网关绑定与轮询时：401/429 判为 token 错误，404 与 503 各有可区分的原因，200 加合法内容判为健康，连接失败判为失联 | Gateway.Tests |
| SC-3 | mock 服务端实现 gate 约定（路径、Bearer、两种 401、未配置时 404），网关与 mock 的联调测试通过 | Updates.Tests / Gateway.Tests 中的 mock 测试 |
| SC-4 | 接口约定文档、设计稿与 e2e 文档已更新；e2e 环境脚本能起好环境，网关 status 为 ready，经网关能注册、登录 | 文档 diff；环境运行记录 |
| SC-5 | 解决方案构建零警告，测试全部通过 | `dotnet build` / `dotnet test` 输出 |

## Authorization

| Capability | Evidence | Authorized scope |
|---|---|---|
| task | 根契约 Authorization：用户说"开始任务吧"（2026-11-09） | 本子任务 Scope In，包括在启动器任务分支上的本地提交和 e2e 环境的启停 |
