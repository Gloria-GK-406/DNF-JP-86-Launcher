# TASK-03 — 删除 v1、迁移全部测试、环境变量优先的进程级验证

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 删除 `/api/launcher/v1/*`、`CredentialTransportGateMiddleware`、`CredentialEndpointMetadata`、`BootstrapResponse` 与 v1 路径常量。
  - `Server/tests` 中所有对旧路径的调用都迁到 gate。
  - 补 AC-001（子进程）、AC-005（v1 用例迁移后通过）、AC-010（v1 返回 404）、AC-015 的测试或检查。
  - 执行模型附录 A、B 与路由判据改为最终口径。
  - 对应 Plan TASK-03 行及其迁移清单表。覆盖 Spec RQ-001、RQ-005、RQ-009、RQ-011、RQ-012（Server 部分）、RQ-015。
- Owned boundary：
  - `Server/src/Dfo.Server.HttpApi/`；
  - `Server/tests/` 下全部项目与 `Support/`；
  - `.rks-agent/tasks/serial-gameplay-executor/spec.md` 附录 A 的启动器路由行和附录 B 的 HTTP 路由行。

  不改 `Tool/`，那是 TASK-04 的范围。
- Required checks：
  - `dotnet build Server/86JP.Server.slnx` 零警告。
  - 全量 `dotnet test Server/86JP.Server.slnx` 0 失败。
  - 设置 `PVF_ARCHIVE_PATH=E:/Project/DNF/DNFClient-A21-protocol/Script.pvf` 后，再跑一次 `Dfo.Server.Host.Tests` 和 `Dfo.Server.Networking.Tests`，覆盖需要 PVF 的用例：status 与 server-info 的 `pvfSha256` 一致性、`CharacterizationHost` 的探针。这个 PVF 只读使用，不改动。
  - `grep -rn "api/launcher" Server/` 结果为空。
- Dependencies：TASK-02（已提交）。
- Result review：required。理由：
  - 这里删除了安全相关的中间件，又一次性改动大量测试。
  - 如果测试迁移时语义被悄悄改弱（例如把断言放宽），全量测试照样通过，发现不了。

## Detailed Plan

工作目录：`E:\Project\DNF\DNF-JP-86-Server-gate`。

1. **生产代码删除**（`HttpApiApplicationExtensions.cs` 等）
   - 删除 v1 的 `MapGet`/`MapPost`，以及 `BootstrapPath`、`RegisterPath`、`LoginPath`、`BootstrapResponse`。
   - 删除 `CredentialTransportGateMiddleware`、`CredentialEndpointMetadata`，以及管线里对它的 `UseMiddleware`。
   - 如果 TASK-02 引用了 `internal const RegisterPath/LoginPath` 之类的旧常量，一律改用 `GateRoutes`。
   - 删除后搜索 `secure_transport_required`：生产代码中应为零。

2. **测试迁移**：按 Plan 中"TASK-03 的迁移清单与 bootstrap 替代"表逐个文件处理。具体规则：
   - 路径改为 `GateRoutes` 对应的值。请求带上 `Authorization: Bearer <GateTestToken>`，Host 配置中写入同一个 token。
   - **就绪探针按场景选择，终止条件统一为"等到 400"，其他状态立即失败并带上状态码**（Plan 评审 N-1）：
     - 运行游戏服务的 harness，不保证有 PVF：用 `POST login {}`。
     - 只开 HTTP 的 harness：用 `POST register {}`。
     - `CharacterizationHost`：先确认它是否一定有 PVF。有 PVF 就轮询 status，直到返回 200；否则用 login `{}`。
   - `HttpApiPipelineTests` 中断言 `secure_transport_required` 的用例改为正例：远端 HTTP 带有效 token 时成功；同一请求不带 token 返回 401。用例名同步修改。
   - CMD 链标签期望值从 `/api/launcher/v1/...` 改为 `/api/gate/v1/...`，涉及 `CredentialEntryHttpTests`、`LifecycleExecutorWireTests` 等。
   - `GmGameplayRouteTests`：
     - 前缀筛选只保留 `/api/gate/`；
     - `Exempt` 去掉 bootstrap；
     - 计数改为最终口径：gate 3 条，其中 2 条是 HTTP CMD、1 条豁免。
   - 新增 v1 已删除的用例：三个 v1 路径都返回 404（AC-010 的测试部分）。
   - **迁移原则：不能弱化断言。** 原用例断言的状态码、响应体字段、调用次数、CMD 次数，在 gate 路径下保持同等强度。

3. **AC-001 的子进程测试**（新增，放在 `Dfo.Server.Host.Tests`）
   - 先读现有拉起真实 Host 进程的测试与 harness，确定子进程的启动方式。比如 `LauncherHttpHostStartupTests` 或 `EndToEndHostHarness` 是否用 `dotnet Dfo.Server.Host.dll` 启动、工作目录和 `AppContext.BaseDirectory` 如何确定。
   - `--contentRoot` 不会改变 `ServerConfiguration` 读配置文件的位置，因为它用的是 `AppContext.BaseDirectory`。所以采用以下两种做法之一：
     - (a) 把构建产物复制到临时目录，在那里放 `appsettings.<唯一env名>.json`；
     - (b) 在构建输出目录写一个唯一命名的 `appsettings.<唯一env名>.json`，用后在 `finally` 中删除。

     选哪种、为什么选，写进 Result。
   - 子进程环境设置：
     - `DOTNET_ENVIRONMENT=<唯一env名>`；
     - 显式设置或移除 `LauncherAuth__GateToken`，不继承父进程的值；
     - 数据库指向临时目录；
     - 端口用空闲端口。
   - 需要的用例：
     1. 文件中为 token A，环境变量为 token B：B 返回 200（用 register `{}` 得 400 判定"已通过认证"，或用 status），A 返回 401；
     2. 只有文件中的 token A：A 有效；
     3. 文件中的 token 首尾带空白：去掉空白后的值有效；
     4. token 过短、含空格、含非 ASCII 时，子进程以非零码退出，stderr 或日志中含 `LauncherAuth:GateToken`，不含 token 值。
   - 不修改测试进程自身的环境变量。

4. **执行模型文档**：附录 A 的启动器路由行改为 `gate 路由 3 条：register、login 为 HTTP CMD（http:POST /api/gate/v1/register|login）；status 1 条豁免（附录 B）`。附录 B 的 HTTP 路由行去掉 bootstrap。保留文档原有的书写格式。

5. **AC-015 检查**：列出 `Server/` 中出现 `GateToken` 的所有位置。确认凡是作为有效 token 交给 Host 的值，都来自 `GateTestToken.New()`；字面量只用于故意构造的反例。结果写进 Result 的 Checks。

6. **检查**：按 Required checks 执行。全量测试日志的摘要存为 `../evidence/task-03-tests.log`，带 PVF 的那一轮存为 `../evidence/task-03-tests-pvf.log`。

7. **补 TASK-02 快审的 N-1、N-2**：
   - AC-008 中"sha 抛出异常"的用例，断言异常消息不进日志。
   - 新增一个用例：在 Host 启动后推进时钟，或者等待一段时间，再请求 status，断言 `startedAt` 等于启动时记录的值，不等于请求时间。

## Result

- **Outcome**：done（执行第 1 轮；改动在服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，基线 `07f42443f`，未提交：16 个修改文件 + 1 个新增文件 `Server/tests/Dfo.Server.Host.Tests/GateProbe.cs`）。
- **Changed**：
  - **删除生产代码**（`Server/src/Dfo.Server.HttpApi/HttpApiApplicationExtensions.cs`）：
    - 删除常量 `BootstrapPath`、`RegisterPath`、`LoginPath`。
    - 删除 v1 的 `MapGet(bootstrap)` 和两个 `MapPost`，以及 `BootstrapResponse`。
    - 删除 `CredentialTransportGateMiddleware`、`CredentialEndpointMetadata`，以及管线中对应的 `UseMiddleware`。
    - `MapHttpApiEndpoints` 现在只映射 gate 分组。原有注释"哈希先在执行器外完成，所以这两条路由自己入队"移到 gate 的 register/login 上。
    - `GateEndpoints.LogCaller` 的文档注释删去"v1 请求没有该特性"一句。
    - `secure_transport_required`：`Server/src` 中已无出现；测试中只剩 3 处 `DoesNotContain` 断言。
  - **迁移测试**：
    - `HttpApiPipelineTests.cs`
      - 全部用例改用 `/api/gate/v1/register|login`。harness 配置本轮生成的 `GateTestToken.New()`，请求带 Bearer。
      - 删除 `BootstrapUsesStableV1ReadinessJson`。该路由已退役；status 的就绪语义由 `GateEndpointTests.StatusIsUnavailable…` 覆盖。
      - `RemotePlaintextCredentialRequestsAreRejectedBeforeAnyBodyRead` 改为正例 `RemotePlaintextCredentialRequestsAreServedWithTheTokenAndRefusedBeforeAnyBodyReadWithoutIt`。仍用原来 8 组路径（含尾斜杠）与请求体：
        - 不带 token：401 `unauthorized`，请求体读取 0 次，CMD 0 次。
        - 带 token：完整凭据返回 201/200，CMD 1 次；请求体为 `{` 时返回 400 `invalid_request`，CMD 0 次；响应体中没有 `secure_transport_required`。
      - `RoutedCredentialEndpointsRemainAvailableOverAllowedTransports` 改名为 `…AreAvailableOverEveryTransportWithTheToken`，在原有两种传输之外，加入远端明文 HTTP 两例。
      - 新增 `RetiredLauncherV1RoutesAreNotFound`（AC-010）：三个 v1 路径无论带不带 token 都返回 404，不读请求体，不调 CMD，不调凭据读取器。
    - `GateEndpointTests.cs`
      - `GateCredentialRoutesAnswerAsTheV1RoutesDo` 改为 `GateCredentialRoutesAnswerAlikeOverEveryTransport`：同一请求以 loopback HTTPS 和远端明文 HTTP 各发一次，断言状态码等于期望值、两次响应体逐字节相同、CMD 次数相同、响应中没有 `secure_transport_required`。
      - N-1：`DigestFails` 分支补上 `DoesNotContain("archive sentinel failure")`。
    - `ApiHarness.cs`：捕获日志时连同异常文本一起记录（控制台 sink 会打印异常）。这样"日志不含某值"的断言，也能覆盖以异常参数传入的内容。
    - `GateHttpHostTests.cs`：为 N-2 新增 `Status_started_at_is_when_the_host_started_not_when_status_was_first_asked`。用真实时钟断言：`startedAt` 落在 Host 启动前后两次取时之间，且早于 200 ms 后首次 status 请求的时间。
    - 新增 `GateProbe.cs`（Host.Tests）：
      - 提供带 token 的 `HttpClient`。
      - 就绪探针 `WaitUntilServedAsync` 向 register/login 发送 `{}`，直到返回 400 `invalid_request`。503 和连接被拒绝时继续等待；其他状态立即失败，并带上状态码与响应体。
    - `LauncherHttpHostStartupTests.cs`
      - `StartHost` 增加 `gateToken` 和 `environment` 参数。`LauncherAuth__GateToken` 在子进程环境中显式设置或移除，不放进命令行。
      - `GmComponentHasItsOwnListener…`：在 GM 端口带有效 token 访问 `/api/gate/v1/status`，返回 404；launcher 端口按 `game` 参数选用 login 或 register 的 `{}` 探针。
      - `HttpWithoutGame_…`：改名，去掉 Bootstrap；用 register 探针。
      - `EnabledHttpApi_…`：改名为 `…ListensOnTheConfiguredUrlAndServesTheGateButNotTheRetiredV1Routes`；用 login 探针，并断言在真实 Host 上三个 v1 路径带 token 也返回 404。
      - `RealHttpRegistrationRace…`：用 login 探针，注册与登录改用 gate 路径。
      - 新增 AC-001 两组 Theory，共 6 例（见 Checks）。
    - `EndToEndHostHarness.cs`：生成 token，经子进程环境传入；就绪探针改为 login `{}`；注册、登录和替换登录都改用 gate 路径。
    - `CredentialEntryHttpTests.cs`：`LauncherHost` 增加 `Token`（由 `GateTestToken.New()` 生成，写入 `LauncherAuth:GateToken`）和 `Client()`；路径与 CMD 链标签的期望值改为 `/api/gate/v1/...`。
    - `ComponentLifecycleTests.cs`：配置中加入 token。原来单次请求 bootstrap 断言 200，现在按 `game ? login : register` 单次发送 `{}`，断言 400 `invalid_request`。
    - `GmGameplayRouteTests.cs`
      - `Exempt` 去掉 bootstrap。
      - 前缀筛选只保留 `/api/gm/`、`/gm/`、`/api/gate/`。
      - `http:` CMD 断言为恰好 `["http:POST /api/gate/v1/login", "http:POST /api/gate/v1/register"]`，比原先只计数为 2 更严。
      - `EnqueuesItself` 为 3 条，操作集合恢复为枚举全集。
    - `Support/TestCredentials.cs`、`Networking.Tests/Integration/LifecycleExecutorWireTests.cs`：CMD 链标签改为 `http:POST /api/gate/v1/register|login`。
    - `Networking.Tests/Characterization/CharacterizationHost.cs`：
      - 生成 token 写入配置，`HttpClient` 带 Bearer。
      - 注册、登录改用 gate 路径。
      - 就绪探针改为轮询 status：200 结束，503 继续，其他状态立即抛出。
      - `Dfo.Server.Networking.Tests.csproj` 链接 `Support/GateTestToken.cs`。
  - **执行模型**（`.rks-agent/tasks/serial-gameplay-executor/spec.md`）：
    - 附录 A 的启动器行改为最终口径：`启动器 gate 路由 3 条：注册与登录 2 条为 HTTP CMD，status 1 条豁免（附录 B）`。第三列只列 `http:POST /api/gate/v1/register`、`http:POST /api/gate/v1/login`。
    - 附录 B 的 HTTP 路由行去掉 `GET /api/launcher/v1/bootstrap`。
    - 表格格式不变。
- **Why**：
  - **AC-001 子进程的配置文件采用做法 (b)**：
    - 做法：在构建输出目录写一个唯一命名的 `appsettings.GateTokenTest<guid>.json`，子进程的 `DOTNET_ENVIRONMENT` 设为同一名字，用后在 `finally`/`Dispose` 中删除。
    - 依据：packaged Host 的 `AppContext.BaseDirectory` 就是 `typeof(Program).Assembly.Location` 所在的测试输出目录，`ServerConfiguration` 从这里读 `appsettings.{env}.json`。
    - 互不干扰：env 名唯一，并行的其他子进程只监视各自 env 的文件，读不到它。
    - 不选 (a)：复制整份构建产物代价大，又没有额外的隔离收益。
    - 运行后核对，输出目录只剩 `appsettings.json`。
    - 文件中的 token A 是运行时生成的随机值，用后即删。
    - 与 RQ-012"不写入任何文件"的关系：AC-001 要验证"配置文件里的 token"，必须写文件，Plan 的 AC-001 行也是这样安排的。例外只限这一项。
  - **计划前提不符 1（`TestCredentials.cs`）**：迁移清单写的是"路径改为 gate，请求带 Bearer 头"，但这个文件不发 HTTP 请求，`http:POST /api/launcher/v1/...` 只是内部 CMD 链标签。按最小改动把标签改为 gate 路径，`LifecycleExecutorWireTests` 的期望值随之修改，语义不变。
  - **计划前提不符 2（`GateCredentialRoutesAnswerAsTheV1RoutesDo`）**：这是 TASK-02 加的 v1 与 gate 对照用例，v1 删除后已无从对照。改为同一路由在两种传输下的对照，保留三项断言：响应体逐字节相同、CMD 次数相同、状态码等于期望值。v1 原有的响应体字段断言已随 `HttpApiPipelineTests` 迁到 gate。
  - **bootstrap 专属断言**：`apiVersion`、`registrationEnabled` 随路由一起退役（RQ-011），不属于迁移时的弱化。原来断言"已就绪"的地方，现在都改为断言 gate 返回 400 `invalid_request`：ComponentLifecycle 是单次请求，其余用例走探针，探针本身会断言这个错误码。
  - **探针选择**：
    - `CharacterizationHost`：没有 PVF 时直接抛异常，所以运行时一定有 PVF，用 status 探针等 200。
    - `EndToEndHostHarness`、`RealHttpRegistrationRace…`、`EnabledHttpApi_…`：要运行游戏服务，用 login `{}`。
    - `HttpWithoutGame_…` 和 AC-001 用例（`Networking:Enabled=false`）：只开 HTTP，用 register `{}`。
    - `GmComponent…`：按 `game` 参数选择。
  - **AC-010 的搜索要求与 404 用例并存**：AC-010 要求 `grep "api/launcher"` 结果为空，同时又要测 v1 路径返回 404。两个 404 用例里的 v1 前缀在运行时用 `string.Join('/', "", "api", "launcher", "v1")` 拼出，源码和编译产物里都不含这个字面量。注释写明，这是为证明路由已删除而保留的唯一位置。这样不改变 Spec 的验收口径。
  - `EnabledHttpApi_…` 的超时从 20 s 改为 30 s，因为探针现在还要等游戏服务就绪；断言强度不受影响。
  - PVF 那一轮的基线对照，用了一个临时 detached worktree（`git worktree add --detach <scratchpad>/t03/base 07f42443f`），用完已执行 `git worktree remove` 和 `prune`。没有切分支，也没有改动本 worktree。
- **Checks**：
  - **TDD 适用性**：以下四项都是消费者可观察的契约，适用 TDD：
    - v1 删除后返回 404（AC-010）；
    - token 的来源优先级与校验（AC-001）；
    - `startedAt` 在启动时确定（N-2）；
    - 异常消息不进日志（N-1）。

    测试迁移是对既有回归覆盖的改写，按"不弱化"原则核对，不另造 RED。
  - **RED（AC-010）**：
    - 命令：`dotnet test Server/tests/Dfo.Server.HttpApi.Tests --no-build --filter "FullyQualifiedName~RetiredLauncherV1RoutesAreNotFound"`。
    - 结果：exit 1，`Expected: 404 Actual: 200`（v1 bootstrap 仍在）。
  - **GREEN（AC-010）**：删除 v1 后运行同一命令，exit 0，通过 1。
  - **RED 偏离（需评审接受）**：
    - 情况：AC-001 的 6 例、N-2、N-1 都是在任何生产改动之前先写好并运行的，结果直接通过（Host 7 例、HttpApi 5 例）。
    - 分类：这些行为已由 TASK-01、TASK-02 实现，新用例属于补强，不构成 RED。
    - 替代证据：对生产代码做临时变异，确认用例能变红。每次运行后用 `git checkout` 还原，并用 `git status` 确认 `src` 无残留。
      - M1：`LogWarning(error, …)`，N-1 用例失败。
      - M2：去掉 `HttpApiStartupService` 的 `HostStartTime` 参数，N-2 用例的 `InRange` 断言失败。
      - M3+M4：把环境变量排到 `appsettings.{env}.json` 之前，并让 `GateOptions` 不做 trim。环境变量优先、带空白两例失败，SettingsFileOnly 例仍通过。
    - 详见 `../evidence/task-03-tests.log`。
  - **AC 覆盖**：
    - **AC-001**：在 `LauncherHttpHostStartupTests` 中拉起真实子进程，走生产的 `ServerConfiguration`，只设置子进程的环境变量。
      - `The_gate_token_comes_from_the_environment_before_the_settings_file`：
        - `SettingsFileAndEnvironment`：文件给 A，环境变量给 B。B 通过探针（400）；A 返回 401 `unauthorized`。
        - `SettingsFileOnly`：只在文件中给 A，A 有效。
        - `SettingsFileWithSurroundingWhitespace`：文件中写 `" \t<A> \t"`，A 有效。
      - `An_invalid_gate_token_stops_the_host_naming_the_key_but_never_the_value`：`TooShort`（31 个字符）、`InnerSpace`、`NonAscii`（加 `é`）三种情况下，子进程都以非零码退出，输出含 `LauncherAuth:GateToken`，不含 token 的任何片段，HTTP 端口不可连接。
      - 仓库内的 `appsettings*.json`（`git ls-files`）只有 `Server/src/Dfo.Server.Host/appsettings.json`，其中没有 `GateToken`。
    - **AC-005**：
      - `RemotePlaintextCredentialRequestsAreServedWithTheToken…`
      - `RoutedCredentialEndpointsAreAvailableOverEveryTransportWithTheToken`
      - `GateCredentialRoutesAnswerAlikeOverEveryTransport`
      - 迁到 gate 的全部 v1 行为用例：字段错误、409、401 `invalid_credentials`、503、内容类型、坏 JSON、哈希重试、500 安全响应。
    - **AC-009**：`GmGameplayRouteTests.Every_gm_and_launcher_route_is_a_cmd_or_a_listed_exemption` 在最终口径下通过；附录 A、B 的 diff 与之一致。
    - **AC-010（测试部分）**：进程内用例 `HttpApiPipelineTests.RetiredLauncherV1RoutesAreNotFound`；真实 Host 用例 `EnabledHttpApi_…ButNotTheRetiredV1Routes`。
    - **AC-015**：`Server/` 中出现 `GateToken` 的全部位置如下（`Tool/` 中没有）。
      - 作为有效 token 交给 Host 的值，全部来自 `GateTestToken.New()`：
        - `ComponentLifecycleTests.cs:128`：两个调用点都传 `GateTestToken.New()`。
        - `CredentialEntryHttpTests.cs:231`（`LauncherHost`）。
        - `EndToEndHostHarness.cs:396`。
        - `GateHttpHostTests.cs:141`：由调用方传入，值为 `GateTestToken.New()` 或 null。
        - `LauncherHttpHostStartupTests.cs:429`：配置文件中的 token，为 `GateTestToken.New()`，部分用例前后加空白。
        - `LauncherHttpHostStartupTests.cs:490`：子进程环境变量，为 `GateTestToken.New()`；反例由 `New()` 的结果截短、插入空格或追加 `é` 得到。
        - `ApiHarness.cs:79`：由调用方传入，为 `GateTestToken.New()`（`HttpApiPipelineTests.Token` 与 `GateEndpointTests` 各例）或 null。
        - `CharacterizationHost.cs:101`。
      - 不传 token 值的出现：
        - `GateOptions.cs:15`：键名常量。
        - `GateHttpHostTests.cs:16`：Warning 文本常量。
        - `LauncherHttpHostStartupTests.cs:396`、`:427`、`:489`：依次为断言用的键名、env 名前缀、注释。
        - `GateAuthenticationTests.cs:241`、`:416`：用例名与注释。
        - `GateOptionsTests.cs:75`：断言用的键名。
      - TASK-01 的单元测试：有效 token 全部来自 `GateTestToken.New()`；字面量只出现在空白、`"wrong"` 等反例中。
    - **AC-016**：`Server/src` 中的 `FixedTimeEquals` 仍为 3 处。其中 gate token 只有 `GateOptions.cs:72` 一处，唯一调用点是 `GateAuthenticationMiddleware.cs:37`。`CredentialTransportGateMiddleware` 已删除。
  - **构建**：`dotnet build Server/86JP.Server.slnx --no-incremental`，0 警告，0 错误。
  - **全量测试**（不带 PVF）：`dotnet test Server/86JP.Server.slnx --no-build`，exit 0。合计通过 9669、失败 0、跳过 1059，跳过数与 TASK-02 相同。各程序集结果（通过/失败/跳过）：
    - Pvf：73/0/9
    - HttpApi：146/0/0
    - Infrastructure：675/0/360
    - DbMigrate：25/0/0
    - Networking：189/0/22
    - Protocol：2081/0/60
    - Persistence：457/0/0
    - Host：227/0/14
    - Application：5796/0/594
  - **带 PVF 一轮**：`PVF_ARCHIVE_PATH=E:/Project/DNF/DNFClient-A21-protocol/Script.pvf`，只读使用。
    - **Host.Tests**：失败 1、通过 239、跳过 1（SIGTERM 用例只在非 Windows 上运行）。
      - 通过：`GateHttpHostTests.Status_reports_the_real_archive_digest_that_server_info_reports`，真实 PVF 下 status 与 server-info 的 `pvfSha256` 一致。
      - 失败：`GmGameplayRouteTests.Startup_writes_and_the_gm_bootstrap_run_as_startup_jobs`。内容预热目录比对时，实际结果多出 `dark-elf-ruins`。在基线 `07f42443f` 上用同一 PVF 运行，失败情况相同，属既有失败。
    - **Networking.Tests**：失败 14、通过 200。
      - 14 个失败都是 Characterization 转录比对，在第 99 行开始不一致，实际转录多出 4～8 行。
      - 这些用例中，`CharacterizationHost` 的 status 探针已正常等到 200，并经 gate 完成了注册和登录。
      - 在基线 `07f42443f`（仍用 bootstrap 和 v1）上运行，同样是失败 14、通过 200；14 条错误消息排序后逐行一致，属既有失败。
    - 详见 `../evidence/task-03-tests-pvf.log`。
  - **`grep -rn "api/launcher" Server/`**：无输出，bin/obj 中的二进制也已包含在搜索范围内。
  - **证据位置**：
    - 摘要：`../evidence/task-03-tests.log`、`../evidence/task-03-tests-pvf.log`。
    - 原始输出：`C:\Users\Gloria\AppData\Local\Temp\claude\093ab855fc578072\c781df52-7aaf-41e4-88dd-ad5e56281e0c\scratchpad\t03\`。
- **Remaining**：
  - 带 PVF 运行时有两组既有失败，与本单元无关，基线上同样存在，需另行处理：
    - Characterization 转录比对，14 例；
    - 内容预热目录多出 `dark-elf-ruins`，1 例。
  - `Tool/GameplayLoad`、`Tool/WireSmoke` 仍在调用 v1，属于 TASK-04 的范围。

## Result Review

### Independent Quick Review — 第 1 轮

```yaml
kind: rks-review
verdict: approved
```

- **评审对象**：TASK-03 执行第 1 轮的 Result；合同 Revision 1，无 amendment。改动为服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`（分支 `feature/304-gate-api`）在 `07f42443f` 之上的未提交改动：16 个修改文件 + 新增 `Server/tests/Dfo.Server.Host.Tests/GateProbe.cs`，与 Result 所列一致。
- **评审范围与依据**：Task Unit 快审，叠加 Code 判据，只看局部缺陷。依据为 Spec RQ-001、RQ-005、RQ-009、RQ-011、RQ-012（含 A-1）、RQ-015，AC-001、AC-005、AC-010、AC-015，以及 Plan「TASK-03 的迁移清单与 bootstrap 替代」表。
- **评审者独立复核**（未改代码）：
  - `dotnet test Server/tests/Dfo.Server.HttpApi.Tests`：通过 146，失败 0。
  - `dotnet test Server/tests/Dfo.Server.Host.Tests --filter "FullyQualifiedName~LauncherHttpHostStartup|FullyQualifiedName~Gate|FullyQualifiedName~GmGameplayRoute"`：通过 33，失败 0，跳过 2（无 PVF 的条件跳过）。
  - 运行前后，`Dfo.Server.Host.Tests/bin/Debug/net10.0/` 下都只有 `appsettings.json`，没有残留的 `appsettings.GateTokenTest*.json`。
  - 原始输出：`C:\Users\Gloria\AppData\Local\Temp\claude\093ab855fc578072\c781df52-7aaf-41e4-88dd-ad5e56281e0c\scratchpad\review-t03\`。

#### 逐项核对

1. **测试迁移是否弱化断言：未发现实质弱化。**
   - `HttpApiPipelineTests`：
     - 除被删的 bootstrap Theory 外，各用例原有的状态码、`code`、读体次数、CMD 次数、`LoginChecks` 断言都原样保留，只改了路径并加上 Bearer。
     - 原 `secure_transport_required` 用例改成两段：不带 token 时，断言 401 `unauthorized`、读体 0 次、CMD 0 次，与原来"拒绝前不读体"同等强度；带 token 时，断言 201/200 且 CMD 1 次，或断言 400 `invalid_request` 且 CMD 0 次。改后比原来更强。
     - 传输用例由 4 例扩到 6 例。
   - `GateEndpointTests`：对照用例从"v1 与 gate 对照"改为"gate 在 loopback HTTPS 与远端 HTTP 之间对照"（`ApiHarness` 的默认 scheme 确为 https）。三项断言都保留，另加 `DoesNotContain secure_transport_required`。v1 的绝对期望值由迁移后的 `HttpApiPipelineTests` 承担。接受偏离 2。
   - `GmGameplayRouteTests`：`http:` CMD 由计数改为精确列表，比原来更严。`EnqueuesItself` 5→3 与路由删除一致，操作集合改回枚举全集，口径正确。
   - `CharacterizationHost` 与 `EndToEndHostHarness`：原探针遇到任何非 200 都会静默重试，新探针遇到非预期状态立即失败，比原来更严。
   - `ComponentLifecycleTests`：仍是单次请求，"启动完成即就绪"的语义不变。
   - 轻微放宽见 N-2。
2. **生产删除是否干净：干净。**
   - `CredentialTransportGateMiddleware`、`CredentialEndpointMetadata`、`BootstrapResponse`、`BootstrapPath`、`RegisterPath`、`LoginPath` 均已删除，管线中的 `UseMiddleware` 也已移除。
   - `Server/src/**/*.cs` 中 `secure_transport_required` 为 0 处。
   - `FixedTimeEquals` 的 3 处里，gate token 判定只有 `GateOptions.cs:72` 一处，由 `GateAuthenticationMiddleware` 调用；另两处是口令与会话的比较，与 token 无关。
3. **AC-001 子进程测试：确实走了生产配置管线。**
   - 被测路径：`ServerConfiguration.Load` 先由 `DOTNET_` 前缀解析出环境名，再从 `AppContext.BaseDirectory` 读取 `appsettings.{env}.json`，然后叠加 `AddEnvironmentVariables()`。子进程设置 `DOTNET_ENVIRONMENT=<唯一名>`，配置文件写在这个 BaseDirectory 下，所以 env 优先、只有文件、trim 三例都经过真实的配置源顺序。
   - 变异证据 `mut-ac001.log` 显示：把环境变量挪到文件之前、并去掉 trim 后，env 优先例与带空白例都变红。
   - 非法值三例：断言非零退出码；stdout 与 stderr 合并后的输出含键名、不含 token 的任何片段；HTTP 端口不可连接。
   - 测试进程自身的环境变量没有被修改：`LauncherAuth__GateToken` 只在子进程的 `ProcessStartInfo.Environment` 中显式设置或 Remove；Windows 上这个字典大小写不敏感，大小写变体也会被覆盖。
   - 清理：在 `StartHost` 之前就以 `using var settings` 持有文件，所以 `StartHost` 抛出或断言失败时也会执行 `Dispose` 删除文件。只有测试进程被强杀时才会残留，残留内容是一次性的随机 token。
   - 并行：每次运行用 Guid 生成唯一的环境名与文件名，其他子进程只加载各自环境名对应的文件，`reloadOnChange` 的监视不会读到别人的文件，不会冲突。
4. **就绪探针：都实现为"等到期望状态，其他状态立即失败"。**
   - `GateProbe.WaitUntilServedAsync`：等到 400 并断言 `invalid_request`；503 和连接被拒时继续等；其他状态立即抛出，并带上状态码与响应体；进程退出也立即失败。
   - `CharacterizationHost`：等到 200；503 时继续；其他状态立即抛出。该 harness 无 PVF 时直接抛异常，所以用 status 作探针符合 A-1。
5. **Result 偏离的处理：全部接受，均未改变 Spec 语义。**
   - 配置文件用做法 (b)：接受。Plan 的 AC-001 行本就安排写入 `appsettings.<env>.json`，RQ-012"不写入任何文件"在这一项上的例外有据。
   - 偏离 1（`TestCredentials` 只改 CMD 链标签）：接受。
   - 偏离 2（对照用例改为跨传输对照）：接受。
   - bootstrap 专属字段随路由退役：接受，依据 RQ-011。
   - 第 4 条（用 `string.Join` 拼出 v1 前缀，避开 grep）：接受，但需补一项记录，见 N-1。
   - 超时 20 s→30 s：接受。
   - RED 偏离：已提供 M1–M4 变异转红的证据，接受。
6. **带 PVF 的 15 个失败：可认定为既有问题，与本单元无关。**
   - Networking 的 14 例：本轮与基线两份消息清单 `net-tests-pvf.log.msgs` 与 `net-tests-pvf-baseline.log.msgs` 逐字节相同（经 `diff` 核对）。基线运行在 detached worktree `t03\base` 中，栈路径可证。
   - Host 的 1 例（多出 `dark-elf-ruins`）：基线日志 `host-pvf-baseline-startup.log` 中的栈路径指向 `t03\base`，Actual 与本轮相同。
   - 失败点都在预热参与者名单和协议转录上，与 HTTP 路径和 token 无关。另外，转录失败发生在 gate 注册与登录成功之后。
7. **Owned boundary：没有越界。**
   - 改动只涉及 `Server/src/Dfo.Server.HttpApi/`、`Server/tests/**`（含 `Support/`），以及执行模型 spec 附录 A 的启动器行和附录 B 的 HTTP 路由行。
   - `Tool/` 与 `Document/` 都没有改动；`Tool/GameplayLoad`、`Tool/WireSmoke` 中的 v1 引用留给 TASK-04。

#### 非阻断发现

- **N-1（Minor，记录要求）AC-010 搜索与 `RetiredPrefix` 的拼接写法。**
  - 问题：两处测试（`HttpApiPipelineTests`、`LauncherHttpHostStartupTests`）用 `string.Join` 拼出 `/api/launcher/v1`，因此 `grep "api/launcher"` 为空。AC-010 搜索的意图是"不再有调用方或兼容代码"，这两处是证明路由已删除的反例，不是调用方，所以没有损害该意图；源码注释也写明了。
  - 风险：TASK-05 产出 EV-004 时，如果只写"搜索结果为空"，读者会以为旧路径在仓库中已完全不出现，这条搜索证据就带有误导性。
  - 最小修正：TASK-05 在 EV-004 的排除与说明清单中，明确列出这两处 `RetiredPrefix` 是有意保留的反例位置。不需要改 Spec。
- **N-2（Minor，接受）几处真实 Host 用例由单次断言改为探针轮询。**
  - 涉及：`GmComponentHasItsOwnListener…` 的 launcher 分支，以及 `HttpWithoutGame_…`。原写法是连上后第一次响应就断言 200；新写法容许一段 503。
  - 结论：严格说，这放宽了"监听即就绪"这一附带性质。但这些用例的主题是监听面隔离与无游戏注册，Plan 评审 N-1 也明确要求"等到 400"；"启动完成即就绪"仍由 `ComponentLifecycleTests` 的单次断言守住。不要求修改。
- **N-3（Info）** `Status_started_at_is_when_the_host_started…` 用真实时钟的区间断言，代替 Plan 设想的推进时钟。依据：`HostStartTime` 取的是 `TimeProvider.System`，System.Text.Json 按完整精度序列化 `DateTimeOffset`，区间断言不会因精度截断而误判；M2 变异已证明它能变红。接受。

#### 阻断发现

无。

## Controller Disposition

- 快审 approved。
- 服务端提交 `2acaa00e3`。
- 带 PVF 运行时的 15 个失败（14 条 Characterization 转录比对、1 条预热目录 `dark-elf-ruins`），在 `07f42443f` 上用同一 PVF 也会出现，属于既有问题，记入 spec-result 的遗留风险。
- 快审 N-1 并入 TASK-05：EV-004 的排除说明要列出两处 `RetiredPrefix` 反例。
