# TASK-02 — gate 三端点（与 v1 并存）

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 新增 `GET /api/gate/v1/status`、`POST /api/gate/v1/register`、`POST /api/gate/v1/login`。v1 端点与 `CredentialTransportGateMiddleware` 暂时保留，由 TASK-03 删除。
  - 共享实现：`ServerRuntimeInfo`（GmWeb 改用）、`HostStartTime`、`GateAdminAddress`。
  - 对应 Plan TASK-02 行。覆盖 Spec RQ-002、RQ-003、RQ-004、RQ-006～RQ-010（gate 部分），AC-002～AC-009 中不依赖删除 v1 的部分，以及 AC-016 的单点判定。
- Owned boundary：
  - `Server/src/Dfo.Server.HttpApi/`；
  - `Server/src/Dfo.Server.GmWeb/GmWebModule.cs`、`GmServerInfoEndpoints.cs`；
  - `Server/tests/Dfo.Server.HttpApi.Tests/`；
  - `Server/tests/Dfo.Server.Host.Tests/` 中的 gate 用例，以及 `GmGameplayRouteTests.cs` 的豁免集合与前缀筛选；
  - `Server/tests/Support/`，可把 TASK-01 的 `GateTestToken` 挪到这里；
  - `.rks-agent/tasks/serial-gameplay-executor/spec.md` 中附录 A 的启动器路由行和附录 B 的 HTTP 路由行。
- Required checks：
  - `dotnet build Server/86JP.Server.slnx`，零警告；
  - 全量 `dotnet test Server/86JP.Server.slnx`，0 失败，跳过数只能是既有的条件跳过。
- Dependencies：TASK-01（已提交）。
- Result review：required。理由：TASK-03、TASK-04 以及启动器仓都依赖这些端点与 status 字段。共享实现的落位一旦错了，就是架构审核的阻断项，测试抓不到。

## Detailed Plan

工作目录：`E:\Project\DNF\DNF-JP-86-Server-gate`。TASK-01 已提供以下类型：`GateOptions`（含 `Launch`、`AdminUrl`、`TokenConfigured`、`Matches`）、`GateAuthFailureLimiter`、`GateAuthenticationMiddleware`、`GateEndpointMetadata`、`GateClientAddress`。

1. **`ServerRuntimeInfo`**：在 HttpApi 中新增 public static 类，提供两个成员：
   - `string Version`：把 `GmServerInfoEndpoints` 里的版本计算原样移过来。计算基准改成 HttpApi 程序集，取 InformationalVersion 中 `+` 之前的部分。先确认 HttpApi 与 GmWeb 的 InformationalVersion 相同：两者都由 `Directory.Build.props` 统一设置版本，确认后在 Result 中写明。
   - `IReadOnlyList<int> GamePorts(IConfiguration)`：把 server-info 现有的 `Networking:GamePorts` 读取原样移过来，包括 `NumberStyles.None`、1–65535 的范围、为空时默认 `[10011]`。

   `GmServerInfoEndpoints` 改为调用这两个成员，自身不再保留任何读取逻辑。补一个回归用例：默认配置下，server-info 的 `gamePorts` 为 `[10011]`。

2. **`HostStartTime`**：internal sealed，有一个 `DateTimeOffset Value` 属性。
   - 在 `HttpApiModule.ConfigureServices` 中用 `TryAddSingleton(sp => new HostStartTime(sp.GetRequiredService<TimeProvider>().GetUtcNow()))` 注册，放在 Enabled 判断之前。
   - `HttpApiStartupService` 增加一个构造参数 `HostStartTime`，保证它在 Host 启动时构造。

3. **`GateAdminAddress`**：在 HttpApi 中定义 `public sealed record GateAdminAddress(string Url)`。
   - `GmWebModule.ConfigureServices` 中加一行 `services.AddSingleton(new GateAdminAddress(new Uri(options.ListenUrl!, "gm/").AbsoluteUri))`。GmWeb 未启用时，HttpApi 不会调用这个 feature 的 `ConfigureServices`，因此不会注册。动手前先确认这一点。
   - 在 `GmWebModule.cs` 中写一行注释，说明为什么不走 `IHttpApiFeature`（见 Plan）。

4. **gate 端点**（新文件 `GateEndpoints.cs`）
   - 定义路径常量：`GateRoutes.Prefix = "/api/gate/v1"`，以及 `Status`、`Register`、`Login`。
   - 在 `MapHttpApiEndpoints` 中，沿用现有的 listener 分组方式，再加一组 `MapGroup(GateRoutes.Prefix)`，带 `HttpListenerScope` 与 `GateEndpointMetadata.Instance`。
   - **status**：`MapGet("/status", …)`。依赖：`HttpApiReadiness`、`IGameServerReadiness`、`IContentArchiveIdentity`、`IPublicEndpointSource`、`GateOptions`、`IEnumerable<GateAdminAddress>`、`HostStartTime`、`IConfiguration`。逻辑：
     - HTTP 未就绪或游戏服务未就绪，返回 503；
     - 取 sha，结果为 null 或空白，或抛出取消以外的异常，返回 503。异常只记 Warning，不带消息体以外的敏感信息；
     - 其余情况返回 200，JSON 字段与命名按 Spec RQ-007。`online` 不输出；`admin` 为 null 时省略，用 `JsonIgnore(WhenWritingNull)` 或匿名对象分支实现；`startedAt` 用 `HostStartTime.Value`，序列化为 ISO 8601。
     - 元数据：`OutsideGameplay("不碰玩法状态的 HTTP 路由：配置、档案摘要与就绪标志")`。
   - **register / login**：`MapPost("/register", RegisterAsync)`、`MapPost("/login", LoginAsync)`，元数据为 `EnqueuesItself`，`HttpRouteOperation` 与 v1 相同。不带 `CredentialEndpointMetadata`，因为 gate 请求已经认证。
     - 在 `RegisterAsync` / `LoginAsync` 中，若 `context.Features.Get<GateClientAddress>()` 存在，用 Information 级别记一行"gate register/login from {ClientAddress}"，不记 loginId 以外的内容，loginId 本身也不记。v1 请求没有这个特性，不记录，行为不变。
   - 管线顺序：认证中间件已在 TASK-01 接好。确认 gate 请求经过 `CredentialTransportGateMiddleware` 时，因为没有 `CredentialEndpointMetadata` 而直接放行。

5. **执行模型**
   - `GmGameplayRouteTests`：前缀筛选加入 `/api/gate/`，`Exempt` 集合加入 `"GET /api/gate/v1/status"`。bootstrap 暂时保留，TASK-03 移除。gate register/login 要在判据中被识别为 HTTP CMD。如果判据用路由文本拼 CMD 类型，就核对 `http:POST /api/gate/v1/register` 能被接受。
   - 附录 B 的 HTTP 路由行加入 status，理由同上。
   - 附录 A 的启动器路由行写成过渡口径：v1 三条加 gate 三条，status 豁免。TASK-03 改成最终口径。

6. **测试**
   - HttpApi.Tests，用 `ApiHarness`：
     - 配置 `LauncherAuth:GateToken = GateTestToken.New()`，注册返回固定 64 位十六进制的 `IContentArchiveIdentity` 替身。
     - 新增 `SendAsync` 的 bearer 参数。
   - status 的字段集合与类型：没有 `online`；`login` 为 `/api/gate/v1`；`channel` 等于登录响应中的 channel；`admin` 的三种情况：
     - `AdminUrl` 显式配置，取配置值；
     - 未配置但注册了 `GateAdminAddress`，取推导值；
     - 两者都没有，省略该字段。
   - status 返回 503 的四种情况：HTTP 未就绪、游戏服务未就绪、sha 为 null、sha 抛出异常。
   - gate register/login 的成功与错误码，与 v1 的同类用例对照一致：201、400 字段错误、409、200、401 `invalid_credentials`、503。
   - 远端 HTTP 加有效 token 调 gate register/login，成功，不出现 `secure_transport_required`（AC-005 的 gate 部分）。
   - 未配置 token 时，三个 gate 端点都返回 404，并且不调用凭据读取器（AC-002）。
   - 限流端到端：
     - 同一来源 10 次错误 token 后，第 11 次返回 429；此时正确 token 访问 status、register、login 都正常；
     - 带正确 token 连续 20 次登录得到 `invalid_credentials` 后，第 1 次错误 token 仍返回 401（AC-004）。
   - `X-Forwarded-For`：有效请求的登录日志含 XFF 的 IP；无效请求的日志中没有该 IP（AC-006）。
   - 方法不匹配：`GET /api/gate/v1/login` 返回 405，不调用凭据读取器，不计入限流。
   - Host.Tests：
     - 在真实 Host 中，status 的 `version`、`gamePorts` 与 GM `server-info` 一致；`pvfSha256` 在有 PVF 的用例中与 server-info 一致，没有 PVF 时按条件跳过，沿用现有的 PVF 跳过方式；
     - 在 GmWeb 端口上访问 `/api/gate/v1/status` 返回 404，并且不计入限流（AC-004 最后一条）。
   - 代码检查：全仓只有 `GateOptions.Matches` 一处 token 比较（AC-016 的单点部分）。
   - 补 TASK-01 快审 R-1：先让最先插入的键过期并重置窗口，再填满容量，断言被淘汰的是开始时间最早的条目，而不是最先插入的；把 `FullLimiterPrefersDroppingExpiredWindows` 改名，使名称与实际约束一致。

7. **检查**：按 Required checks 执行。全量测试的输出存到 `E:\Project\DNF\DNF-JP-86-Launcher\.rks-agent\tasks\gate-api-and-standalone-launcher\attempts\spec-001-server-gate-api\evidence\task-02-tests.log`，只保留摘要行与失败详情，并在 Result 中引用。

## Result

- **Outcome**：done（执行第 1 轮；改动在服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，基线 `8ccb5019b`，未提交）。
- **Changed**：
  - 新增 `Server/src/Dfo.Server.HttpApi/ServerRuntimeInfo.cs`（public static）：`Version`（HttpApi 程序集 InformationalVersion 取 `+` 之前）、`GamePorts(IConfiguration)`（`NumberStyles.None`、1–65535、为空默认 `[10011]`）、`ChannelPort(IConfiguration)`（缺失 7001，非法 null）。读取口径从 `GmServerInfoEndpoints` 原样移入。
  - `Server/src/Dfo.Server.GmWeb/GmServerInfoEndpoints.cs`：改为调用 `ServerRuntimeInfo`，自身不再有版本与端口解析；JSON 字段与顺序不变。
  - 新增 `HostStartTime.cs`（internal sealed，`Value`）；`HttpApiModule.ConfigureServices` 在 `Enabled` 判断之前用工厂 `TryAddSingleton`（取 `TimeProvider.GetUtcNow()`）；`HttpApiStartupService` 增加构造参数 `HostStartTime`。
  - 新增 `GateAdminAddress.cs`（`public sealed record GateAdminAddress(string Url)`）；`GmWebModule.ConfigureServices` 注册 `new Uri(options.ListenUrl!, "gm/").AbsoluteUri`，并用注释写明不走 `IHttpApiFeature` 的理由。
  - 新增 `GateEndpoints.cs`：`GateRoutes`（`Prefix`/`Status`/`Register`/`Login`）、`GateEndpoints.StatusAsync`、`GateEndpoints.LogCaller`、`GateStatusResponse`（`admin` 为 null 时由 `JsonIgnore(WhenWritingNull)` 省略，无 `online`）。
  - `HttpApiApplicationExtensions.cs`：
    - `MapHttpApiEndpoints` 在 listener 分组内加 `MapGroup("/api/gate/v1")`，带 `GateEndpointMetadata`，并继承 `HttpListenerScope`。
    - status 标 `OutsideGameplay("不碰玩法状态的 HTTP 路由：配置、档案摘要与就绪标志")`。
    - register/login 复用原处理函数，元数据为 `EnqueuesItself(Http, Register/Login)`，不带 `CredentialEndpointMetadata`。
    - 两个处理函数加 `ILoggerFactory` 参数，入口调用 `LogCaller`：只有带 `GateClientAddress` 特性（即 gate 已认证）时，以 Information 记 `Gate {Operation} from {ClientAddress}.`，不记 loginId。
    - 三处重复的 503 收为 `Unavailable()`，内容不变。
    - v1 三端点与 `CredentialTransportGateMiddleware` 保留。
  - `HttpApiReadiness.cs`（`HttpApiStartupService`）：LauncherAuth 启用且 token 未配置时，记 Warning `LauncherAuth is enabled but 'LauncherAuth:GateToken' is not set; the gate endpoints answer 404.`。该服务只在 LauncherAuth 启用时注册。
  - 测试支撑：
    - 新增 `Server/tests/Support/GateTestToken.cs`（`Dfo.Server.Testing.GateTestToken.New()`，用 `RandomNumberGenerator` 生成 43 个字符的 base64url），HttpApi.Tests 与 Host.Tests 的 csproj 链接它。
    - HttpApi.Tests 内原 `GateTestToken.Options` 改名为 `GateTestOptions.Create`。`GateOptions` 是 internal，Host.Tests 看不到，所以这部分不能一起上移。
    - `HttpApiPipelineTests` 的私有 `ApiHarness` 与各替身原样抽到新文件 `ApiHarness.cs` 共享，并扩展：
      - `gateToken`、`configuration`、`configureServices` 参数；
      - 全部 gate 配置键显式置空，挡住进程环境变量；
      - `bearer`、`forwardedFor` 发送参数；
      - 可控的 `StubGameReadiness`、计数的 `StubArchiveIdentity`（默认固定 64 位十六进制），凭据读取器加 `Registrations` 计数；
      - 响应体为空时不解析 JSON。
  - 新增 `Server/tests/Dfo.Server.HttpApi.Tests/GateEndpointTests.cs`（27 个用例）与 `Server/tests/Dfo.Server.Host.Tests/GateHttpHostTests.cs`（5 个用例），与 AC 的对应见 Checks。
  - `GateAuthenticationTests.cs`：
    - 补快审 R-1 用例 `FullLimiterEvictsByWindowStartNotByInsertionOrder`：最先插入的键过期后在原位重置，满容量时被淘汰的是开始最早的另一个键。
    - `FullLimiterPrefersDroppingExpiredWindows` 改名为 `FullLimiterDropsAnExpiredEarliestWindowAndKeepsTheLiveOnes`（R-2）。
  - `GmGameplayRouteTests.cs`：
    - 前缀筛选加 `/api/gate/`；
    - `Exempt` 按序加入 `"GET /api/gate/v1/status"`，bootstrap 暂留；
    - 过渡期断言：`http:` CMD 恰为 v1 与 gate 的 register/login 共 4 条；`EnqueuesItself` 5 条；操作集合为枚举全集再加一次 `Register`、`Login`。
  - `.rks-agent/tasks/serial-gameplay-executor/spec.md`：
    - 附录 A 启动器路由行改为过渡口径：共 6 条，4 条 HTTP CMD，v1 bootstrap 与 gate status 2 条豁免。
    - 附录 B「不碰玩法状态的 HTTP 路由」行加入 `GET /api/gate/v1/status`，并说明它另读与 `server-info` 同源的配置、档案摘要及公共端点快照。
- **Why**：
  - **计划前提核对**：
    - HttpApi 与 GmWeb 的 InformationalVersion 相同：两者 `obj/.../*.AssemblyInfo.cs` 都是 `0.2.13+8ccb5019bab75a79370faffcce94266ac58ba386`，版本只来自 `Server/Directory.Build.props` 的 `VersionPrefix`。
    - GmWeb 未启用时不注册 `GateAdminAddress`：`HttpApiHostingExtensions.ConfigureHttpApi` 只对 `Enabled` 的 feature 调用 `ConfigureServices`（`active` 过滤）；生产的唯一入口 `ServerComposition` 也经过它。
    - gate 请求经过 `CredentialTransportGateMiddleware` 时直接放行：gate 端点不带 `CredentialEndpointMetadata`。用例证实，远端明文 HTTP 加有效 token 的结果与 v1 逐字节一致。
  - **偏离 1（`ServerRuntimeInfo` 多一个 `ChannelPort`）**：server-info 的 `channelPort` 与 `gamePorts` 共用同一个端口解析规则。只移 `GamePorts` 会在 GmWeb 留下第二份解析，违背"自身不再保留任何读取逻辑"和 RQ-007 的"不复制"。`networkEnabled` 没有共用规则，仍留在 server-info。语义不变。
  - **偏离 2（补 RQ-002 的启动 Warning）**：Spec RQ-002 与 AC-002 要求"启用 LauncherAuth 但未配置 token 时，启动时记一条 Warning"。TASK-01 与本单元的 Detailed Plan 都没有安排，代码中也没有。它放在只在 LauncherAuth 启用时注册的 `HttpApiStartupService` 中，条件正好吻合，日志不含 token 值。这是本单元覆盖范围（RQ-002）内的最小补齐。
  - **偏离 3（server-info 默认 `gamePorts` 回归用例的位置）**：放在 Host.Tests 的 `GateHttpHostTests.Server_info_reports_the_default_game_port_when_none_is_configured`，没有放进 `GmServerInfoHttpTests.cs`，因为后者不在 Owned boundary 内。
  - **偏离 4（`ApiHarness` 抽成共享文件）**：计划要求在 HttpApi.Tests 中"用 `ApiHarness`"，而它原是 `HttpApiPipelineTests` 的私有嵌套类。原样外提后两个测试类共用，`HttpApiPipelineTests` 的用例未改。传入日志捕获器时，最低级别设为 Trace，使"任何日志都不含某值"的断言也覆盖 Debug 级。原 `UnexpectedCommandFailureReturnsSafeInternalError` 在更严的级别下仍然通过。
  - status 取摘要时抛出的异常只记 Warning 和异常类型名，不记消息与堆栈，因为消息可能含部署路径。取消异常照常抛出，交给 `HttpApiExceptionMiddleware`。
  - `startedAt` 用偏移为零的 `DateTimeOffset`，序列化为 `…+00:00` 形式的 ISO 8601，启动器约定中的 `DateTimeOffset?` 可以直接解析。
  - 405：除计划所列的 `GET /api/gate/v1/login` 外，另外验证了 `POST /api/gate/v1/status`：同样返回 405，不认证、不计数。
- **Checks**：
  - **TDD 适用性**：gate 端点、status 字段与 503、限流端到端、XFF 日志、405、启动 Warning 都是外部可见的契约，并被 TASK-03、TASK-04 和启动器仓依赖，适用 TDD。`ServerRuntimeInfo` 外移和 `HostStartTime` 注册属于结构演进，由既有的 server-info 用例、编译和新增的回归用例验证。
  - **RED（端点）**：
    - 做法：先完成结构改动（共享实现、`HostStartTime`、`GateAdminAddress`），但不映射端点。
    - 命令：`dotnet test Server/tests/Dfo.Server.HttpApi.Tests --no-build --filter "FullyQualifiedName~GateEndpointTests|FullyQualifiedName~FullLimiter"`。
    - 结果：失败 27、通过 3。26 个失败是状态码不符，实际为 404（路由不存在）；1 个失败是路由返回无响应体的 404，而期望的是 gate 的 `not_found` JSON。通过的 3 个是限流器单元测试；其中 R-1 用例是对既有正确实现的测试补强，不算 RED。
  - **GREEN（端点）**：同一命令通过 30、失败 0；HttpApi.Tests 全部 145 个通过。
  - **RED（启动 Warning）**：
    - 命令：`dotnet test Server/tests/Dfo.Server.Host.Tests --no-build --filter "FullyQualifiedName~GateHttpHostTests|FullyQualifiedName~GmGameplayRouteTests|FullyQualifiedName~GmServerInfoHttpTests"`。
    - 结果：失败 1、通过 11、跳过 2。失败的是 `Without_a_gate_token_..._the_host_warns`，`Assert.Single` 找不到 Warning。
  - **GREEN（启动 Warning）**：加入 Warning 后，通过 12、失败 0、跳过 2，两个跳过都是 PvfFact 条件跳过。
  - **路由判据输出**：`Every_gm_and_launcher_route_is_a_cmd_or_a_listed_exemption` 的 detailed 日志中有：
    - `GET /api/gate/v1/status -> outside: …`
    - `POST /api/gate/v1/login -> http:POST /api/gate/v1/login`
    - `POST /api/gate/v1/register -> http:POST /api/gate/v1/register`

    确认 `RoutePattern.RawText` 是完整路径。
  - **AC 覆盖**（GE 指 `GateEndpointTests`，GH 指 `GateHttpHostTests`）：
    - **AC-002**：
      - GE `WithoutAConfiguredTokenEveryGatePathIsNotFoundWithoutReadingAnything`：带或不带 Authorization 都返回 404 `not_found`；不读请求体，不调用凭据读取器和档案摘要，不计数。
      - GH `Without_a_gate_token_…_the_host_warns`：真实 Host 中返回 404，且恰有一条 Warning。
    - **AC-004（端到端部分）**：
      - GE `TheValidTokenReachesEveryGateEndpointFromAThrottledSource`：10 次 401 后出现 429；正确 token 下 status 返回 200、register 201、login 200。
      - GE `WrongPasswordsBehindTheValidTokenAreNotTokenFailures`：20 次 `invalid_credentials` 后，第 1 次错误 token 仍返回 401。
      - GH `Gate_paths_on_the_gm_listener_are_not_found_and_not_counted`：在 GmWeb 端口请求 12 次都是 404 之后，LauncherAuth 端口的错误 token 仍返回 401。
      - 窗口、容量和配置项沿用 TASK-01 的单元测试，另新增 R-1 用例。
    - **AC-005（gate 部分）与 RQ-009**：GE `GateCredentialRoutesAnswerAsTheV1RoutesDo`，共 12 个场景：
      - 201、400 字段错误、409；
      - 400 坏 JSON、`{}`、`null`；
      - HTTP 未就绪 503、游戏未就绪 503；
      - 200、401 `invalid_credentials`、400。

      gate 请求以远端明文 HTTP 发送，状态码与响应体都与 v1 逐字节相同，CMD 调用次数也相同。
    - **AC-006**：GE `CredentialLogsNameTheForwardedClientOfAValidRequestOnly`（Trace 级捕获）：
      - 无效请求带 XFF 时返回 401，日志中没有该 IP，计数记在连接地址上；
      - 有效请求的 login 日志含 XFF 的最后一跳；
      - register 带不可解析的 XFF 时，日志中为连接地址；
      - 日志中不含 loginId 与 token。
    - **AC-007**：
      - GE `StatusReportsTheContractFieldsWithoutOnline`：字段恰为 9 项且没有 `online`；类型正确；`login` 为 `/api/gate/v1`；`startedAt` 等于 `HostStartTime` 且偏移为零；按启动器约定第 3.1 节逐条断言。
      - GE `StatusChannelIsTheChannelALoginAnswers`。
      - GE `StatusAdminIsTheConfiguredAddressElseTheContributedOneElseOmitted`：显式配置、贡献、省略三种情况。
      - GH `Status_reports_the_version_game_ports_and_archive_digest_that_server_info_reports`：同一 Host 中 `version`、`gamePorts`、`pvfSha256` 与 server-info 相同；`admin` 由 GmWeb 监听地址推导为 `<GmWeb>/gm/`；配置了 token 时没有 Warning。
      - GH `Status_reports_the_real_archive_digest_…`：PvfFact，本机没有 PVF，按条件跳过。
      - GH `Server_info_reports_the_default_game_port_when_none_is_configured`：结果为 `[10011]`。
    - **AC-008**：GE `StatusIsUnavailableUntilHttpGameAndTheArchiveDigestAreReady`，覆盖 5 种情况：HTTP 未就绪、游戏未就绪、摘要为 null、摘要为空白、摘要抛异常。都返回 503 `service_unavailable`，响应体与 login 的 503 逐字节相同。抛异常时有 Warning，且只含异常类型名。
    - **405**：GE `MethodMismatchIsMethodNotAllowedWithoutAuthenticationOrCounting`。`GET …/login` 与 `POST …/status` 各请求 11 次，都返回 405，不调用凭据读取器和档案摘要；之后错误 token 仍返回 401。
    - **AC-009（gate 部分）**：`GmGameplayRouteTests` 通过；附录 A、B 的 diff 与判据一致。
    - **AC-016（单点部分）**：
      - 在 `Server/src` 中检索 `FixedTimeEquals`，命中 3 处：`GateOptions.cs:72`（gate token）、`LoginSessionRegistry.cs:192`（登录票据）、`PasswordCredentialService.cs:54`（口令）。后两处与 gate token 无关。
      - 检索 `GateToken|TokenKey|tokenSha256` 与 gate 相关的 `.Matches(`：token 判定只有 `GateOptions.Matches`，唯一调用点是 `GateAuthenticationMiddleware.cs:37`。
  - **构建**：`dotnet build Server/86JP.Server.slnx`，0 警告，0 错误。
  - **全量测试**：`dotnet test Server/86JP.Server.slnx --no-build`，exit 0。合计通过 9661、失败 0、跳过 1059。TASK-01 时跳过 1058，多出的 1 个是新增的 PvfFact 条件跳过，没有其他新增跳过。各程序集结果（通过/失败/跳过）：
    - Pvf：73/0/9
    - HttpApi：145/0/0
    - Infrastructure：675/0/360
    - DbMigrate：25/0/0
    - Networking：189/0/22
    - Protocol：2081/0/60
    - Host：220/0/14
    - Application：5796/0/594
    - Persistence：457/0/0
  - **证据位置**：
    - 摘要与 RED/GREEN 记录：`../evidence/task-02-tests.log`。
    - 原始输出：`C:\Users\Gloria\AppData\Local\Temp\claude\093ab855fc578072\c781df52-7aaf-41e4-88dd-ad5e56281e0c\scratchpad\task02-full-tests.log`，同目录还有 `task02-red.log`、`task02-green.log`、`task02-host-red.log`、`task02-host-green.log`。
- **Remaining**：
  - TASK-03 需要删除 v1、`CredentialTransportGateMiddleware`、`CredentialEndpointMetadata`、`BootstrapResponse`，并改为最终口径：
    - `GmGameplayRouteTests` 的过渡断言：4 条 `http:`、5 条 `EnqueuesItself`、操作集合多出的一次 Register/Login、bootstrap 豁免；
    - 附录 A 的过渡行；
    - `HttpApiPipelineTests` 的 v1 用例迁到 gate。
  - 真实 PVF 下 status 与 server-info 的 `pvfSha256` 是否一致：本机没有 PVF，只做了条件跳过，需要在有 PVF 的环境运行一次。

## Result Review

### Independent Quick Review — 第 1 轮（对应执行第 1 轮）

```yaml
kind: rks-review
verdict: approved
```

- **评审对象**：TASK-02 Contract Revision 1（无 amendment）的执行第 1 轮 Result；服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，基线 `8ccb5019b` 之上的未提交改动（13 个修改文件 + 8 个新增文件，`git status` 于本轮评审时读取）。
- **范围与准则**：Task Unit 快审（reviewing-work `task-unit` + `code`，仅限本单元的局部缺陷）。依据 spec.md Definitions、RQ-002～RQ-010、RQ-015，plan.md「Approach and Shared Decisions」，服务端仓 `Document/ArchitectureReview.md`。评审者独立于计划与实现。
- **复核命令**（本轮实际运行）：
  - `dotnet test Server/tests/Dfo.Server.HttpApi.Tests`：通过 145、失败 0、跳过 0。
  - `dotnet test Server/tests/Dfo.Server.Host.Tests --filter "FullyQualifiedName~Gate|FullyQualifiedName~GmGameplayRoute"`：通过 11、失败 0、跳过 2（`Status_reports_the_real_archive_digest_…` 与 `Startup_writes_and_the_gm_bootstrap_…`，均为 PvfFact 条件跳过）。
  - 全量构建与全量测试未重跑，引用 Result 与 `../evidence/task-02-tests.log`。

#### 逐项核对

1. **status 字段与语义**：符合。
   - `GateStatusResponse` 共 9 个字段，没有 `online`；`admin` 用 `[property: JsonIgnore(WhenWritingNull)]` 省略。取值为 `options.AdminUrl ?? admins.FirstOrDefault()?.Url`；TASK-01 已把空白的 `AdminUrl` 归一为 null，所以三种情况都成立。`GmWebOptions` 要求 `ListenUrl` 的 path 恰为 `/`，因此 `new Uri(ListenUrl, "gm/")` 与 RQ-007 的"去掉末尾 `/` 后加 `/gm/`"等价。
   - 503 的分支：先判 HTTP 与游戏的就绪标志；摘要抛出非取消异常时捕获，只记类型名；摘要为 null 或空白时返回 503；三处都复用 `Unavailable()`，响应体与 login 的 503 相同。
   - `startedAt`：`HostStartTime` 在 `Enabled` 判断之前以工厂 `TryAddSingleton` 注册，并作为 `HttpApiStartupService` 的构造参数，因此在 Host 启动、解析 hosted service 时构造。检索 `Server/src`，没有已有的"启动时间"事实，不构成第二真源。
2. **共享实现的架构合规**：符合。
   - `ServerRuntimeInfo` 是搬迁：GmWeb 中的 `Version` 字段和 `Port`/GamePorts 解析已删除，`server-info` 只调用共享实现；字段名、顺序与 `channelPort` 的口径都不变。偏离 1 把 `ChannelPort` 一并移入，避免 GmWeb 留下第二份 `Port` 解析，合理。
   - `GateAdminAddress` 由 `GmWebModule.ConfigureServices` 经 DI 贡献，没有给 `IHttpApiFeature` 增加 admin 概念。已核对 `ConfigureHttpApi` 只对 `active`（Enabled）的 feature 调用 `ConfigureServices`。依赖方向为 GmWeb → HttpApi。
   - 没有发现新的同义判定或平行状态。
3. **gate register/login 与 v1 等价**：符合。
   - gate 组只加 `GateEndpointMetadata` 与 `EnqueuesItself`，不带 `CredentialEndpointMetadata`，处理函数与 v1 共用。
   - `LogCaller` 只在 `GateClientAddress` 特性存在时记日志。该特性只在 `GateAuthenticationMiddleware` 中 `Matches` 成功后设置，因此无效请求的 XFF 不会进入日志；日志内容不含 loginId。
   - `GmGameplayRouteTests` 的过渡断言（4 条 `http:`、5 条 `EnqueuesItself`、操作集合多一次 Register/Login、status 豁免、bootstrap 暂留）与附录 A 的过渡行、附录 B 加入 status 的写法一致。
4. **4 条偏离**：均合理。
   - 偏离 1：见第 2 项。
   - 偏离 2：启动 Warning 放在 `HttpApiStartupService`，该服务只在 `LauncherAuth:Enabled` 时注册（`HttpApiModule` 中 `if (!options.Enabled) return;` 之后），触发条件与 RQ-002 吻合。消息只含键名 `GateOptions.TokenKey`，不含 token。Host 测试断言恰有一条，有 token 时没有。
   - 偏离 3：位置受 Owned boundary 约束，理由成立。
   - 偏离 4：已核对 `HttpApiPipelineTests` 的 diff 只删除了嵌套的 harness 与替身类型，没有删除任何 `[Fact]`/`[Theory]`。
5. **测试能否抓住错误实现**：主要分支都能抓住。
   - admin：Configured 用例同时注册了贡献值，能抓优先级写反。
   - 503 的 5 个分支：漏判任一就绪标志会得到 200；不捕获异常会得到 500；摘要为 null 或空白时不拦截会得到 200。这些都会让测试变红。
   - 限流端到端、20 次 `invalid_credentials` 之后仍为 401、GmWeb 端口请求 12 次不计数、405 不计数，都有效。
   - R-1 用例中，被重置的键保留在插入序首位；若按插入顺序淘汰，`restarted` 会被逐出，断言失败。能抓住。
6. **改动范围**：没有越界。改动都在 Owned boundary 内。`Dfo.Server.Host.Tests.csproj` 增加的 Support 链接，是把 `GateTestToken` 上移到 `Server/tests/Support/` 的必要配套。`serial-gameplay-executor/spec.md` 只改了附录 A 启动器行与附录 B HTTP 路由行。

#### 发现（均不阻断）

- **N-1（低，测试与声明不符）**：Result 称 AC-008 的用例验证了"抛异常时 Warning 只含异常类型名"，但 `StatusIsUnavailableUntilHttpGameAndTheArchiveDigestAreReady` 只断言日志含 `IOException`，没有断言异常消息 `archive sentinel failure` 不在日志中。如果把 `error` 对象传给 `LogWarning`，用例仍然通过。实现本身正确。建议补一条 `DoesNotContain("archive sentinel failure")`。
- **N-2（低，测试缺口）**：没有用例固定"`startedAt` 在 Host 启动时确定，而不是在首次 status 请求时"。去掉 `HttpApiStartupService` 的 `HostStartTime` 参数后，所有测试仍然通过，目前只靠结构保证（plan CH-5）。可在 Host.Tests 中断言 `startedAt` 早于首次请求前记录的时间，也可以接受现状。
- **N-3（信息）**：`Networking:GamePorts` 的读取，除 `ServerRuntimeInfo` 外，`NetworkingModule`、`PublicEndpointSource`、`ApplicationModule`、`InfrastructureModule` 各有一份，这是本单元之前就存在的状况，不在 RQ-007 的共用范围内，本单元也没有新增。原注释"Same reading and defaults as NetworkingModule"随搬迁删除，新的文档注释没有提到这层关系，仅作提示。
- **N-4（信息）**：`admins.FirstOrDefault()` 在出现多个贡献者时会静默取第一个。目前只有 GmWeb 一个贡献者，没有实际影响。

#### 阻断发现

无。

## Controller Disposition

- 快审结论 approved。
- 服务端提交 `07f42443f`。
- 快审的 N-1（AC-008 异常消息不进日志的断言）和 N-2（startedAt 在启动时确定的用例）并入 TASK-03 第 7 步。
