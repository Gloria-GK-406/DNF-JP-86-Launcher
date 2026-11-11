---
kind: rks-spec
contract:
  path: ./TaskContract.md
  revision: 1
state: ready
---

# Specification：启动器仓同步 gate 约定

## Why and Outcome

服务端已改用 gate 约定（spec-001；权威说明见服务端仓 `Document/GateApi.md`，分支 `feature/304-gate-api`）。启动器仓的网关、mock 服务端和接口约定文档还停留在旧路径 `internal/v1/status` 加 `/api/launcher/v1`，不同步的话，网关连不上新服务端，本地 e2e 也起不来。本 Spec 交付同步后的启动器仓：网关能区分 token 错误、未启用 gate、服务端未就绪这几种情况，mock 与真实服务端行为一致，本地 e2e 在新约定下可以跑通。

## Scope

包含：
- 共享约定中的状态路径；
- 网关对服务端 status 结果的分类与提示；
- mock 服务端；
- 测试；
- 文档与设计原型；
- 一次 e2e 环境实测。

不包含：
- 网关公开 API（`/api/launcher/v2/*`）；
- 联网版启动器的界面与错误提示；
- 单机启动器；
- 与真实服务端联调。

## Requirements

| ID | Requirement |
|---|---|
| RQ-001 | `GameServerRoutes.Status` 为 `api/gate/v1/status`。`Dfo.Launcher.Contracts` 中的注释与示例统一使用 `/api/gate/v1` 前缀。`Gateway/Accounts.cs` 等注释中提到 `/api/launcher/v1` 的地方，改为 gate。 |
| RQ-002 | **网关探测 status 时的分类**（`GameServerClient` 及其结果模型）：<br>- 200 且内容合法：健康；<br>- 401：token 被拒，原因写作 `token 被拒（401）`；<br>- 429：token 被拒，原因写作 `token 被拒（429，失败次数过多）`；<br>- 404：不是可用的服务端，原因写作 `未启用 gate 接口或地址不对（404）`；<br>- 503：服务端未就绪，原因写作 `服务端未就绪（503）`；<br>- 其他状态码：沿用现有的 `http N`；<br>- 连接失败与超时：沿用现有的"失联"分类。<br>轮询时，token 被拒、404、503 都判为"无效"，原因按上面原样显示在后台"状态"一行。 |
| RQ-003 | **后台绑定时的提示**：<br>- token 被拒时，提示中包含上面的原因（401 或 429），不要写死成 401；<br>- 503 时给出单独的错误码和提示，说明服务端未就绪，不归入"不是合法的游戏服务端"；<br>- 404 时归入"不是合法的游戏服务端"，并附上原因。<br>沿用现有错误码体系（`AdminErrorCodes`），只为 503 新增一个错误码。后台页面若按错误码显示，需同步更新。 |
| RQ-004 | **mock 服务端实现 gate 约定**：<br>- status 挂在 `GameServerRoutes.Status`，`login` 字段为 `/api/gate/v1`；<br>- register/login 在 `/api/gate/v1/register`、`/login`；<br>- Bearer token 校验失败返回 401 `unauthorized`；账号或密码错误返回 401 `invalid_credentials`；<br>- 新增三种可切换的模式：`RateLimited`（status 返回 429 `too_many_requests`）、`NotReady`（status 返回 503 `service_unavailable`）、`GateDisabled`（三个端点都返回 404）。现有模式与控制接口保持不变。 |
| RQ-005 | 现有测试的夹具（`/api/launcher/v1`、`internal/v1/status`）改为 gate 口径。补充测试，覆盖 RQ-002 的每一种分类、RQ-003 的绑定提示，以及 RQ-004 的新模式。网关与 mock 的联调测试要覆盖 429、404、503 三种情况。 |
| RQ-006 | **文档与原型**：<br>- `Document/GameServer-Interface.md` 改写为 gate 约定：认证、status 字段、状态码与网关判定表、register/login、兼容规则。服务端行为以服务端 `Document/GateApi.md` 为准，本文写明出处，不再保留"服务端仓需要的改动"一节；改为说明已在服务端 #304 中实现。<br>- `Document/LauncherV2-Design.md`、`Document/LauncherV2-E2E.md`、`Document/prototype/gateway-admin.html` 中涉及旧路径或旧方案（"只对网关开放的端口"）的地方，同步改为 gate。<br>- `Document/LauncherAuthRunbook.md` 是旧版 WPF 启动器对接 v1 的运行手册：在文首注明 v1 已在服务端删除、本手册仅作历史参考，并把文中的 v1 命令改为 gate 口径或删除。 |
| RQ-007 | 用 `Tool/e2e` 的环境脚本起一次环境：mock 服务端、网关、CDN。网关 status 为 `ready`，经网关注册、登录都成功（登录返回票据）。保存运行记录，结束时只停止本环境自己启动的进程。token 只放在 `secrets.json` 或环境变量中。 |
| RQ-008 | 解决方案构建零警告，全部测试通过。 |

## Acceptance Criteria

| ID | Covers | Criterion |
|---|---|---|
| AC-001 | RQ-001, RQ-006 | Contracts 测试断言 `GameServerRoutes.Status == "api/gate/v1/status"`。在启动器仓执行 `git grep -n -E "internal/v1\|api/launcher/v1"`，排除 `.rks-agent/` 与 `artifacts/` 后，只允许 `Document/LauncherAuthRunbook.md` 文首的失效说明中出现，其余结果为空。 |
| AC-002 | RQ-002 | Gateway.Tests 中，401、429、404、503、其他状态码、连接失败、超时各有用例，断言分类与原因文本。 |
| AC-003 | RQ-003 | 绑定 API 的测试中：401 与 429 的提示含各自的原因；503 返回新的错误码；404 归入不是合法服务端，并带原因。 |
| AC-004 | RQ-004, RQ-005 | mock 的测试覆盖新路径与三种新模式。网关对 mock 的联调测试在三种新模式下得到 RQ-002 的分类。 |
| AC-005 | RQ-007 | e2e 运行记录：环境启动命令、网关 status 返回 `ready`、注册 201、登录 200，以及停止环境。记录中不含 token。 |
| AC-006 | RQ-008 | `dotnet build DNF-JP-86-Launcher.slnx` 零警告；`dotnet test DNF-JP-86-Launcher.slnx` 全部通过。 |

## Success Evidence

运行日志与 e2e 记录放在本子目录的 `evidence/`，完成验证写入 `verification/`。

## Accepted Limitation

网关原样转发服务端的登录响应。网关持有的 token 失效后、下次轮询之前的这段时间里，转发的登录可能收到 401 `unauthorized` 或 429。联网版启动器只区分 `invalid_credentials`，所以玩家看到的是通用错误。本 Spec 有意不改网关公开 API 和联网版提示，这一点记为遗留风险。
