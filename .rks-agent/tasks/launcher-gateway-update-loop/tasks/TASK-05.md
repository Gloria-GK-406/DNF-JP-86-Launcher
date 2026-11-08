# TASK-05 — 网关管理 API 与后台认证

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 后台单账号认证。
  - 全部管理 HTTP API：概览、公告、活动、游戏与启动器版本（预检与添加，含签名、版本号、CDN 抽查、差异摘要与旧对象清单）、服务端（查看、绑定、刷新）、维护开关、操作记录。
  - 覆盖 RQ-012 的后台查看部分、RQ-014、RQ-015、RQ-016，以及 AC-012 的 token 不外露、AC-014、AC-015；为 TASK-06 的页面提供数据接口。
  - 对应 Plan T-004、BD-005、BD-008。
- Owned boundary：`Launcher/Dfo.Launcher.Gateway/**`、`Launcher/Dfo.Launcher.Gateway.Tests/**`、`Launcher/Directory.Packages.props`。
- Required checks：解决方案构建通过、全部测试通过。
- Dependencies：TASK-02、TASK-03、TASK-04
- Result review：required。原因：
  - 认证缺口会让任何人都能改玩家可见的内容；
  - 版本校验（签名、版本号、CDN 抽查）写错，会让坏版本成为有效版本，影响所有玩家；
  - TASK-06 的页面依赖这些接口的形状。

## Detailed Plan

**对象地址规则**：一律使用 TASK-04 上移到 Contracts 的 `GetObjectUri`（`objectBase` + `<sha256 前两位>/<sha256>`），不另写一份。

### TASK-04 评审带来的三项收紧（先做）

1. 快照新鲜度：
   - 网关启动后，首次轮询完成前不返回 `ready`，按 `unavailable` + `server` 处理。
   - `lastPolledAt` 距今超过 3 个轮询间隔时，健康状态按"失联"处理，原因是轮询卡住。
2. 状态接口只接受 200。其他 2xx 一律判为"无效"。
3. 能连上但对方回的不是 HTTP 时，判为"无效"，不判为"失联"。连接被拒、超时、DNS 失败仍判为"失联"。

每项都要补测试。

### 认证（RQ-016）

- `admin_account` 存 PBKDF2-SHA256 哈希，使用 `Rfc2898DeriveBytes.Pbkdf2`，至少 210000 次迭代，随机 16 字节盐。比较时用 `CryptographicOperations.FixedTimeEquals`。
- **初始化**：网关启动时如果还没有账号，就读取配置 `Gateway:Admin:InitialPassword`（可用环境变量 `Gateway__Admin__InitialPassword`）创建账号。没有账号也没有初始密码时，管理 API 一律拒绝，后台登录接口返回明确的错误码 `admin_not_initialized`。
- 提供命令行 `reset-admin-password`：从标准输入读取新密码，不通过参数传递，以免出现在进程列表中。
- **会话**：Cookie 认证，`HttpOnly`、`SameSite=Strict`，有效期 12 小时，滑动续期。
  - `POST /admin/api/session {password}` 登录，失败返回 401，并做固定延时，降低暴力尝试的速度。
  - `DELETE /admin/api/session` 登出。
  - `GET /admin/api/session` 返回是否已登录。
- `/admin/api/*` 除 `session` 之外全部要求登录，未登录时返回 401，不重定向。修改类请求只接受 `application/json`。

### 管理 API（`/admin/api`）

| 端点 | 行为 |
|---|---|
| `GET overview` | 维护状态、服务端健康状况、当前游戏与启动器版本、公告数、进行中活动数、最近 7 条操作记录 |
| `GET notices`、`POST notices {title, body}`、`DELETE notices/{id}` | 公告列表、添加（字数上限沿用 TASK-04 服务层，返回 400 加 `fieldErrors`）、删除 |
| `GET events`、`POST events`、`PUT events/{id}`、`DELETE events/{id}` | 活动增删改；`startsAt`、`endsAt` 可以为空，开始时间必须早于结束时间；轮播最多 5 个 |
| `GET versions/content`、`GET versions/launcher` | 版本列表，新的在前，含 `notes` 与添加时间 |
| `POST versions/content/preview {manifest}` | 预检（不写库）：签名、版本号、CDN 抽查、差异摘要与旧对象清单，详见下文 |
| `POST versions/content {manifest, notes}` | 复用预检逻辑；失败返回 400，成功写入并记操作记录；不在维护中时照常添加，只在响应里带 `warning: "not_in_maintenance"` |
| `POST versions/launcher/preview {manifest}`、`POST versions/launcher {manifest, notes}` | 签名；版本号严格大于当前有效版本；下载安装包，校验 sha256 与 size |
| `GET server` | 见下文 |
| `POST server/bind {name, address, token}` | 结果映射：`ok` 返回 200 和新的 `server` 视图；`token_rejected`、`not_a_server`、`unreachable` 返回 400，附带 `code` 与 `message` |
| `POST server/refresh` | 立即轮询一次，返回 `server` 视图 |
| `PUT maintenance {maintenance: bool}` | 切换维护开关；不检查服务端；写操作记录 |
| `GET audit?page=&pageSize=` | 操作记录，倒序分页 |

`POST versions/content/preview {manifest}` 是预检接口，不写库，返回：
- `valid`、`errors[]`；
- 版本号、文件数、总大小、`Script.pvf` 的 sha256；
- 相对当前有效版本的新增或变更文件数、需下载字节数（新增和变更文件取 `zsize`，没有就取 `size`）；
- 不再使用的对象 sha256 清单；
- 当前是否在维护中。

它依次校验：
1. 用配置的公钥校验签名；公钥为空时返回错误 `signing_key_not_configured`；
2. `schema` 等于 1，并且 `files` 中没有空元素、路径没有越界；
3. 版本号严格大于当前有效版本；
4. 对版本中最多 3 个对象（`Script.pvf` 优先）发 `HEAD` 请求，`HEAD` 不支持时改用 `GET Range: bytes=0-0`，要求返回 2xx。

`GET server` 返回：
- 是否已绑定；
- 名称、地址、token 掩码；
- 健康状况及 detail；
- `lastPolledAt`、`lastSuccessAt`；
- 最后一次成功的状态内容，含 version、pvfSha256、online、channel、gamePorts、admin、login；
- 维护状态；
- PVF 比较信息：`serverPvf`、当前有效版本号 `clientVersion`、`clientPvf`、`pvfMatch`。

`token` 明文绝不出现在任何响应里。

**操作记录**：所有改变玩家可见内容的操作（公告、活动、版本）、维护切换、绑定变更都写入记录，含时间、动作、对象；不提供删除接口。

### 测试（`Dfo.Launcher.Gateway.Tests`）

- **认证**：
  - 未登录访问各管理端点返回 401；
  - 错误密码返回 401，正确密码登录后可以访问；
  - 登出后返回 401；
  - 数据库中不出现明文密码；
  - 没有初始密码时返回 `admin_not_initialized`；
  - `reset-admin-password` 的核心逻辑可以单测。
- **公告、活动**：字段校验、轮播上限、增删改都写操作记录。
- **版本（AC-014）**：
  - 用 TASK-02 的发布器（`Dfo.ReleaseTool` 的核心类，或直接用 Contracts 签名）在临时目录生成真实对象和版本文件，用 TASK-03 的 `MockCdn` 提供下载；
  - 合法版本：预检通过，添加后成为有效版本，差异摘要与旧对象清单正确；
  - 以下情况被拒绝：签名无效、用另一把密钥签名、版本号不大于当前有效版本、抽查的对象被删除（404）、启动器安装包 sha256 不符；
  - 不存在删除或修改版本的端点，对 `versions/content/{id}` 发 `DELETE`、`PUT` 时返回 404 或 405。
- **服务端**：
  - 绑定的四种结果；
  - `GET server` 的 JSON 里不包含 token 明文，用全文搜索确认；
  - 维护切换写操作记录，且不影响健康状况。
- **持久化**：重启 factory 后账号、公告、版本仍在。

## Result

- **Outcome**：done。
- **Changed**：
  - 三项收紧（先做）：
    - `Servers/ServerFreshness.cs`（新）：纯函数，按"本进程是否已轮询过"和"`lastPolledAt` 是否超过 3 个轮询间隔"修正快照视图，两种情况都按失联处理，保留最后一次成功的内容，不改写库。
    - `Servers/ServerMonitor.cs`：新增 `HasPolledSinceStart`（绑定或轮询写入快照后置位）与 `GetEffective()`。`GatewayStatusService`、转发、后台视图一律用修正后的视图；`Current` 与 `ServerBindingService.GetSnapshot()` 仍是库里的原值。
    - `Servers/GameServerClient.cs`：状态接口只接受 200；新增 `IsConnectedButNotHttp`，按 `HttpRequestError` 区分"能连上但不是 HTTP"（无效）与"连不上"（失联）。
  - 认证（`Admin/`，新）：
    - `AdminAccountService`：PBKDF2-SHA256，210000 次，16 字节随机盐，32 字节哈希，`FixedTimeEquals` 比较；会话戳由盐和哈希派生。
    - `AdminAccountInitializer`：托管服务，启动时按 `Gateway:Admin:InitialPassword` 创建账号。
    - `AdminPasswordCommand`：`reset-admin-password` 的核心逻辑，读 `TextReader`，可单测；交互终端用不回显的读取并要求输入两次。
    - `AdminAuthentication`：Cookie 方案、401 不重定向、每个请求核对会话戳；`AdminErrorCodes`：管理 API 的错误码。
  - 版本校验（`Releases/`，新）：`ManifestRules`（签名与结构）、`CdnClient`（HEAD 抽查、HEAD 不支持时改用 `GET Range: bytes=0-0`、下载安装包算 sha256）、`ContentReleaseService`（预检、差异摘要、旧对象清单、添加）、`LauncherReleaseService`、`ReleaseModels`。
  - 管理 API：`Api/AdminApi.cs`（全部端点、JSON 限定中间件、校验错误过滤器）、`Api/AdminModels.cs`（请求与响应形状，含 `ServerView`）。
  - 其他改动：
    - `Program.cs`：`Main` 返回退出码；处理 `reset-admin-password`；中间件顺序为 错误 → 认证 → 授权 → JSON 限定 → 端点。
    - `GatewayOptions.cs`：新增 `Admin.InitialPassword`、`CdnTimeoutSeconds`、`LauncherDownloadTimeoutSeconds`。
    - `GatewayServiceCollectionExtensions.cs`：注册以上服务，加 `cdn` HttpClient；启动校验 `SigningPublicKey` 必须为空或合法公钥。
    - `Storage/VersionRepositories.cs`：增加 `List()`，抽出公共读取。`Storage/AdminAccountRepository.cs`：增加事务内的 `Get`。
    - `Services/VersionServices.cs`：增加 `List()`。`Api/PublicApi.cs`：`ParseQuery` 改为 internal，供管理 API 复用。
    - `appsettings.json` 未改，仓库里没有任何密码。
  - 测试（`Dfo.Launcher.Gateway.Tests`，173 → 296，新增 123 个）：
    - `FreshnessAndProbeTests`：三项收紧。
    - `AdminAuthTests`、`AdminNotInitializedTests`：认证。
    - `AdminContentApiTests`：公告、活动、维护、操作记录、概览。
    - `AdminVersionApiTests`、`SigningKeyNotConfiguredTests`：AC-014。
    - `AdminServerApiTests`：绑定四种结果、token 不外露、PVF 比较、刷新、维护。
    - `AdminPersistenceTests`：重启后数据仍在。
    - 基础设施：`ReleaseWorkspace`（用发布工具核心类与 MockCdn 生成真实产物）、`ScriptedServer`、`NonHttpServer`。`GatewayTestHost` 改为每个实例临时生成初始密码，显式覆盖环境变量，Cookie 密钥只放内存。
    - 测试项目新增对 `Dfo.ReleaseTool` 的项目引用。`Directory.Packages.props` 未改。
- **Why**（实质性的本地选择）：
  - **启动后首次轮询前**的健康状况显示为"失联"，detail 为"网关启动后尚未完成首次轮询"。计划只要求 `status` 不返回 ready，这里与"轮询卡住"共用一条修正路径，后台与 `status` 的判断保持一致。读取时先读标志再读状态：两者之间恰好完成一次轮询时，最坏是把新快照当作未轮询，不会把旧快照当作新鲜。
  - **"不是 HTTP"的边界**：
    - 判为无效：`InvalidResponse`、`HttpProtocolError`、`SecureConnectionError`（TLS 握手失败，多半是对 http 端口用了 https 或证书不对）、`VersionNegotiationError`、`ConfigurationLimitExceeded`。
    - 判为失联：`ConnectionError`、`NameResolutionError`、`ResponseEnded`（对方不回应就断开）、`Unknown`、超时。`ResponseEnded` 留在失联，是因为 mock 的 Down 模式正是"接受后中止连接"，TASK-04 的测试按失联断言。
  - **预检顺序与安全**：按"签名 → 结构 → 版本号 → CDN"执行，任一步失败就停止。签名通过之前不解析内容，也不访问任何地址，避免未签名文件让网关去请求任意地址（SSRF）。
  - **抽查对象的选择**：`Script.pvf` 优先，其次是有效版本里没有的对象（刚上传、最可能漏传），再按文件顺序补足；同一对象只查一次。选择是确定性的，方便测试。
  - **差异摘要**的语义与发布工具的 `ContentPublisher.Compare` 一致。测试直接拿发布工具算出的 `Diff` 与网关的结果对照。网关不能引用发布工具（可执行项目），Contracts 也不在本单元范围内，所以在网关里另写了一份。
  - **会话戳**：由盐和哈希派生，写进 Cookie，每个请求都与库里的值比对。命令行在另一个进程里改密码后，已登录的会话立即失效；不需要改表结构。
  - **请求体处理**：管理 API 自己读取并反序列化请求体，不用 minimal API 的参数绑定。这样 415、400、413 都能统一返回 `ApiError`。`ServerBindingService` 有一个名为 `BindAsync` 的实例方法，会被 minimal API 误认作自定义绑定，所以在参数上标了 `[FromServices]`。
  - **操作记录不含后台账号**：试过把账号创建和改密码写进操作记录，但这超出计划列出的范围（玩家可见内容、维护、绑定），还会打乱 TASK-04 中按条数断言操作记录的测试，已撤回。
- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx`：0 警告 0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：共跑三轮，结果完全相同。其中最后两轮按"build 后 test"各跑一次。Launcher.Tests 79、Updates.Tests 254、Gateway.Tests 296，全部通过。
  - 变异检查：
    - 去掉管理 API 分组上的 `RequireAuthorization()`：42 个测试失败。
    - 让签名校验恒为通过：4 个测试失败。
    - 两处都已恢复。
  - 独立进程冒烟：
    - 数据库放在 scratchpad 临时目录。
    - `echo <临时密码> | Dfo.Launcher.Gateway.exe reset-admin-password --Gateway:DatabasePath=...` 退出码 0；输入 `short` 退出码 1。
    - 用 Kestrel 起网关后，`POST session` 登录成功；`GET server` 返回未绑定视图；未带 Cookie 访问 `GET overview` 得到 401；`versions/content/preview` 返回 `signing_key_not_configured`。
    - 数据库文件和日志里都搜不到明文密码。
    - 进程已结束，临时目录已删除。
- **Remaining**：
  - **会话密钥位置**：Cookie 加密用 ASP.NET Data Protection 的默认密钥位置。Windows 下在当前用户目录，用 DPAPI 保护。换机器、换运行账号或多实例部署时，旧会话会失效，需要为部署配置固定的密钥目录。这属于部署事项，本单元未处理。
  - **登录限速**：失败延时是每个请求固定 1 秒，并发尝试不受限制。如需更强的限速，可以在反向代理上做，或另开单元。
  - **未测的分类**：DNS 失败判为失联只在分类表里单测了，没有做端到端测试。原因是测试机的 DNS 行为不可控。
  - **命令行乱码**：`reset-admin-password` 的中文提示用控制台代码页输出。在 GBK 控制台里通过管道读取时会显示乱码，只影响显示。
  - **给 TASK-06 的接口形状**：
    - 预检返回 `ContentPreview` / `LauncherPreview`。
    - 添加成功返回 201 `{version, preview, warning?}`。
    - 添加失败返回 400 `{code, message, preview}`：`code` 取第一条错误，`message` 是所有错误合并。
    - 服务端视图为 `ServerView`，其中 `pvf` 子对象是 `{serverPvf, clientVersion, clientPvf, pvfMatch}`。
    - 版本列表不含版本文件原文。
  - 需要评审确认的自定规则见下一节。

### 计划中没有、由本单元自定的规则

1. **启动后首次轮询前**：后台视图把健康状况显示为"失联"，detail 为"网关启动后尚未完成首次轮询"。
2. **"不是 HTTP"的具体边界**：见 Why。TLS 握手失败算无效；对方不回应就断开（`ResponseEnded`）算失联。
3. **管理 API 的状态码与错误码**：
   - 未初始化时登录返回 503 `admin_not_initialized`。
   - 未登录返回 401 `unauthorized`，密码错误返回 401 `invalid_credentials`。
   - 非 JSON 返回 415 `unsupported_media_type`；对象不存在返回 404 `not_found`；请求体超过 8 MiB 返回 413。
   - 版本类错误码：`invalid_signature`、`invalid_manifest`、`version_not_greater`、`object_unavailable`、`package_unavailable`、`package_mismatch`。
   - 绑定失败的错误码：`token_rejected`、`not_a_server`、`unreachable`。
   - 添加成功返回 201，删除成功返回 204。
4. **密码规则**：8–256 个字符，不能含控制字符。初始密码不合格时网关启动失败。
5. **会话**：
   - 密码错误时固定延时 1 秒。
   - Cookie 路径为 `/admin`，持久 Cookie，`Expires` 为 12 小时。
   - `Secure` 标志跟随请求协议，便于在内网用 http 部署。
   - 改密码后旧会话立即失效。
6. **JSON 限定的范围**：POST、PUT、PATCH 以及带请求体的 DELETE 必须是 `application/json`；不带请求体的 DELETE 不限制。charset 只接受 utf-8。
7. **版本文件的结构规则**：
   - `files` 至少 1 项，路径忽略大小写后不能重复。
   - 路径不能含 `\`、`:` 或控制字符，不能以 `/` 开头，不能有空段、`.` 或 `..`。
   - `size` 与 `zsize` 不能为负。
   - `objectBase` 必须是不带查询串和片段的 http/https 地址。
   - `protect` 模式必须能被 `ProtectMatcher` 接受。
   - 结构错误最多列出 20 条，其余合并成一句。
8. **启动器配置的规则**：`url` 必须是 http/https 地址，`size` 必须大于 0。下载安装包要求 200；读到的字节超过声明的大小就停止。
9. **CDN 访问**：
   - 只有 405 和 501 视为"不支持 HEAD"。
   - 最多跟随 5 次跳转。
   - 新增两个配置项：抽查超时 `CdnTimeoutSeconds`，默认 10；安装包下载超时 `LauncherDownloadTimeoutSeconds`，默认 300。
10. **预检的停止与抽查顺序**：预检某一步失败就停止，签名通过前不访问任何地址。抽查顺序为：`Script.pvf`、新对象、其余文件。
11. **更新内容不能为空白**：添加版本时检查，违反时返回 400，`fieldErrors.notes`。
12. **请求格式**：
    - `manifest` 以字符串（原文）提交。
    - 活动的 `summary` 缺失时视为空串，`carousel` 缺失时视为 false。
    - `maintenance` 必须是布尔值。
13. **额外返回的字段**：预检结果多返回 `unusedBytes`（不再使用的对象占用的字节数），原型里显示了这个值。版本列表多返回文件数、总大小、`objectBase` 等摘要。
14. **公钥启动校验**：`Gateway:SigningPublicKey` 非空但不是 32 字节公钥时，网关启动失败。

### 快速评审

- 第 1 轮：approved，没有阻塞问题。核对了认证、坏版本的拦截、token 不外露、三项收紧，以及执行者自定的 14 条规则。
- 非阻塞建议的去向：
  - 登录并发与 CPU 消耗、重设密码时的首尾空白，以及会话密钥目录，三项并入 TASK-06 的网关小改。
  - `refresh` 需要 JSON 头的问题，在 TASK-06 页面中统一发送 JSON 请求体。
  - 验签失败时不访问 CDN 的断言，并入 TASK-06。
  - 反向代理、Secure Cookie、安装包下载耗时，记入设计稿的部署事项（T-009）。
