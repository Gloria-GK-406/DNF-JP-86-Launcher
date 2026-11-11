# Spec 对抗挑战集：spec-001 服务端 gate API 与退役旧登录接口

- **目标**：`attempts/spec-001-server-gate-api/spec.md`，第 1 版（frontmatter `state: ready`，绑定契约 revision 2）。
- **治理依据**：
  - 子契约 `attempts/spec-001-server-gate-api/TaskContract.md`（revision 2）；
  - 父契约 `TaskContract.md`（revision 4）；
  - `multi-spec-map.md` 的 Overall Direction。
- **对照代码**：
  - 服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，基线 `a60a0a4`；
  - 启动器仓当前分支 `task/gate-api-and-standalone-launcher`：`Document/GameServer-Interface.md`、`Launcher/Dfo.Launcher.Contracts/GameServer/*`、`Launcher/Dfo.Launcher.Gateway/Servers/GameServerClient.cs`、`GatewayOptions.cs`。
- **攻击范围**：
  - token 认证与限流的安全和可用性路径；
  - 与网关、接口约定之间的一致性；
  - 需求遗漏与可验收性；
  - 架构错位（第二真源、同义判定被复制）；
  - 迁移遗漏。
- **挑战者**：独立生成，未参与 Spec 写作。只读代码，未运行探针；下列证据都可以按锚点复查。

## CH-1: 限流按"401 次数"计数，会把账号或密码错误也算进去，经网关可以锁死全服登录

- **Risk**：high-risk
- **Failure and impact**：
  - **字面口径**：RQ-004 写的是"每个来源 IP 在一个时间窗口内，**401 次数**达到上限后……"。login 在账号或密码错误时本来就返回 401 `invalid_credentials`。最自然的实现是在中间件里包住 `next`、按响应状态码计数，这样一来密码错误也会被计入。
  - **网关放大**：经网关的全部玩家流量都来自网关这一个来源 IP（接口约定第 4 节：网关转发，结果原样返回）。任何玩家（或经网关公开入口的攻击者）在 900 秒内输错 10 次密码，网关 IP 就被限流。
  - **后果**：限流期间，网关每 10 秒一次的 status 轮询也拿到 429，被判为"无效"，网关不再 `ready`，全服注册和登录中断 15 分钟。这种中断可以被反复触发，而且不需要 token。
  - **测试抓不住**：AC-004 只写"同一来源连续 10 次 401"，用 token 错误或密码错误都能满足它。
- **Evidence**：
  - spec RQ-004、RQ-003 第 2 步；
  - `Server/src/Dfo.Server.HttpApi/HttpApiApplicationExtensions.cs` 的 `LoginAsync`：`AuthenticationStatus.InvalidCredentials => ApiResponses.Error(StatusCodes.Status401Unauthorized, "invalid_credentials", …)`；
  - 启动器仓 `GameServer-Interface.md` 第 4 节"转发规则"；
  - `Launcher/Dfo.Launcher.Gateway/GatewayOptions.cs` 的 `PollIntervalSeconds = 10`。
- **Minimum correction**：
  - RQ-004 只把 RQ-003 第 2 步产生的 401 `unauthorized`（token 认证失败）计入，并写明 `invalid_credentials` 不计数；
  - AC-004 增加反例：同一来源出现 11 次以上 `invalid_credentials` 之后，带有效 token 的 status 仍返回 200。

## CH-2: 锁定对有效 token 同样生效，又按 TCP 来源计数，网关会被自己或同出口的其他调用方锁死

- **Risk**：high-risk
- **Failure and impact**：RQ-004 规定窗口内"所有 gate 请求都返回 429，带有效 token 的也不例外"，并且"认证成功不清零"。网关是全部转发流量的唯一来源，每 10 秒轮询一次 status。以下三条路径都可信：
  1. **轮换 token**：运营改环境变量、重启服务端后，网关仍在用旧 token 轮询，约 100 秒累计 10 次 401，网关 IP 被锁 900 秒。运营此时在后台用新 token 重新绑定，得到 429。按接口约定第 3.4 节，429 属于"其他"，提示是"不是合法的服务端"，不是"稍后重试"，排障方向被带偏，全服登录最长停摆 15 分钟。
  2. **联调同机**：Appendix U 的网关和单机启动器很可能都在本机（127.0.0.1）。第 5 步故意配错 token 的单机启动器，每次取状态、每次登录都会产生 401，重试几轮就把同一来源的网关一起锁住，导致第 6 步之前网关已变成"无效"，联调结论被污染。
  3. **反向代理**：跨公网必须 HTTPS，而证书部署不在根契约范围内，运营很可能在前面挂一个反向代理做 HTTPS 终止。这时所有请求的来源 IP 都是代理，Spec 又有意不看 `X-Forwarded-For`，任何人发 10 个错误 token 就能锁死全部合法调用方。

  这条锁定的安全收益很小。RQ-001 已要求 token 至少 32 个字符，在线猜测本来就不可行；IPv6 下每个 /64 都有海量来源地址，加上"条目满时淘汰最早开始的窗口"，按单 IP 锁定拦不住有资源的攻击者。结果是代价落在合法调用方身上，攻击者却拦不住。

  另外，429 `too_many_requests` 不在接口约定第 3.3 节和第 4 节里，也不在 map 列出的共享约定中（路径、Bearer、两种 401 的 `code`、状态字段）。spec-002 和 spec-003 没有依据为它给出正确提示。
- **Evidence**：
  - spec RQ-004、RQ-003 第 1 步、RQ-001 的最短长度；
  - `GatewayOptions.cs` 的 `PollIntervalSeconds = 10`；
  - `GameServer-Interface.md` 第 3.3、3.4 节（其他状态码判为"不是合法的服务端"）；
  - `multi-spec-map.md` Overall Direction 第 2 条；
  - Appendix U 第 2、5 步。
- **Minimum correction**：二选一，并在 Spec 里写明取舍：
  - **有效 token 不受锁定**：限流只作用于认证失败的请求。这意味着放弃"锁定期内连正确猜测也拒绝"，靠 32 字符熵防猜测。
  - **保留锁定**：规定一条可观测、可恢复的路径，例如 429 带 `Retry-After`、文档写明轮换 token 后会触发锁定以及如何解除，必要时豁免 loopback。

  无论选哪种，都要把 429 的 `code` 与语义列入交给 spec-002 的共享约定，并在 AC-004 增加用例：同一来源先用旧 token 轮询，再换成新 token，验证新 token 的行为。

## CH-3: 放开传输限制后，服务端不再兜底凭据的传输安全，Spec 没有要求把新的信任边界写清楚

- **Risk**：low-risk
- **Failure and impact**：
  - **传输放行的后果**：`CredentialTransportGateMiddleware` 原本保证明文 HTTP 的口令只能来自 loopback。RQ-005 放行后，只要持有 token，任何来源走 HTTP 都能提交口令，同一个 token 本身也以明文传输。拿到 token 的一方同时获得三样东西：采信 `X-Forwarded-For`、绕过网关的维护开关与 PVF 一致性判断、不受传输限制。
  - **单一 token 的后果**：Spec 只定义一个 `GateToken`，网关和单机启动器共用。单机启动器的 `Launcher.ini` 一旦外泄，只能连同网关一起换 token（并触发 CH-2）。
  - **文档缺口**：接口约定第 2 节写了"服务端地址必须只对网关可达……跨公网时必须用 HTTPS"，但 RQ-013 要求的文档清单里没有这一条。运营读到"不设专用端口，凭 token 访问"之后，很可能把 HTTP 监听面直接暴露到公网。
  - **残留判定**：Spec 没有说明 `CredentialTransportGateMiddleware` 和 `CredentialEndpointMetadata` 是删除，还是保留后改为参考认证结果。如果保留并在里面重新判断 token，就出现了同一判定的第二份实现。
  - **为什么能等**：不影响功能验收，但等到运营照文档部署时就晚了，补救成本比现在高。
- **Evidence**：
  - `HttpApiApplicationExtensions.cs` 的 `CredentialTransportGateMiddleware` 与 `UseHttpApiMiddleware` 中间件顺序；
  - spec RQ-005、RQ-006、RQ-013；
  - 启动器仓 `GameServer-Interface.md` 第 2 节；
  - 父契约 Scope Out 中的"HTTPS 证书的部署"（只排除证书部署，不排除写明要求）。
- **Minimum correction**：
  - RQ-013 增加一条文档要求：`LauncherAuth` 监听面跨公网必须使用 HTTPS 且不宜暴露在公网 HTTP 上；token 视同凭据；网关和单机启动器共用 token 的影响与轮换方法。
  - RQ-005 写明传输中间件的去向：所有凭据端点都已强制 token，因此删除；如果保留，只能读取认证步骤写下的结果，不得重新比较 token。

## CH-4: 共用实现与派生字段没有指明归属，按现有引用方向只能在 HttpApi 里复制 GmWeb 的判定

- **Risk**：low-risk
- **Failure and impact**：
  - **引用方向**：`Dfo.Server.GmWeb` 引用 `Dfo.Server.HttpApi`，反过来不行（`Document/Architecture.md` 第 22–23 行、两个 csproj）。
  - **version 与 gamePorts**：RQ-007 要求这两项在 status 和 `server-info` 之间"共用同一份实现、不复制"，但现有实现在 GmWeb 里。`version` 取的是 `typeof(GmServerInfoEndpoints).Assembly`；`gamePorts` 的读取按其注释本身就是 `NetworkingModule` 的复制品（"Same reading and defaults as NetworkingModule"）。Spec 没有说共用实现放在哪里，实现者容易把它搬进 HttpApi，或者再加一份。
  - **admin**：派生规则要用到"GmWeb 已启用"和 `GmWeb:ListenUrl`，而它们的权威解析是 GmWeb 的 `GmWebOptions.FromConfiguration`（含合法性校验），HttpApi 引用不到。结果大概率是在 HttpApi 里重新解析一遍 GmWeb 的配置键，同一判定出现第二份实现，两边校验规则日后会漂移。
  - **admin 的取值本身**：默认 `GmWeb:ListenUrl` 是 `http://127.0.0.1:18081`，绑定 `0.0.0.0` 时会得到 `http://0.0.0.0:18081/gm/`，两种地址对远端网关后台都不可用。
  - **channel**：RQ-007 说"读同一份配置（`LauncherAuth:PublicChannel`）"，这会引导实现者重读配置。真源其实是 `IPublicEndpointSource.Snapshot.ChannelBootstrap`，它带 IPv4 与端口校验。
  - **限流器**：RQ-004 会新增一个按来源计数的窗口限流器，与 `GmWeb/GmLoginLimiter.cs` 并存。两者的容量策略正好相反：GM 的满了就拒绝，Spec 要求满了就淘汰。Spec 没说为什么不复用、两者的关系是什么。
  - **为什么能等**：编译期引用图会拦住循环引用，Plan 阶段可以定归属，所以不阻塞；但如果 Spec 不点名，"不复制"这条要求无法验收。
- **Evidence**：
  - `Server/src/Dfo.Server.GmWeb/GmServerInfoEndpoints.cs` 第 16–28 行；
  - `Server/src/Dfo.Server.GmWeb/GmWebOptions.cs`；
  - `Server/src/Dfo.Server.Networking/NetworkingModule.cs` 第 27–40 行；
  - `Server/src/Dfo.Server.Infrastructure/Configuration/PublicEndpointSource.cs`；
  - `Server/src/Dfo.Server.GmWeb/GmLoginLimiter.cs`；
  - `Dfo.Server.GmWeb.csproj` 与 `Dfo.Server.HttpApi.csproj` 的 `ProjectReference`。
- **Minimum correction**：
  - 指明 version、gamePorts 共用实现的归属层（HttpApi 或更低层），并说明 `admin` 由组合根（Host）根据 `GmWebOptions` 算好后提供，HttpApi 不解析 `GmWeb:*`。
  - `channel` 的来源改写为 `IPublicEndpointSource.Snapshot`。
  - 写明新限流器与 `GmLoginLimiter` 的关系：复用，或者给出不复用的理由。

## CH-5: 删掉 bootstrap 等于删掉了唯一免认证的就绪探针，替代方案和"仍在使用的任务脚本"都没交代

- **Risk**：low-risk
- **Failure and impact**：
  - **status 不能直接顶替**：bootstrap 只看 `HttpApiReadiness`、不要 token，全仓都把它当作"HTTP 已就绪"的探针，包括 `Tool/GameplayLoad/HostProcess.cs:216`、`Tool/WireSmoke/capture.py`、`EndToEndHostHarness.cs:355`、`CharacterizationHost.cs:218`、`ComponentLifecycleTests.cs:46`、`LauncherHttpHostStartupTests.cs:52/392`，以及多份部署记录里的"Launcher bootstrap ready"核验习惯。status 需要 token、游戏服务就绪和 PVF 摘要，三者缺一就返回 503，不能一对一顶替。具体例子：`ComponentLifecycleTests` 的 `(http: true, game: false)` 用例断言 HTTP 监听面返回 200，换成 status 只会得到 503。Spec 没说这类"只开 HTTP"的场景以后用什么证明监听面在工作。
  - **契约范围被收窄**：子契约 Scope In 明确包含"仍在使用的任务脚本"，RQ-012 却把 `Document/tasks/**` 整体划为历史资料，而且没有记录判定过程。其中 `Document/tasks/giant-dragon/Start-TestHost.ps1`、`Smoke.ps1`（2026-10-28 提交）、`Document/tasks/usage-quota-direct-events-20261010/deploy.ps1` 都在轮询 bootstrap。Appendix U 第 1 步"按服务端流程准备测试服务"如果沿用这类脚本，会一直卡在就绪等待上。这一项属于契约忠实度问题，需要评审裁定。
  - **执行模型规格的残留**：
    - `.rks-agent/tasks/serial-gameplay-executor/spec.md` 第 243 行（附录 A 行"启动器路由 3 条……`http:POST /api/launcher/v1/register`"）不在 RQ-010 的修改范围内，EV-004 又把 `.rks-agent/` 排除在搜索之外，这一行会悄悄过期；
    - `GmGameplayRouteTests` 的路由筛选只匹配 `/api/gm/`、`/gm/`、`/api/launcher/` 三个前缀，RQ-010 没有要求把 `/api/gate/` 加进去。
- **Evidence**：
  - 上列文件与行号；
  - `Server/tests/Dfo.Server.Host.Tests/GmGameplayRouteTests.cs` 第 61–94 行；
  - 子契约 Scope In 中迁移调用方那一条；
  - spec RQ-008、RQ-010、RQ-012、EV-004。
- **Minimum correction**：
  - 写明删除 bootstrap 之后，测试、工具和部署核验各用什么判断"HTTP 已就绪"，以及 HTTP 单开用例的新断言；
  - 对 `Document/tasks/**` 中仍引用旧路径的脚本，逐个给出"在用（迁移）/不在用（理由）"的判定；
  - RQ-010 同时覆盖执行模型规格的附录 A 那一行和路由测试的前缀筛选。

## CH-6: token 的取值语义、优先级和中间件顺序没写死，可能出现"已配置却永远匹配不上"或判定口径不一

- **Risk**：low-risk
- **Failure and impact**：
  - **优先级不是"环境变量最高"**：`ServerConfiguration.Load` 的顺序是 json → 环境变量 → 命令行 → `experience.json`。也就是说，命令行和 `experience.json` 都会覆盖环境变量。RQ-001 只说"环境变量覆盖 `appsettings*.json`"，这句话没错，但对另一个配置文件 `experience.json` 不成立。用户的原话是"环境变量优先"，Spec 应当写明是否接受这个例外。
  - **热加载没有定义**：`appsettings*.json` 是 `reloadOnChange: true`。token 和限流参数是启动时取一次快照，还是每个请求现读？Spec 没有定义。现读的话，32 字符校验只在启动时做，运行中改短的 token 会绕过它；快照的话，就要写明轮换必须重启。
  - **字符集与 trim 没有限定**：
    - Definitions 写"不做 trim 以外的任何变换"，没说 trim 作用在配置值、请求值还是两边；
    - 没有限定字符集。含空格或非 ASCII 的 token 能通过"≥32 个字符"的校验，却无法经 HTTP 头原样传输：Kestrel 默认拒绝非 ASCII 头值，`Bearer a b` 这样的值则无法解析。结果是 token 已配置，却永远不匹配。
  - **与监听边界的先后顺序**：Spec 没规定认证、限流与 `HttpListenerBoundaryMiddleware` 谁先执行。如果认证先执行，从 GM 端口访问 gate 路径会返回 401 并计入失败次数，而不是现有测试（`LauncherHttpHostStartupTests.cs:46`）期望的 404。
  - **可验收性**：
    - AC-001 如果在测试进程里真的去改环境变量，会与并行运行的 xunit 用例互相干扰；
    - AC-015"搜索 gate token 的测试固定值"没有可机械执行的搜索判据。
- **Evidence**：
  - `Server/src/Dfo.Server.Host/ServerConfiguration.cs` 第 18–24 行；
  - `Server/src/Dfo.Server.HttpApi/IHttpApiFeature.cs` 中的 `HttpListenerBoundaryMiddleware`；
  - `HttpApiApplicationExtensions.UseHttpApiMiddleware`；
  - spec Definitions、RQ-001、AC-001、AC-015。
- **Minimum correction**：
  - 把 token 定义为"去掉首尾空白后的配置值，限定为不含空白的可打印 ASCII（或 RFC 6750 token68）"，启动时校验；
  - 写明取快照还是热加载，以及相对命令行与 `experience.json` 的优先级；
  - 规定监听边界先于认证和限流执行，并补一条 AC：从 GM 端口访问 gate 路径返回 404 且不计数；
  - AC-001 改为拉起子进程 Host，或使用隔离的配置构建器；AC-015 给出具体的搜索命令或判据。
