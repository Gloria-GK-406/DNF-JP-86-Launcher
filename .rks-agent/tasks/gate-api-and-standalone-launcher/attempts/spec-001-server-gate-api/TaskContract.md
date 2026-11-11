---
kind: rks-task-contract
revision: 2
state: ready
parent: ../../TaskContract.md
contributes_to: [SC-1, SC-2, SC-3, SC-4, SC-5, SC-9]
depends_on: []
---

# TaskContract：服务端 gate API 与退役旧登录接口（spec-001）

## Context

### Source Request

根契约 `../../TaskContract.md`（revision 4，评审通过）中服务端仓的全部内容。用户原话见根契约 Source Request；与本子任务直接相关的裁定：

- token 从环境变量或配置文件读取，环境变量优先；
- 登录、网关相关接口统一放在 `/api/gate/...` 下，status 也在其中；
- 不设网关专用端口，gate 接口一律凭 token 访问；
- 旧版启动器不再兼容，退役 `/api/launcher/v1/*`。

### Current Situation

- 服务端仓功能 worktree：`E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，基线 `origin/main` `a60a0a4`（0.2.13）。
- 现有接口位于 `Server/src/Dfo.Server.HttpApi/HttpApiApplicationExtensions.cs`：
  - `GET /api/launcher/v1/bootstrap`，以及 `POST .../register`、`.../login`；
  - `CredentialTransportGateMiddleware` 要求请求走 HTTPS 或来自 loopback；
  - 监听面由 `LauncherAuth:Enabled` / `LauncherAuth:ListenUrl` 配置（`HttpApiOptions`），路由按 `HttpListenerScope` 限定在该端口。
- GM `server-info`（`Dfo.Server.GmWeb`）已能给出版本、`pvfSha256` 与 Game 端口。
- 在用的旧接口调用方：
  - `Tool/GameplayLoad/HostProcess.cs`；
  - `Tool/WireSmoke`（`capture.py` 及其 README）；
  - 测试支撑与集成测试，如 `Server/tests/Support/TestCredentials.cs`、`Dfo.Server.Host.Tests` 的 harness、`Dfo.Server.Networking.Tests` 的 `CharacterizationHost`；
  - 部分任务脚本。
- 网关（启动器仓）对状态字段的要求见启动器仓 `Document/GameServer-Interface.md` 第 3.1 节。本子任务交付后，该约定的路径改为 `/api/gate/v1/status`，`login` 前缀改为 `/api/gate/v1`；启动器仓的同步由 spec-002 负责。

## Goal

服务端在 `/api/gate/v1/` 下提供 status、register、login 三个接口，都要求 Bearer token。token 可以来自配置文件或环境变量，两者都有时以环境变量为准。删除 `/api/launcher/v1/*`，在用的调用方全部迁到 gate API。功能分支自动验证通过，issue #304 更新为新方案。

## Scope

### In

- `GET /api/gate/v1/status`：字段与启动器仓接口约定第 3.1 节一致，`login` 为 `/api/gate/v1`，`registration` 固定为 `true`，`online` 不报。服务端未就绪时返回 503 `service_unavailable`。
- `POST /api/gate/v1/register`、`POST /api/gate/v1/login`：请求体、响应体、错误码与原 v1 相同。
- token 认证：
  - 缺失或不匹配时返回 401 `unauthorized`，比较不能泄露时序；
  - 没有配置 token 时 gate 接口一律不可用；
  - 同一 IP 认证失败过多时限流，阈值可配置。
- 带有效 token 的请求不受 HTTPS/loopback 传输限制；只有带有效 token 的请求才采信 `X-Forwarded-For`。
- 新路由按执行模型规范标注，并补规格附录 B。
- 删除 `/api/launcher/v1/*`（包括 bootstrap）。
- 迁移在用的调用方（GameplayLoad、WireSmoke、测试支撑与集成测试、仍在使用的任务脚本），测试用 token 在运行时生成。
- 更新现行的开发与部署说明、配置说明。
- 更新 issue #304：新方案，以及实现后的 API 分布表。

### Out

- 用户实机测试、推送、创建 PR（按服务端新功能流程，这些在联调时进行）。
- 注册开关、在线人数。
- 启动器仓的任何改动。
- 改写历史证据。

## Root Intent Coverage

| Intent ID | Source anchor and material intent | Disposition | Contract location or distinct active owner / authority | Rationale and evidence |
|---|---|---|---|---|
| RI-1 | token 来自环境变量或配置文件，环境变量优先 | in_scope | SC-1 | — |
| RI-2 | 登录和网关接口聚合到 `/api/gate/`，status 也在其中 | in_scope | SC-1、SC-2 | — |
| RI-3 | 不设专用端口，gate 接口凭 token 访问 | in_scope | SC-1、SC-2、SC-3 | — |
| RI-5 | 退役旧登录接口，旧版启动器不再兼容 | in_scope | SC-4 | — |
| RI-9 | issue #304 与新裁定一致 | in_scope | SC-6 | — |
| RI-10 | 服务端新功能流程 | in_scope | Constraints | 本子任务做到自动验证通过的功能分支为止 |
| RI-4 | 启动器仓的约定同步（网关、mock、文档） | preserved_upstream | 根契约 `../../TaskContract.md` 父 SC-6，由 spec-002 承担（根 map 的 Overall Direction） | 不同仓库、不同验收边界；服务端一侧的字段与前缀在本子任务 Scope In |
| RI-6 | 单机启动器的功能 | preserved_upstream | 根契约父 SC-8，由 spec-003 承担 | 不同仓库、不同验收边界 |
| RI-7 | 单机启动器与联网版隔离，只共用协议层 | preserved_upstream | 根契约父 SC-7、SC-8 及 Constraints，由 spec-003 承担 | 不同仓库、不同验收边界 |
| RI-8 | 联调 | not_applicable | 根契约 Scope Out | 用户把联调放在本任务之后 |

## Constraints

- 按服务端仓 `Document/FeatureDevelopment.md` 第 1～3 步进行：实现前阅读 `Document/Architecture.md`、`Document/ArchitectureReview.md` 及涉及的专项文档；方案说明职责归属与复用点。本子任务止于自动验证通过的功能分支。
- 只改 `E:\Project\DNF\DNF-JP-86-Server-gate`。不改版本号；遵守分层规则；警告视为错误。
- 自动测试使用隔离数据库，不碰任何玩家库，不停止或改动用户正在运行的服务端进程。
- token 不进仓库：配置文件中 token 留空，测试用的 token 在运行时生成。
- GM web（`/api/gm/v1/*`）的行为不变。

## Success Conditions

子 SC-1～SC-5 依次对应父 SC-1～SC-5，子 SC-6 对应父 SC-9。

| ID | Observable condition | Required evidence |
|---|---|---|
| SC-1 | status 的字段、401、503、未配置 token 时不可用、环境变量优先于配置文件，都符合 Scope In | 服务端自动测试 |
| SC-2 | gate register/login 的行为与原 v1 一致，并且需要 token；带有效 token 的非 loopback HTTP 请求能够通过；`X-Forwarded-For` 只在 token 有效时被采信 | 服务端自动测试 |
| SC-3 | 同一 IP 认证失败超过阈值后被限流；正确的 token 不受其他 IP 失败的影响 | 服务端自动测试 |
| SC-4 | 访问 v1 返回 404。生产代码、测试、`Tool/` 和现行文档中没有旧路径；历史证据不改写 | 自动测试；按此范围的搜索结果，附排除清单；GameplayLoad 和 WireSmoke 在新路径下的实际运行记录 |
| SC-5 | 解决方案构建通过，测试全部通过；附录 B 已补 | 构建与测试输出；文档 diff |
| SC-6 | issue #304 正文为新方案，附 API 分布表 | issue 链接 |

## Authorization

| Capability | Evidence | Authorized scope |
|---|---|---|
| task | 根契约 Authorization：用户"开始任务吧"（2026-11-09），授权范围覆盖根契约 Scope In 的服务端部分 | 本子任务 Scope In，包括在服务端功能分支上的本地提交和编辑 issue #304 |

## Assumptions

- 只要 `Authorization: Bearer` 头里的 token 与配置一致，就算有效 token；其他认证方式不接受。
