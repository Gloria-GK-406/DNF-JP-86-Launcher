---
kind: rks-spec
contract:
  path: ./TaskContract.md
  revision: 2
state: ready
---

# Specification：服务端 gate API 与退役旧登录接口

## Why and Outcome

网关（启动器仓）和单机启动器都需要同一组服务端接口：先查服务端状态，然后转发或直接发起注册与登录。用户的裁定如下：

- 这组接口统一放在 `/api/gate/v1/` 下；
- 不设网关专用端口，凭 token 访问；
- token 可以写在配置文件或环境变量里，环境变量优先；
- 旧版启动器不再兼容，`/api/launcher/v1/*` 退役。

做完后，服务端功能分支可以直接与网关、单机启动器联调。

## Definitions

- **gate 端点**：`GET /api/gate/v1/status`、`POST /api/gate/v1/register`、`POST /api/gate/v1/login`。三者只挂在 `LauncherAuth` 监听面（`LauncherAuth:ListenUrl`），沿用现有的 `HttpListenerScope` 边界。
- **gate token**：配置键 `LauncherAuth:GateToken`，对应环境变量 `LauncherAuth__GateToken`。
  - Host 启动时读取一次，运行期间改配置不生效，需要重启。
  - 读取后先去掉首尾空白。结果为空或缺失时，视为**未配置**。
  - 已配置时只允许可打印 ASCII 且不含空白（0x21–0x7E）。
- **有效请求**：带有 `Authorization: Bearer <t>` 头的请求。
  - scheme 不区分大小写，scheme 与 `<t>` 之间是一个或多个空格。
  - `<t>` 原样（不 trim、不变换）与 gate token 按字节相等。
  - 其他任何认证方式都不算有效请求。
- **token 失败**：gate token 已配置，但请求不是有效请求（gate 端点返回 401 `unauthorized` 的情况）。登录时的账号或密码错误（401 `invalid_credentials`）不算 token 失败。
- **来源 IP**：TCP 连接的对端地址（`HttpContext.Connection.RemoteIpAddress`）。限流一律按来源 IP 计数，不看 `X-Forwarded-For`。
- **客户端 IP**：有效请求带有可解析的 `X-Forwarded-For` 时，取该头中最后一个逗号分隔项解析出的 IP；其他情况一律等于来源 IP。

## Scope

**包含**：
- gate 端点、token 认证与认证失败限流、传输放行与 `X-Forwarded-For` 采信、状态字段；
- 删除 `/api/launcher/v1/*`；
- 迁移在用的调用方；
- 更新现行文档与配置说明、执行模型附录 B、issue #304。

**不包含**：
- 注册开关、在线人数；
- 用户实机测试与 PR（联调时进行）；
- 启动器仓的改动；
- 改写历史证据。

## Requirements

| ID | Requirement |
|---|---|
| RQ-001 | **token 来源与优先级**：<br>- 服务端按现有配置管线（`ServerConfiguration`）读取 gate token，环境变量覆盖 `appsettings*.json`。<br>- 命令行参数与 `experience.json` 在管线中排在环境变量之后。文档写明：token 应只放在 `appsettings*.json` 或环境变量里。<br>- gate token 已配置，但少于 32 个字符或含不允许的字符时，Host 启动失败。错误信息指出配置键，但不包含 token 值。<br>- token 值不得出现在任何日志、错误响应或异常消息中。<br>- 仓库内的 `appsettings*.json` 不包含 token 值（键可以省略）。 |
| RQ-002 | **未配置 token**：gate token 未配置时，三个 gate 端点一律返回 404 `{ "code": "not_found", … }`，不读请求体，也不做任何认证计数。启用 `LauncherAuth` 但未配置 token 时，Host 启动时记一条 Warning，说明 gate 接口不可用。 |
| RQ-003 | **认证**：gate token 已配置时，请求按以下顺序处理：<br>1. 监听面边界（`HttpListenerBoundaryMiddleware`）先执行。从非 `LauncherAuth` 端口访问 gate 路径时返回 404，不做认证，也不计数。<br>2. 有效请求直接进入端点；即使来源 IP 正被限流，也一样进入。<br>3. 其他请求是 token 失败。来源 IP 正被限流（RQ-004）时，返回 429 `too_many_requests`；否则返回 401 `unauthorized`，并带 `WWW-Authenticate: Bearer`。<br><br>补充要求：<br>- token 比较的耗时不随 token 内容或长度的差异而变化，例如先对两边做 SHA-256，再用 `CryptographicOperations.FixedTimeEquals` 比较。<br>- 被限流时仍然照常比较 token，不能跳过比较。<br>- 401 的响应体对三个端点相同。 |
| RQ-004 | **token 失败限流**：<br>- 每个来源 IP 在一个时间窗口内的 token 失败次数达到上限后，该来源 IP 在窗口剩余时间内的 token 失败一律返回 429 而不是 401。<br>- 有效请求永远不受限流影响，所以更换 token 后用新 token 立即可用；同机或同代理后另一个调用方配错 token，也不会锁住持有正确 token 的调用方。<br>- 账号或密码错误不计入。<br>- 上限 `LauncherAuth:GateAuthFailureLimit` 默认 10，窗口 `LauncherAuth:GateAuthFailureWindowSeconds` 默认 900，两者都可配置。<br>- 内存有上界。条目满时淘汰最早开始的窗口，不因容量拒绝任何请求。<br>- 新限流器与 `GmLoginLimiter` 不是同一项判定：GM 按账号名计数，成功还会退回计数；这里只按来源计 token 失败。因此不共用实现。<br>- 429 是 gate 约定的一部分，由 spec-002 同步到启动器仓接口约定。<br>- 取舍：限流只压制错误 token 的噪声，并让错误 token 的请求得不到确切的 401 回答，它不能阻止 token 被猜中。防猜测依靠 token 的长度与随机性（RQ-001）。 |
| RQ-005 | **传输放行**：<br>- 凭据端点只剩 gate register/login，它们都要先通过 token 认证。<br>- 删除 `CredentialTransportGateMiddleware` 及其元数据。有效请求通过 HTTP 访问 register/login 时，不论来源是否为 loopback，都不会再返回 400 `secure_transport_required`。<br>- 代码中只保留一处 token 判定。<br>- 文档写明两点：跨公网部署必须由运维在监听端口上配置 HTTPS，否则口令和 token 会以明文传输；网关和单机启动器持有同一个 token。 |
| RQ-006 | **客户端 IP**：register 和 login 的处理日志记录客户端 IP（定义见上）。无效请求中的 `X-Forwarded-For` 不会被采信到任何地方：不写日志，不参与限流。 |
| RQ-007 | **status**：有效请求得到 200 JSON，字段名为 camelCase：<br>- `version`：与 GM `server-info` 的 `version` 同源同值；<br>- `state`：固定为 `"running"`；<br>- `pvfSha256`：与 `server-info` 同源，64 位十六进制；<br>- `startedAt`：Host 进程的启动时间，UTC，ISO 8601；<br>- `launch`：`LauncherAuth:Launch`，默认 `"a21"`；<br>- `channel`：`{host, port}`，与 login 响应的 `channel` 读同一份配置（`LauncherAuth:PublicChannel`）；<br>- `gamePorts`：与 `server-info` 同源，读取规则和默认值也相同；<br>- `login`：固定为 `"/api/gate/v1"`；<br>- `admin`：取 `LauncherAuth:AdminUrl`；该键为空且 GmWeb 已启用时，取 `GmWeb:ListenUrl` 去掉末尾 `/` 后加 `/gm/`；仍为空时不输出这个字段；<br>- `registration`：固定为 `true`；<br>- 不输出 `online`。<br>共用与归属要求：<br>- `version`、`gamePorts` 的读取在 status 与 `server-info` 之间共用同一份实现，不复制。实现放在两边都能引用的层：GmWeb 引用 HttpApi，反之不行。<br>- `channel` 取自 `IPublicEndpointSource` 的快照，与 login 相同，不重新读配置。<br>- `admin` 从 GmWeb 推导时，复用 `GmWebOptions` 对 `GmWeb:ListenUrl` 的解析，不在 HttpApi 里再解析一遍。例如由 GmWeb 模块向 HttpApi 定义的抽象提供该地址。 |
| RQ-008 | **status 未就绪**：有效请求在以下任一情况下返回 503 `service_unavailable`，响应体与现有 503 一致：HTTP 未就绪（`HttpApiReadiness`）、游戏服务未就绪（`IGameServerReadiness`）、PVF 摘要取不到。 |
| RQ-009 | **register/login**：有效请求访问 `POST /api/gate/v1/register`、`/login` 时，请求体、成功响应、错误码、状态码、就绪判断、口令哈希的执行位置与执行模型，都与原 `/api/launcher/v1/register`、`/login` 完全相同。 |
| RQ-010 | **执行模型**：status 路由标注 `OutsideGameplay`，理由与 `server-info` 同类（配置、档案摘要、就绪标志）。register/login 沿用 `EnqueuesItself`。路由豁免判据（`GmGameplayRouteTests` 中钉住豁免集合的用例）与执行模型附录 B（`.rks-agent/tasks/serial-gameplay-executor/spec.md` 的 Appendix B "不碰玩法状态的 HTTP 路由"等行）同步：加入 status，移除 bootstrap。 |
| RQ-011 | **退役 v1**：`/api/launcher/v1/bootstrap`、`/register`、`/login` 删除，访问返回 404。生产代码中不保留旧路径常量和兼容分支。不新增免认证的就绪探针。 |
| RQ-012 | **迁移调用方**：在用的旧接口调用方全部改用 gate 端点，并带上 token。<br>**调用方范围**：<br>- `Server/tests` 的测试支撑与各测试，包括路由测试里按路径前缀筛选的逻辑；<br>- `Tool/GameplayLoad`；<br>- `Tool/WireSmoke`（`capture.py` 及 README）。<br>**bootstrap 的替代**：原先用 bootstrap 做"HTTP 已就绪"探针的调用方，改用一个等价的、带 token 的检查。<br>- 需要游戏服务也就绪、并且确有 PVF 的场景，用 status。不保证有 PVF 的测试，用 gate login 在两个就绪标志都满足前返回 503、满足后返回非 503 的行为（A-1：status 在没有 PVF 摘要时按 RQ-008 恒为 503，不能用作这类场景的探针）；<br>- 只开 HTTP 的场景（例如 HTTP 单开的生命周期用例），用 gate 端点在未就绪时返回 503、就绪时返回非 503 的行为。<br>- 每个替代都写在 Plan 中。<br>**token 生成**：拉起 Host 的工具和测试在运行时生成随机 token（至少 32 个字符），通过配置或环境变量交给 Host，不写入任何文件。<br>**历史资料**：`Document/tasks/**`、`Document/Verification/**`、`Document/deployments/**`、`Document/outputs/**`、`.rks-agent/**` 下的脚本与记录属于已完成任务的历史资料，不改动。<br>- 例外：现行文档、`AGENTS.md` 或 `Tool/` 仍然引用并要求运行的脚本。<br>- 这些目录中引用旧路径的每个脚本都要逐个判定，结果记入 EV-004。<br>**执行模型规格**：附录 A 中统计 GM/启动器路由数量的那一行，随路由的增减同步更新。 |
| RQ-013 | **文档**：<br>- 现行开发与部署说明写清楚：gate 端点、`LauncherAuth:GateToken` 及对应环境变量、优先级、最短长度、token 的生成方法（PowerShell 示例）、限流配置、`Launch` 与 `AdminUrl`、未配置时的行为，以及 v1 已删除。涉及的文档包括 `Document/Architecture.md`、`Document/host-component-composition.md`、`Document/server-ci-release.md` 中涉及启动器 HTTP 的段落；可以新增一篇 gate 接口说明并从这些文档链接过去。<br>- 写明 token 等同于凭据，以及轮换步骤：改服务端配置 → 重启 → 网关重新绑定 → 更新单机启动器的 `Launcher.ini`。<br>- 写明一键启动包与旧版启动器不再能登录，需要换用单机启动器并配置 token。<br>- 附上联调时的用户测试顺序（见 Appendix U）。 |
| RQ-014 | **issue #304**：正文改为本 Spec 的方案，包括：gate 路径；token 来源与优先级；不设专用端口；认证与限流；传输放行；v1 删除；单机启动器直连；实现后的 HTTP 接口分布表（GmWeb 监听面给 GM 页面，LauncherAuth 监听面给网关与单机启动器）；用户测试顺序。用 `gh issue edit` 修改原 issue，不另开新 issue。 |
| RQ-015 | **不回归**：GM web 的接口与行为不变；解决方案构建零警告；全部测试通过。 |

## Acceptance Criteria

| ID | Covers | Criterion |
|---|---|---|
| AC-001 | RQ-001 | 用生产配置管线测试，环境变量来源要可控，不修改测试进程的全局环境变量，避免并行用例互相干扰：<br>- 配置文件给出 token A、环境变量给出 token B 时，B 有效，A 返回 401；<br>- 只在配置文件里给出 token 时，该 token 有效；<br>- token 首尾有空白时去掉后生效；<br>- token 少于 32 个字符或含空白、非 ASCII 字符时，Host 启动失败，错误信息含 `LauncherAuth:GateToken`，不含 token 值；<br>- 搜索仓库，`appsettings*.json` 中没有 token 值。 |
| AC-002 | RQ-002 | 未配置 token 时，三个 gate 端点在带或不带 Authorization 的情况下都返回 404；有 Warning 日志；注册接口不调用凭据读取器。 |
| AC-003 | RQ-001, RQ-003 | 以下情况都返回 401 `unauthorized`，并带 `WWW-Authenticate: Bearer`：缺少头；`Basic` 方案；token 长度不同；token 长度相同但内容不同；token 为空。`bearer` 小写 scheme 加正确 token 返回 200。比较代码路径经过固定时间比较，可由代码检查确认。401 和 429 的用例中，捕获的日志与响应体都不含正确 token，也不含请求所带的 token。 |
| AC-004 | RQ-003, RQ-004 | 用 `FakeTimeProvider` 或同类可控时钟：<br>- 同一来源连续 10 次 token 失败后，第 11 次错误 token 返回 429；<br>- 同一来源此时带正确 token，status、register、login 都正常；<br>- 窗口过后恢复为 401；<br>- 另一来源不受影响；<br>- 同一来源带正确 token 连续 20 次登录得到 `invalid_credentials` 之后，该来源第 1 次错误 token 仍返回 401（不是 429）；<br>- 达到容量上限时不拒绝请求，最早的窗口被淘汰；<br>- 配置值能改变上限与窗口长度；<br>- 从 GmWeb 端口访问 gate 路径返回 404，不计数。 |
| AC-005 | RQ-005, RQ-009 | 非 loopback 来源（测试中模拟远端地址）经 HTTP 带有效 token 调 register/login，得到与原 v1 相同的 201/200 及错误响应，不返回 400 `secure_transport_required`。原 v1 register/login 的行为测试迁到 gate 路径后全部通过，包括字段错误、账号已存在、账号或密码错误、未就绪 503、口令哈希在执行器外。 |
| AC-006 | RQ-006 | 有效请求带 `X-Forwarded-For: 198.51.100.7` 时，登录日志中的客户端 IP 是 `198.51.100.7`；无效请求带同一个头时，返回 401，任何日志中都没有 `198.51.100.7`，限流计数记在连接地址上；头不可解析时，客户端 IP 回落为连接地址。 |
| AC-007 | RQ-007 | 有效 status 响应满足：<br>- 字段集合与类型符合 RQ-007，没有 `online`；<br>- `version`、`pvfSha256`、`gamePorts` 与同一 Host 的 GM `server-info` 相同；<br>- `channel` 与同一 Host 的 login 响应相同；<br>- `login` 为 `/api/gate/v1`；<br>- `admin` 的三种取值（显式配置、由 GmWeb 推导、省略）各有用例；<br>- 响应能通过启动器仓 `GameServerStatusValidator` 的规则。具体做法：用测试按接口约定第 3.1 节逐条断言，不在服务端仓引用启动器仓代码。 |
| AC-008 | RQ-008 | HTTP 未就绪、游戏服务未就绪、PVF 摘要抛异常，三种情况下有效 status 请求都返回 503 `service_unavailable`。 |
| AC-009 | RQ-010, RQ-012 | 路由豁免判据测试通过：status 在豁免集合中，bootstrap 不在。附录 B 的 diff 与此一致，附录 A 中统计路由数量的那一行也已同步。register/login 的 `EnqueuesItself` 判据通过。 |
| AC-010 | RQ-011 | `GET /api/launcher/v1/bootstrap`、`POST /api/launcher/v1/register`、`POST /api/launcher/v1/login` 返回 404。按 EV-004 的范围搜索 `api/launcher`，结果为空。 |
| AC-011 | RQ-012 | `Tool/GameplayLoad` 和 `Tool/WireSmoke` 在本分支构建的 Host 上各实际运行一次，经 gate 端点注册、登录，并连上 Game 端口。运行记录保存在 evidence 中，token 值已脱敏。 |
| AC-012 | RQ-013 | 文档 diff 覆盖 RQ-013 所列各项。现行文档中不再出现"`LauncherAuth:ListenUrl` 只给启动器"一类与新方案冲突的描述。 |
| AC-013 | RQ-014 | issue #304 的正文含 RQ-014 列出的各节。issue 链接记入 evidence。 |
| AC-014 | RQ-015 | `dotnet build Server/86JP.Server.slnx` 零警告零错误，`dotnet test` 全部通过（除仓库既有的需要 PVF 的条件跳过外）。GM 相关测试全部通过。 |
| AC-015 | RQ-001, RQ-003 | 测试与工具中的 token 都在运行时生成。检查方法：列出 `Server/` 和 `Tool/` 中出现 `GateToken` 的全部位置，逐个核对；凡是作为有效 token 交给 Host 的值，都来自运行时的随机生成（如 `RandomNumberGenerator`、`secrets`），而不是字符串字面量。故意构造的错误 token、过短 token 等反例可以是字面量。 |
| AC-016 | RQ-005 | `CredentialTransportGateMiddleware` 已删除。代码中只有一处 token 比较。文档包含 HTTPS 与 token 共用的说明。 |

## Success Evidence

- **EV-001**：构建与全量测试日志（AC-014），存放在本子目录 `verification/`。
- **EV-002**：新增和迁移的测试清单，与 AC-001～AC-009、AC-015 对应。
- **EV-003**：GameplayLoad 与 WireSmoke 的运行记录（AC-011）。
- **EV-004**：旧路径搜索命令与结果，以及排除清单（AC-010）。搜索范围是整个 worktree，排除以下目录：
  - `Document/tasks/`
  - `Document/Verification/`
  - `Document/deployments/`
  - `Document/outputs/`
  - `.rks-agent/`
  - `protocol/`
  - 部署记录类文件 `Document/*-Deployment-*.md`
- **EV-005**：issue #304 链接（AC-013）。

## Appendix U：联调时的用户测试顺序（草案）

1. 按服务端流程，用当前主干数据库准备测试服务，并配置 `LauncherAuth__GateToken`。
2. 网关后台绑定服务端：先填错误的 token，应提示 token 错误；再填正确的 token，状态应为"健康"，PVF 一致。
3. 联网版启动器经网关注册新账号、登录、启动游戏，应进入选人界面。退出后重新登录。
4. 单机启动器在 `Launcher.ini` 中配置地址和 token，用已有账号登录并进入游戏。
5. 把单机启动器的 token 改错，应提示 token 错误，而不是账号或密码错误。
6. 回归：GM 后台登录，并查看服务端信息页。

## Amendments

- **A-1**（2026-11-09，来源 `reviews/plan-review.md` F-1）
  - 改动：RQ-012 中"需要游戏服务也就绪的场景，用 status"一句，补充了无 PVF 测试环境下的探针替代。
  - 原因：按 RQ-008，没有 PVF 摘要时 status 恒为 503，不能用作探针。
  - 影响：验收语义不变。没有任何 AC 以探针的选择为对象。plan-review 第 3 轮独立核对了改动后的原文，确认这一点。
