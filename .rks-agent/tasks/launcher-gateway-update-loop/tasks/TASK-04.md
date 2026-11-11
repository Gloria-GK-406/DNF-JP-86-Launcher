# TASK-04 — 网关核心：存储、服务端绑定与轮询、维护、公开 API、登录转发

## Task Unit Contract

- Revision: 1
- Outcome and references:
  - 新建 `Dfo.Launcher.Gateway` 的 ASP.NET Core 应用，包含：SQLite 存储层（覆盖全部实体）、服务端绑定与轮询、维护开关、PVF 判定、公开 API 全部端点、注册/登录转发。
  - 管理侧的操作（绑定、切换维护、添加版本、公告、活动、操作记录）本单元只做到服务类为止；管理 HTTP API、认证和页面由后续单元完成。
  - 覆盖 RQ-010、RQ-011、RQ-012（不含后台展示）、RQ-013、RQ-018，以及 AC-010、AC-011、AC-012（绑定与轮询部分）、AC-015（持久化部分）。
  - 对应 Plan T-004、BD-004、BD-005、BD-008。
- Owned boundary：
  - `Launcher/Dfo.Launcher.Contracts/**`：只做下文"共享逻辑上移"一节的两项
  - `Launcher/Dfo.ReleaseTool/**`、`Launcher/Dfo.Launcher.Updates.Tests/**`：只为改用上移后的共享代码
  - `Launcher/Dfo.Launcher.Gateway/**`
  - `Launcher/Dfo.Launcher.Gateway.Tests/**`（新建测试项目）
  - `Launcher/Directory.Packages.props`
  - `DNF-JP-86-Launcher.slnx`
- Required checks：解决方案构建通过、全部测试通过。
- Dependencies：TASK-01、TASK-03
- Result review：required。启动器、后台页面和 e2e 都依赖网关的状态判定顺序、错误码和转发语义；判定顺序或"维护与服务端无关"一旦写错，玩家就会在不该登录时能登录。而且这类组合很容易漏测。

## Detailed Plan

### 共享逻辑上移（先做，后续网关、启动器、发布工具共用）

1. 对象地址：在 `ContentManifest` 或同目录的静态辅助类中加 `GetObjectUri(ManifestFile file)`，规则为 `objectBase` + `<sha256 前两位>/<sha256>`（小写），对 `objectBase` 缺失末尾 `/` 的情况做容错，并补测试。核对 TASK-02 的 `ObjectStore` 写出的路径与这条规则一致。
2. protect 匹配：把 `Dfo.ReleaseTool/ProtectMatcher.cs` 原样移到 Contracts（命名空间 `Dfo.Launcher.Contracts.Manifests`），语义不变：忽略大小写；`**` 跨目录；`*`、`?` 不跨 `/`；含 `/` 的模式从根匹配，不含 `/` 的模式匹配任意层级的文件名。发布工具改为引用 Contracts 中的版本，相应测试一并迁移，测试数量不减少。

### 项目与配置

- `Launcher/Dfo.Launcher.Gateway/Dfo.Launcher.Gateway.csproj`：Sdk 为 `Microsoft.NET.Sdk.Web`，目标框架 net10.0。引用 Contracts 和 `Microsoft.Data.Sqlite`（`Directory.Packages.props` 中已有缓存版本的就用它，否则用已发布满两周的 10.x 稳定版）。
- 配置节 `Gateway`，`appsettings.json` 只放无害的默认值：

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `DatabasePath` | `data/gateway.db` | 相对路径以内容根为基准 |
| `SigningPublicKey` | 空 | base64；为空时添加版本一律失败，校验在后续单元 |
| `PollIntervalSeconds` | 10 | |
| `ServerTimeoutSeconds` | 5 | |

- 时间统一用注入的 `TimeProvider`，方便测试。

### 存储（SQLite，直接写 ADO）

- 启动时执行建表脚本，并记录 `schema_version`。
- 表结构：

| 表 | 字段 |
|---|---|
| `gateway_state` | 单行；`maintenance`(0/1) |
| `server_binding` | 单行；`name`、`address`、`token`、`bound_at` |
| `server_snapshot` | 单行；`health`、`health_detail`、`last_polled_at`、`last_success_at`、`last_success_json` |
| `notices` | `id`、`title`、`body`、`published_at` |
| `events` | `id`、`name`、`summary`、`starts_at`、`ends_at`、`carousel`、`created_at`、`updated_at` |
| `content_versions` | `id`、`version`、`manifest_json`（原文）、`pvf_sha256`、`notes`、`added_at` |
| `launcher_versions` | `id`、`version`、`manifest_json`（原文）、`notes`、`added_at` |
| `audit_log` | `id`、`at`、`action`、`target` |
| `admin_account` | 单行；`password_hash`、`salt`、`iterations`，供后续单元使用 |

- 每个领域一个仓储类，方法按用途来设计。`content_versions` 和 `launcher_versions` 只有插入和查询。
- 数据库文件放在内容根之外时也要能正常工作。

### 服务

**`ServerBindingService`**
- `ProbeAsync(address, token)` 用于绑定前检查，返回 `Ok(status)`、`TokenRejected`、`NotAServer(detail)`、`Unreachable(detail)` 四种结果之一。
  - `address` 支持 `host:port`、域名和完整 URL。没写 scheme 时默认用 http，统一规范成以 `/` 结尾的基地址。
  - 请求 `GameServerRoutes.Status`，带 `Bearer` 头和超时设置，响应用 `GameServerStatusValidator.Parse` 校验。
- `BindAsync(name, address, token)`：只有探测结果为 Ok 时才保存绑定（覆盖已有绑定），同时写入初始快照，记为"健康"，并写操作记录。
- `GetBinding()` 返回名称、地址、绑定时间、token 掩码（前缀加末 4 位），不返回 token 明文。

**`ServerPoller`**
- 一个 `BackgroundService`，按配置的间隔轮询；另提供 `RefreshAsync()` 供手动刷新。
- 结果分类见设计稿第 4.3 节：
  - **健康**：保存 `last_success_json`。
  - **无效**：返回 401，detail 记为 `token`；内容不合法或返回其他非 2xx 状态码，detail 记 http 状态或校验错误。
  - **失联**：连接失败或超时。
- 内存中保留一份当前快照，持久化时同步更新数据库。

**`MaintenanceService`**
- `Get()`；`SetAsync(bool)` 切换时写操作记录，不检查服务端。

**`GatewayStatusEvaluator`**：纯函数，输入维护标志、绑定与快照、有效版本中 `Script.pvf` 的 sha256，输出 `GatewayStatus`。判定顺序：
1. 处于维护 → `maintenance`；
2. 未绑定或不健康 → `unavailable`，原因 `server`；
3. 有效版本有 `Script.pvf`，且快照的 `pvfSha256` 与之不等（比较时忽略大小写）→ `unavailable`，原因 `pvf`；
4. 以上都不满足 → `ready`，`server` 的值取自快照：`launch`、`channel`、`registration`。

**`ContentVersionService` / `LauncherVersionService`**
- 本单元只提供"取有效版本（原文）"和"插入"两个能力：插入时校验版本号严格递增，并从 manifest 中提取 `Script.pvf`。
- 签名、CDN 抽查、差异摘要放到后续单元，在插入前调用。

**`NoticeService` / `EventService` / `AuditService`**
- 提供增删改查和查询能力，供公开 API 与后续管理 API 使用。
- 字段约束（字数上限、轮播上限）放在服务层，用测试固定：标题 ≤40 字、内容 ≤200 字、轮播中的活动最多 5 个。

### 公开 API（`GatewayRoutes`）

| 端点 | 行为 |
|---|---|
| `status` | 调用 Evaluator |
| `notices` | 最新 5 条，新的在前 |
| `events` | 只返回进行中的活动，即 `(startsAt 为空或 ≤ 现在) 且 (endsAt 为空或 > 现在)`，带 `carousel` 字段 |
| `content` / `launcher` | 返回有效版本 manifest 原文（`application/json`）；没有有效版本时返回 404，错误码 `no_version` |
| `changelog` | 游戏与启动器版本合并，按 `addedAt` 倒序；`page` 默认 1，`pageSize` 默认 20，最大 100；参数非法返回 400 |
| `register` / `login` | 先算 status。不是 ready 时返回 503，错误码 `maintenance` / `server_unavailable` / `pvf_mismatch`，且不转发 |

`register` / `login` 在 ready 时把请求体（限 4 KB）POST 到 `基地址 + GameServerRoutes.RegisterPath/LoginPath(快照.login)`：
- 请求带 `Authorization: Bearer <token>` 与 `X-Forwarded-For: <客户端 IP>`；
- 原样返回状态码和 JSON 体；
- 转发失败或超时时返回 503，错误码 `server_unavailable`；
- 不记录请求体与响应体。

公开 API 不要求认证。所有错误都使用 `ApiError`。

### 测试：`Dfo.Launcher.Gateway.Tests`

net10.0 xunit 项目，使用 `Microsoft.AspNetCore.Mvc.Testing` 的 `WebApplicationFactory`，数据库放在临时目录；用 TASK-03 的 `MockGameServer` 在随机端口提供服务端。

**AC-010 决策表**
- 维度：{维护开/关} × {未绑定、健康、无效(401)、无效(内容)、失联} × {PVF 一致、不一致、有效版本无 `Script.pvf`、无有效版本}。
- 断言 `status` 的结果符合上述判定顺序。用 Evaluator 的纯函数测试覆盖全部组合，再挑若干组合做端到端 HTTP 测试。

**维护中照常返回**
- 维护中 `content`、`launcher`、`notices` 照常返回。

**AC-011 注册与登录转发**
- ready 时注册、登录、错误密码三种情况，状态码和响应体与 mock 一致。
- mock 记录里能看到正确的 Bearer 与 `X-Forwarded-For`。
- 维护、不可用、PVF 不一致三种情况下返回 503 和对应错误码，mock 没有收到请求。

**AC-012 绑定与轮询**
- 绑定：200 → Ok，401 → `TokenRejected`，内容非法 → `NotAServer`，`down` 或空端口 → `Unreachable`；非 Ok 时不保存。
- 轮询：切换 mock 模式后调用 `RefreshAsync`，健康状态随之变化；变为不健康时 `last_success_json` 保留。
- `GetBinding` 不包含 token 明文。

**其他**
- 公告取最新 5 条。
- 活动按时间过滤。
- changelog 排序与分页。
- 版本号不递增时插入被拒绝。
- 持久化：写入数据后重建 factory（同一个数据库文件），数据仍在。

## Result

- **Outcome**：done。
- **Changed**：
  - 共享逻辑上移：
    - `Launcher/Dfo.Launcher.Contracts/Manifests/ContentManifest.cs` 新增静态 `GetObjectKey(sha256)`（`<前两位>/<sha256>`，小写，非 64 位十六进制时抛 `ArgumentException`）和实例方法 `GetObjectUri(ManifestFile)`（`objectBase` 缺末尾 `/` 时容错）。
    - `ProtectMatcher` 从 `Dfo.ReleaseTool` 移到 `Launcher/Dfo.Launcher.Contracts/Manifests/ProtectMatcher.cs`（命名空间 `Dfo.Launcher.Contracts.Manifests`）。匹配语义不变；模式非法时改为抛 `ArgumentException`。
    - 发布工具改用共享代码：`ObjectStore.GetObjectPath` 改用 `ContentManifest.GetObjectKey`；`ContentPublisher` 把 `ArgumentException` 转成原来的 `UsageException`，退出码不变；`SourceScanner` 只加了 using。
    - 测试：`ProtectMatcherTests` 移到 `Updates.Tests/Contracts/`，原有用例全部保留，另加 5 个非法模式用例。新增 `Updates.Tests/Contracts/ObjectUriTests.cs`（8 个）。`ContentPublisherTests` 新增 `ObjectUrisMatchStoredObjectPaths`，核对发布工具实际写出的对象路径与 `GetObjectUri` 一一对应。
  - 新建 `Launcher/Dfo.Launcher.Gateway/`（`Microsoft.NET.Sdk.Web`，net10.0）：
    - `Program.cs`：`Dfo.Launcher.Gateway.Program`。
    - `GatewayOptions.cs`、`appsettings.json`：`Gateway` 配置节，四个默认值与计划一致。
    - `GatewayServiceCollectionExtensions.cs`：依赖注入注册。
    - `Storage/`：`GatewayDatabase` 负责建表、`schema_version`、写事务；仓储有 `ServerRepository`、`GatewayStateRepository`、`NoticeRepository`、`EventRepository`、`ContentVersionRepository`、`LauncherVersionRepository`、`ChangelogRepository`、`AuditRepository`、`AdminAccountRepository`。
    - `Servers/`：`ServerAddress`（地址规范化、token 校验与掩码）、`GameServerClient`（状态接口、注册与登录转发）、`ServerMonitor`（内存快照加串行锁）、`ServerBindingService`、`ServerPoller`、模型。
    - `Status/GatewayStatusEvaluator.cs`：纯函数判定、拒绝错误码映射、`GatewayStatusService`。
    - `Services/`：`MaintenanceService`、`NoticeService`、`EventService`、`ContentVersionService`、`LauncherVersionService`、`ChangelogService`、`AuditService`、`GatewayValidationException`。
    - `Api/PublicApi.cs`：公开 API 全部端点，以及 `UseApiErrors`（未处理异常、无响应体的错误状态码统一写成 `ApiError`）。
  - 新建 `Launcher/Dfo.Launcher.Gateway.Tests/`（173 个测试）：
    - `GatewayStatusEvaluatorTests`：40 种组合的决策表等。
    - `StatusEndpointTests`：端到端组合。
    - `ForwardingTests`：AC-011。
    - `ServerBindingTests`：AC-012。
    - `PublicContentTests`：公告、活动、版本、changelog，以及维护中照常返回。
    - `PersistenceTests`：重建 factory、只追加触发器、schema_version。
    - `ServerAddressTests`。
    - `Infrastructure/`：`GatewayTestHost`、`ManualTimeProvider`、`TestData`。
  - `Launcher/Directory.Packages.props`：加入 `Microsoft.Data.Sqlite` 10.0.13 与 `Microsoft.AspNetCore.Mvc.Testing` 10.0.10。`DNF-JP-86-Launcher.slnx` 加入两个新项目。
- **Why**：
  - **包版本**：
    - `Microsoft.Data.Sqlite` 没用缓存里的 10.0.10。它传递引用的 `SQLitePCLRaw.lib.e_sqlite3` 2.1.11 有高危公告 GHSA-2m69-gcr7-jv3q，在 TreatWarningsAsErrors 下 NU1903 直接让构建失败。10.0.13（2026-10-13 发布）依赖已修复的 2.1.13。
    - `Mvc.Testing` 取 10.0.10，与本机共享框架 10.0.10 一致（2026-07-14 发布）。
  - **ProtectMatcher 的异常**：Contracts 不能引用发布工具的 `UsageException`，所以改为抛 `ArgumentException`，由发布工具在构造处转回 `UsageException`。CLI 的非法 protect 测试（退出码 2）原样通过。
  - **判定一致性**：
    - 绑定与轮询共用 `ServerMonitor` 的一把异步锁。一次轮询从读绑定到写快照是一个整体，更换绑定不会被正在进行的旧绑定轮询覆盖。
    - `status` 与注册、登录转发用同一个 `ServerState` 视图，判定和转发之间不会换到另一个绑定。
  - **判定顺序**：严格按"维护 → 未绑定/不健康 → PVF → ready"。
    - 维护分支不读服务端状态，响应只有 `status`。
    - 不健康时即使保留了旧的成功值也不会返回 ready（决策表专门让不健康组合带上一致的旧成功值来验证这一点）。
    - 维护切换不访问服务端（用 `StatusRequestCount` 断言）。服务端失联也不会自动切维护。
  - **轮询时机**：后台轮询启动后立即跑一次，之后按间隔继续。重启后不会长时间沿用库里旧的"健康"快照。
  - **服务端 HTTP 客户端**：不跟随跳转、不走系统代理、不带 cookie。超时用自建的 CancellationTokenSource，以便区分"超时→失联"与调用方取消。状态响应和转发响应都限 64 KB。
    - 状态接口：任何 2xx 都会校验内容，非 2xx 记为 `http <code>`。
    - 转发：请求固定带 `Content-Type: application/json`；网关用连接的远端 IP 重写 `X-Forwarded-For`，不透传客户端自带的值。
  - **请求体超 4 KB** 返回 413、`invalid_request`。计划只写了"限 4 KB"，选 413 是因为它最贴切。
  - **地址规则**：只接受 `scheme://host[:port]`，带路径、查询串、片段或用户信息的地址按校验错误拒绝（接口约定第 2 节"绑定地址不带路径"）。token 只允许可见 ASCII，因为它要原样进 `Authorization` 头。
  - **token 掩码**：`••••` 加末 4 位；token 不足 8 位时整体遮盖。
  - **服务层约束**：
    - 字数按文本元素计（`StringInfo`），不按 UTF-16 码元，所以比页面 `maxlength` 宽松，不会出现页面放行而服务端拒绝。
    - 公告按 RQ-015 只做增删，不提供修改。
    - 活动名称 ≤40、简介 ≤80 取自定稿原型。计划没给数，这两个上限需要评审确认。
    - 轮播上限只统计"勾选轮播且未结束"的活动：已结束的不再显示，不占名额；修改时排除自身。
  - **只追加的保证**：`content_versions`、`launcher_versions`、`audit_log` 在库里加了禁止 UPDATE/DELETE 的触发器。状态写入与操作记录在同一事务提交。
  - **服务层校验错误**统一抛 `GatewayValidationException`（带 `fieldErrors`，可直接转成 `ApiError`），供后续管理 API 映射为 400。
  - **时间存储**：一律存 UTC Unix 毫秒（INTEGER），排序与区间比较不依赖文本格式。
  - **测试中的 TestServer**：
    - TestServer 不填远端 IP，测试用启动过滤器注入固定的 `198.51.100.23`，以此断言 `X-Forwarded-For`。
    - 测试把轮询间隔设为 3600 秒，由 `RefreshAsync` 驱动轮询；轮询经同一把锁串行，所以启动时那一次轮询不会造成竞态。
- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx`：0 警告 0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：连跑两轮（每轮先 build 再 test）结果相同。Launcher.Tests 79、Updates.Tests 254（原 240，新增 14）、Gateway.Tests 173，全部通过。
  - 变异检查：把"维护"判定挪到 PVF 判定之后，Gateway.Tests 有 23 个失败；已恢复。
  - 独立进程冒烟：`dotnet run -- --urls http://127.0.0.1:<端口> --Gateway:DatabasePath=<临时目录>/g.db`。`status` 返回 `{"status":"unavailable","reason":"server"}`，`content` 返回 404 `no_version`，`login` 返回 503 `server_unavailable`，`changelog?page=x` 返回 400 加 `fieldErrors`。数据库建在内容根之外的临时目录。进程已结束，临时目录已删除。
- **Remaining**：
  - 管理 HTTP API、Cookie 认证、后台账号初始化与重设、签名校验（`SigningPublicKey` 为空时拒绝添加）、CDN 抽查、差异摘要，按计划留给后续单元。服务类已经留好插入点：`ContentVersionService.Add` 与 `LauncherVersionService.Add` 之前。
  - 网关部署在反向代理之后时，`X-Forwarded-For` 取的是代理的地址，需要接入 ForwardedHeaders 并配置可信代理。这不在本单元范围内。
  - 公开 API 的 JSON 沿用 `ContractJson.Options` 的默认编码器，中文会输出成 `\uXXXX` 转义。这是合法 JSON，未改动 TASK-01 的选项。
  - 为评审标出两处计划未给定、由本单元自行取值的规则：活动名称与简介的字数上限（40、80），以及轮播名额"已结束不计"的口径。

### 快速评审

- 第 1 轮：approved。没有阻塞问题。两条用户裁定（维护与服务端无关、判定顺序）以及转发安全都已逐条核对。
- 非阻塞建议的去向：
  - 快照新鲜度、状态接口只接受 200、"能连上但回的不是 HTTP"算作无效，这三条并入 TASK-05。
  - 原型中公告字数上限与规格不一致，以规格为准，在 TASK-06 处理。
  - 反向代理下 `X-Forwarded-For` 的处理，记为部署事项。
