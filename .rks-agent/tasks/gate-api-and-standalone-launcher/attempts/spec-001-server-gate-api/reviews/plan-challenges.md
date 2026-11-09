# Plan 对抗挑战集：spec-001 服务端 gate API 与退役旧登录接口

- **目标**：`attempts/spec-001-server-gate-api/plan.md`，第 1 版（frontmatter `mode: task-units`，`state: ready`）。
- **治理依据**：同目录 `spec.md`（第 3 版，已批准，评审见 `reviews/spec-review.md`）、`TaskContract.md`（revision 2）。
- **对照代码**：服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，基线 `a60a0a4`（工作区干净）。另读了启动器仓 `Document/GameServer-Interface.md` 中 `startedAt` 的约定。
- **攻击范围**：
  - 单元拆分与依赖，以及每个提交能否单独构建并通过全部测试；
  - 中间件位置与 ASP.NET Core 管线的实际行为；
  - 共享实现的落位与架构审核规范；
  - startedAt 语义；
  - 测试迁移是否可行，特别是 AC-001；
  - 工具运行的可行性；
  - token 泄露路径。
- **挑战者**：独立生成，没有参与 Spec 或 Plan 的写作。只读代码，没有运行构建或测试；下列证据都能按锚点复查。

## CH-1: PVF 摘要"取不到"时返回的是 null，不是异常；Plan 只把异常映射为 503，status 会以 200 返回空的 `pvfSha256`

- Risk: high-risk
- Failure and impact:
  - Plan 第 47 行写的是"`IContentArchiveIdentity.Sha256Async` 抛出异常（取消除外）时返回 503"。但这个接口的约定是**取不到就返回 null**，实现也确实如此：档案路径解析不到时返回 null，`IOException` 和 `UnauthorizedAccessException` 被吞掉后同样返回 null。除取消以外，几乎没有异常会抛出来。
  - 按 Plan 实现，Spec RQ-008 里"PVF 摘要取不到 → 503"这条路径实际上没有处理。status 会返回 200，`pvfSha256` 为 `null`。
  - 现实中的触发场景：
    - 运维替换 PVF 时文件被占用，产生 `IOException`；
    - `Pvf:ArchivePath` 配错。
  - 网关拿到 200 后，用接口约定第 3.1 节校验，`pvfSha256` 必须是 64 位十六进制，于是判定"不是合法服务端"，而不是"暂不可用"。运维的排障方向会被带偏，这与 spec 挑战 CH-2 中担心的误导类型相同。
  - 测试会产生假绿：
    - AC-008 的用例写作"PVF 摘要抛异常"，用一个抛异常的替身就能通过；
    - AC-007 要求 status 与 GM `server-info` 的 `pvfSha256` 相同。在没有 PVF 的测试环境里（仓库多数测试如此），两边都是 null，同样相等；
    - 现有的 `GmServerInfoHttpTests.FixedIdentity("ab12")` 替身连 64 位十六进制都不是，直接沿用的话也测不出格式问题。
  - 这条路径必须在 TASK-02 动手之前在 Plan 层改正。否则实现、测试、评审都会照着"异常"的口径写，而且三方会彼此印证。
- Evidence:
  - `Server/src/Dfo.Server.Abstractions/Content/IContentArchiveIdentity.cs`：注释写明 "Lowercase hex SHA-256 of the archive file, or null when no archive can be found or read"。
  - `Server/src/Dfo.Server.Infrastructure/Content/PvfArchiveIdentity.cs`：`if (path is null) return null;`，以及 `catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }`。
  - `Server/tests/Dfo.Server.Host.Tests/GmServerInfoHttpTests.cs:17,30`：`FixedIdentity("ab12")`。
  - plan.md 第 47 行；spec RQ-008、AC-007、AC-008。
- Minimum correction:
  - Plan 写明 status 在两种情况下都返回 503：`Sha256Async` 返回 null 或非 64 位十六进制；抛出非取消异常。
  - AC-008 的测试除"抛异常"外，再加一个"返回 null"的替身用例。
  - AC-007 的相等断言使用 64 位十六进制的替身值，或另外断言格式。

## CH-2: AC-001 要求用生产配置管线、且不改全局环境变量，但 Plan 没有给出可行路径，还用"生产改动只在 HttpApi"排除了最直接的接缝

- Risk: high-risk
- Failure and impact:
  - "环境变量优先于配置文件"是用户对本任务的核心裁定之一，唯一的验收是 AC-001。生产管线 `ServerConfiguration.Load` 有两个特点：
    - 直接 `AddEnvironmentVariables()`，读的是**当前进程**的环境变量；
    - 从 `AppContext.BaseDirectory` 读 `appsettings.json` 与 `appsettings.{env}.json`。测试中这个目录就是各测试共用的 bin 目录。
  - 进程内现成的生产管线助手是 `ProductionComposition.Build()`，它调用的正是 `ServerConfiguration.Load`。也就是说，在进程内要做到"环境变量给 token B"，只能改测试进程的全局环境变量，而这正是 AC-001 明令禁止的。xunit 的测试集合并行运行，改全局环境变量还会互相干扰。
  - Plan 第 24 行规定"所有生产改动都在 HttpApi 内"，这排除了给 `ServerConfiguration`（Host 项目）加环境源接缝的方案。Plan 第 65 行只写"补齐 AC-001～AC-009"，没说 AC-001 怎么测。第 83 行把细化推迟到 TASK-02。
  - TASK-02 的执行者大概率落入下面三种走法之一：
    1. 改全局环境变量，违反 AC-001，测试也不稳定；
    2. 在测试里手工复制一份 `ConfigurationBuilder` 的顺序。这样测的不是生产管线，`ServerConfiguration` 的顺序以后被改，测试也发现不了，RQ-001 实际上没有验收；
    3. 改 Host 项目，超出了 Plan 自己声明的改动范围。
  - TASK-02 本身已经过大（见 CH-3），这一点很容易被当作"测了配置优先级"放过去。
  - 可行的不改生产代码的路径是有的：仿照 `LauncherHttpHostStartupTests.StartHost` 拉起子进程。
    - 环境变量用 `ProcessStartInfo.Environment` 按进程设置；
    - 配置文件 token 用 `--environment=<唯一名>` 加一个同名的 `appsettings.<唯一名>.json`。`ServerConfiguration.Load` 的 `hostSettings` 读命令行里的 environment 键，因此会加载这个文件。
    - 启动失败的检查：断言进程退出码为 1，stderr 中 `Server host terminated: {error}` 含键名、不含 token 值。
  - 子进程路径还有两个必须处理的细节：
    - 子进程会**继承**测试进程的环境变量。如果开发机按 Appendix U 第 1 步在用户级设了 `LauncherAuth__GateToken`，"只在配置文件给 token"和"未配置 token → 404"这两类用例会随机器环境变化。用例必须显式移除继承来的该变量。
    - 按唯一名写入共享 bin 目录的文件需要清理。
  - 上述任一做法都要由 Plan 先定下来。
- Evidence:
  - `Server/src/Dfo.Server.Host/ServerConfiguration.cs:9-24`：`hostSettings` 读 `ASPNETCORE_`、`DOTNET_` 前缀的环境变量和命令行；主配置 `SetBasePath(AppContext.BaseDirectory)` 后依次 `AddJsonFile`、`AddEnvironmentVariables()`、`AddCommandLine(args)`。
  - `Server/src/Dfo.Server.Host/Program.cs`：`catch (Exception error) { Console.Error.WriteLine($"Server host terminated: {error}"); return 1; }`。
  - `Server/tests/Dfo.Server.Host.Tests/ProductionComposition.cs:42`：进程内调用 `ServerConfiguration.Load`。
  - `Server/tests/Dfo.Server.Host.Tests/LauncherHttpHostStartupTests.cs:297-342`：子进程模式，用 `startInfo.Environment[...]` 逐项设置环境变量，但没有移除继承来的变量。
  - plan.md 第 24、65、83 行；spec AC-001，Appendix U 第 1 步。
- Minimum correction：Plan 在 Shared Decisions 里写定 AC-001 的测试路径，二选一：
  - 子进程，并写明以上三点：按进程设置环境变量、唯一 environment 名加对应 json、显式移除继承来的 `LauncherAuth__GateToken`；
  - 或者明确允许给 `ServerConfiguration.Load` 加一个可注入环境源的接缝，并相应修改第 24 行的改动范围声明。

## CH-3: TASK-02 过大；"必须原子化"的理由只覆盖删除那一半；Spec 要求写进 Plan 的 bootstrap 替代没有写

- Risk: low-risk
- Failure and impact:
  - **拆分理由只成立一半。** 第 71 行说"删除 v1 与迁移测试要在同一个提交里"，这只约束删除和迁移两件事。新增的 gate 三端点不带 `CredentialEndpointMetadata`，因此不受传输中间件约束，可以与 v1 共存，单独提交并保持全绿。
    - 需要配合调整的只有 `GmGameplayRouteTests` 中的计数 `Assert.Equal(2, … "http:")`。
    - 可以拆成两步：
      - TASK-02a：共享实现，status 与 gate register/login，以及 AC-002～AC-008 的新测试；
      - TASK-02b：迁移调用方、删除 v1 和传输中间件、更新附录 A/B。
    - 现在的 TASK-02 是 Plan 自认"最容易出错"的单元，却同时包含生产代码、约 10 个测试文件的迁移、11 条 AC 的新测试和规格附录。单次评审的 diff 过大，CH-1、CH-2 这类问题更容易漏过去。
  - **Spec RQ-012 明文要求"每个替代都写在 Plan 中"，Plan 没有写。** 只开 HTTP 的场景不能用 status，因为 status 在游戏服务未就绪时返回 503。机械地把 bootstrap 换成 status，会在以下用例中卡住或失败：
    - `ComponentLifecycleTests` 的 `(http=true, game=false)` 用例：断言 200；
    - `LauncherHttpHostStartupTests.HttpWithoutGame_AllowsBootstrapAndRegistrationButDoesNotIssueGameTickets`：先等 bootstrap 返回 200 再注册。
    - 其余轮询 bootstrap 的地方也要逐个判定：`EndToEndHostHarness.cs:355`、`CharacterizationHost.cs:218`、`LauncherHttpHostStartupTests.cs:46/52/392`。
  - **迁移清单缺了三个文件，其中两个牵涉语义。**
    - `HttpApiPipelineTests.cs`：约 40 处旧路径。其中 `RemotePlaintextCredentialRequestsAreRejectedBeforeAnyBodyRead` 断言 `secure_transport_required`，要整体反转为 AC-005 的正例，不能只替换路径。
    - `CredentialEntryHttpTests.cs`、`LifecycleExecutorWireTests.cs`：断言 CMD 链标签 `"http:POST /api/launcher/v1/login"`。这个标签来自 `RoutePattern.RawText`，改用 `MapGroup("/api/gate/v1")` 后会变成 `"http:POST /api/gate/v1/login"`。
    - Plan 用的是"包括"，不算漏项，但执行者可能把这些当作单纯的路径替换。
  - 这些问题在全量测试时会暴露，所以是低风险。不过 Spec 对 Plan 的明文要求没有满足。
- Evidence:
  - plan.md 第 65、71 行；spec RQ-012。
  - `Server/src/Dfo.Server.HttpApi/HttpApiApplicationExtensions.cs:46-58`：只有 register/login 带 `CredentialEndpointMetadata`。
  - `Server/src/Dfo.Server.HttpApi/HttpGameplay.cs:131`：`$"{prefix}:{method} {route.RoutePattern.RawText}"`。
  - `Server/tests/Dfo.Server.Host.Tests/GmGameplayRouteTests.cs:87,95`；`ComponentLifecycleTests.cs:42-48`；`HttpApiPipelineTests.cs:153-182`；`CredentialEntryHttpTests.cs:50,53,124`；`LifecycleExecutorWireTests.cs:163`；`Support/TestCredentials.cs:79`。
- Minimum correction：
  - 把 TASK-02 拆成"新增"和"迁移加删除"两个单元，或者在 Plan 中说明不拆的理由（不能再用原子化这一条）；
  - 在 Plan 中逐个列出 bootstrap 调用方及其替代：需要游戏服务就绪的用 status；只开 HTTP 的用某个 gate 端点的"非 503"行为，例如 register 发一个无效请求体，就绪时得到 400；
  - 把上述三个测试文件补进迁移清单，并标出两处语义改写。

## CH-4: 中间件与端点的 DI、管线边角，Plan 没有约束

- Risk: low-risk
- Failure and impact：以下各条在全量测试中多半能暴露，单条修正成本低，但 Plan 没有写，执行者容易反复试错。
  - **GM-only 组合。** `UseHttpApiMiddleware` 无论 `LauncherAuth` 是否启用都会挂上，而 `HttpApiModule.ConfigureServices` 在 `!options.Enabled` 时提前返回。如果把限流器、`GateOptions` 照 `HttpApiReadiness` 的位置放在 return 之后注册，又通过中间件构造函数注入，`UseMiddleware` 在构建管线时就解析不到服务，只开 GmWeb 的 Host 会启动失败。TASK-01 的"旧行为不变"因此不一定成立。
  - **status 的服务参数。** 新增的 status 处理函数要注入 `IContentArchiveIdentity`、`HostStartTime`、`IEnumerable<GateAdminAddress>` 等服务。`HttpApiPipelineTests.ApiHarness` 只注册了少数替身，没有 `IContentArchiveIdentity`。minimal API 遇到没注册的接口参数时，会推断为请求体；GET 不允许推断请求体，于是在构建端点时抛异常。端点数据源是一起构建的，这个 harness 里**所有**请求（包括 register/login）都会失败。
  - **405 端点不带元数据。** 路径匹配而方法不匹配时，路由会生成一个不带元数据的 405 端点，`GateEndpointMetadata` 和 `HttpListenerScope` 都看不到它。例如未配置 token 时 `GET /api/gate/v1/login`，返回的是 405 加 `Allow: POST`，而不是 RQ-002 期望的 404，gate 路由的存在因此暴露；配置了 token 时，无 token 的错方法请求也拿到 405 而不是 401。Spec 只要求三个端点的本方法，这一点可以接受，但应当是有意的选择。
  - **来源 IP 为 null。** `RemoteIpAddress` 可能为 null，`DefaultHttpContext` 的默认值就是 null。限流的键需要定义这种情况。
- Evidence:
  - `Server/src/Dfo.Server.HttpApi/HttpApiHostingExtensions.cs:29-41`：`UseHttpApiMiddleware` 无条件执行，端点只在 `options.Enabled` 时映射。
  - `Server/src/Dfo.Server.HttpApi/HttpApiModule.cs:19-23`。
  - `Server/tests/Dfo.Server.HttpApi.Tests/HttpApiPipelineTests.cs:430-460`：harness 的服务注册。
  - plan.md 第 32-33 行。
- Minimum correction：Plan 写明以下几点：
  - gate 选项与限流器无条件注册，或由中间件在 `InvokeAsync` 中按需解析；
  - status 新增的依赖要在 `ApiHarness` 里补上替身；
  - 对 405 和 null 来源 IP 的处理（接受现状也可以，写明即可）。

## CH-5: 共享实现的落位：`HostStartTime` 的时间来源写法不可实现或会漂移；`ServerRuntimeInfo` 与 `GateAdminAddress` 需要给架构审核留下理由

- Risk: low-risk
- Failure and impact:
  - **startedAt。**
    - 第 45 行写"在 `HttpApiModule.ConfigureServices` 中以 `TimeProvider.GetUtcNow()` 记录"。`ConfigureServices` 阶段没有容器，拿不到注入的 `TimeProvider`；`TimeProvider` 本身是 `ApplicationModule` 用 `TryAddSingleton(TimeProvider.System)` 注册的服务。
    - 执行者要么直接用 `TimeProvider.System`，时间正确但测试不可控；要么改成工厂注册 `sp => new HostStartTime(sp.GetRequiredService<TimeProvider>().GetUtcNow())`。工厂是在**首次解析时**才执行的，startedAt 就会变成"第一次 status 请求的时间"。用 `FakeTimeProvider` 的测试看不出这个差别。
    - "Host 只装配一次，所以等于进程启动时间"也只是近似：构建发生在内容预热之前，预热可能长达数十秒。不过这个近似可以接受。
    - 启动器侧 `startedAt` 是可选字段，只用于显示，所以影响有限。
  - **`ServerRuntimeInfo`。** 它把 GmWeb 中现有的 `Networking:GamePorts` 读法（默认 `[10011]`）挪成 HttpApi 的公开静态类。仓库里这个配置已有多处读法：
    - `NetworkingModule`；
    - `ApplicationModule` 注册的 `ChannelListenerOptions`（在 Data 层，HttpApi 可以引用；无效值为 0，没有默认值）；
    - `PublicEndpointSource`；
    - `InfrastructureModule`。
    - 按 `Document/ArchitectureReview.md`"同一判定另写一套算法或口径"一条，审核者可能要求复用 `ChannelListenerOptions`，或者质疑由 HTTP 组件持有 Networking 配置的解析规则。Spec 要求与 `server-info` 的默认值相同，因此不能直接复用，但 Plan 应该把这条理由写下来，避免在结果评审时被判为阻断。
  - **`GateAdminAddress`。** 现在已经有 GmWeb 向 HttpApi 贡献信息的扩展点 `IHttpApiFeature`，`ConfigureHttpApi` 也已经拿到启用的 feature 列表。Plan 另开一条 DI 贡献通道，并说"零个或一个"，但没有强制：`GmTestHost` 会包装 feature，重复注册时取哪一个没有定义。
- Evidence:
  - plan.md 第 44-52 行。
  - `Server/src/Dfo.Server.Application/ApplicationModule.cs:63,80-86`。
  - `Server/src/Dfo.Server.Data/Channel/ChannelModels.cs:19`（`ChannelListenerOptions`）。
  - `Server/src/Dfo.Server.GmWeb/GmServerInfoEndpoints.cs:22-27`。
  - `Server/src/Dfo.Server.HttpApi/IHttpApiFeature.cs`。
  - `Server/tests/Dfo.Server.Host.Tests/GmTestHost.cs:91`。
  - `Document/ArchitectureReview.md` 第 59-64 行。
- Minimum correction:
  - startedAt：明确在构建期立即取值（`TimeProvider.System` 或进程启动时间），禁止用延迟工厂；或者明确由一个启动时运行的组件在启动时写入。
  - `ServerRuntimeInfo`：在 Plan 里记一句不复用 `ChannelListenerOptions` 的理由。
  - `GateAdminAddress`：说明为什么不扩展 `IHttpApiFeature`，以及出现多个值时如何处理（拒绝或取第一个）。

## CH-6: 工具迁移时 token 的传递渠道没有约束；WireSmoke 现有写法会把 token 放到命令行上

- Risk: low-risk
- Failure and impact:
  - WireSmoke 的 `capture.py` 把**全部** Host 配置拼成 `--key=value` 命令行参数。最顺手的迁移是在 `options` 字典里加一项 `'LauncherAuth:GateToken': token`，token 就会出现在 Host 进程的命令行上：同机其他进程或用户可以通过进程列表或 WMI 读到。README 的示例也可能照着写。
  - Spec RQ-012 写的是"通过配置或环境变量交给 Host"，命令行算不算"配置"有歧义。Plan 第 66 行只写"运行时生成 token"。
  - 测试侧 `LauncherHttpHostStartupTests.StartHost` 有 `commandLineOverrides` 参数，也存在同样的诱因。
  - 反方向的问题：GameplayLoad 用 `ProcessStartInfo.Environment`，WireSmoke 用 `dict(os.environ, …)`，两者都继承调用者的环境变量。用户机器上设置的真实 `LauncherAuth__GateToken` 会进入工具拉起的 Host：
    - token 用命令行传入时会覆盖它，结果正确，但取决于传递渠道；
    - token 用环境变量传入时，同名键会被工具的值覆盖，也没问题。
    - 用户的真实 token 不会出现在 evidence 里，但"运行记录脱敏"需要明确脱敏的是哪一个值。
  - 其余泄露面已复查：
    - Plan 让选项对象只保存摘要；
    - 启动失败的异常只含键名，`Program` 的 catch 打印 `error.ToString()`，不会多出 token；
    - Host 没有记录请求头的日志；
    - `ServerConfigService` 会把整个 `IConfiguration` 快照成字典，原文 token 留在内存里，可以通过 `IServerConfigService.GetConfig` 取到，但不会写进日志。这与 Plan"原文不进入任何 `ToString()` 和日志"的说法不冲突，只是"只以摘要形式存在"在进程内并不完全成立。
- Evidence:
  - `Tool/WireSmoke/capture.py:47-63`：`command = ['dotnet', str(args.host), *[f'--{key}={value}' for key, value in options.items()]]`，`env = dict(os.environ, …)`。
  - `Tool/GameplayLoad/HostProcess.cs:84-122`。
  - `Server/tests/Dfo.Server.Host.Tests/LauncherHttpHostStartupTests.cs:315-321`。
  - `Server/src/Dfo.Server.Infrastructure/Configuration/ServerConfigService.cs:11-25`。
  - plan.md 第 58、66 行。
- Minimum correction：Plan 写明以下两点：
  - 工具和测试一律用子进程环境变量（`LauncherAuth__GateToken`）传 token，不用命令行参数；
  - TASK-03 的脱敏对象是工具生成的 token，并检查运行记录中不含该值。
