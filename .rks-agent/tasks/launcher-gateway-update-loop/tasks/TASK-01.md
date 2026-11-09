# TASK-01 — 共享契约项目与游戏服务端接口约定

## Task Unit Contract

- Revision: 1
- Outcome and references: `Dfo.Launcher.Contracts` 类库（全部公开 API 模型、游戏服务端接口模型、版本文件与启动器配置模型、Ed25519 签名与校验、版本号比较）及其测试；《游戏服务端接口约定》文档。覆盖 RQ-001、RQ-002，Plan T-001、BD-001、BD-004、BD-008；为 AC-001、AC-002 打基础。
- Owned boundary: `Launcher/Dfo.Launcher.Contracts/**`、`Launcher/Dfo.Launcher.Updates.Tests/**`（新建测试项目，本单元只放 Contracts 的测试）、`Launcher/Directory.Packages.props`（加包版本）、`DNF-JP-86-Launcher.slnx`（加项目）、`Document/GameServer-Interface.md`（新建）。
- Required checks: `dotnet build DNF-JP-86-Launcher.slnx`（警告即错误）通过；`dotnet test DNF-JP-86-Launcher.slnx` 全部通过（含原有 79 个测试）。
- Result review: required — 所有后续单元（网关、发布工具、更新子系统、mock）都消费这些模型与签名规则；一旦字段命名、签名输入或状态语义有误，错误会被层层固化，而本单元自己的测试只能证明内部自洽，证明不了它与设计稿、Spec 是否一致。

## Detailed Plan

### 1. 项目

- `Launcher/Dfo.Launcher.Contracts/Dfo.Launcher.Contracts.csproj`：`<TargetFramework>net10.0</TargetFramework>`，覆盖 `Directory.Build.props` 的 net10.0-windows。包引用 `BouncyCastle.Cryptography`，在 `Directory.Packages.props` 中固定版本（用 nuget.org 上发布满两周的最新稳定版，可用 `dotnet package search BouncyCastle.Cryptography --exact-match` 或访问 nuget API 确认）。
- `Launcher/Dfo.Launcher.Updates.Tests/Dfo.Launcher.Updates.Tests.csproj`：net10.0 xunit 项目，引用 Contracts；测试包沿用 `Directory.Packages.props` 中已有的版本，参照 `Launcher/Dfo.Launcher.Tests/Dfo.Launcher.Tests.csproj` 的写法。
- 两个项目都加入根目录的 `DNF-JP-86-Launcher.slnx`。

### 2. 模型

所有 JSON 一律使用 camelCase（`JsonSerializerDefaults.Web`），统一由公开的静态 `ContractJson.Options` 提供；未知字段在反序列化时忽略。命名空间按用途划分：`Dfo.Launcher.Contracts.Gateway`、`.GameServer`、`.Manifests`、`.Signing`。

**版本文件**：`ContentManifest`，字段对应设计稿第 6.3 节。

- `schema`（int）、`version`（string）、`createdAt`（DateTimeOffset）、`objectBase`（string，绝对 URL，以 `/` 结尾）、`files`、`protect`（string 列表）、`signature`（string，可空）。
- `files` 的每一项是 `ManifestFile`：`path`（以 `/` 分隔的相对路径）、`size`（long）、`sha256`（64 位小写十六进制）、`zsize`（long?）。
- 提供辅助方法：按路径查找文件，忽略大小写，因为 Windows 文件系统不区分大小写；取 `Script.pvf` 的条目。

**启动器配置**：`LauncherManifest`，字段为 `version`、`url`（安装包绝对 URL）、`sha256`、`size`（long）、`signature`。

**网关公开 API（v2）**：

- `GatewayStatus`：
  - `status` 取 `ready`、`maintenance`、`unavailable` 之一，用字符串常量类表示，不用 enum，避免前后端序列化差异；
  - `reason` 只在 `unavailable` 时出现，取 `server` 或 `pvf`；
  - `server` 只在 `ready` 时出现，为 `ServerInfo`，字段 `launch`、`channel{host,port}`、`registration`。
- `NoticeItem`：`id`、`title`、`body`、`publishedAt`。
- `EventItem`：`id`、`name`、`summary`、`startsAt?`、`endsAt?`、`carousel`。
- `ChangelogPage`：`items[]`、`page`、`pageSize`、`total`。每项是 `ChangelogEntry`：`kind` 取 `content` 或 `launcher`，加上 `version`、`addedAt`、`notes`。
- `ApiError`：`code`、`message`、`fieldErrors?`。错误码常量类至少包含：
  - 网关拒绝登录用：`maintenance`、`server_unavailable`、`pvf_mismatch`；
  - 网关尚无有效版本用：`no_version`。
- 登录与注册：`CredentialsRequest{loginId,password}`、`RegisterResponse{loginId}`、`LoginResponse{mId,ticket,expiresAtUtc,channel{host,port}}`。形状必须与现有 `Launcher/Dfo.Launcher/Api/LauncherApiClient.cs` 的 v1 调用完全一致，逐字段核对。

**端点约定**：`content` 端点的响应体就是签名版本文件本身，`launcher` 端点的响应体就是签名启动器配置本身，不再外包一层，这样校验签名时拿到的就是原始文档；没有有效版本时返回 404 加 `ApiError{code:"no_version"}`。路径常量放在 `GatewayRoutes` 静态类里：

- `api/launcher/v2/status`
- `api/launcher/v2/notices`
- `api/launcher/v2/events`
- `api/launcher/v2/content`
- `api/launcher/v2/launcher`
- `api/launcher/v2/changelog`（`?page=&pageSize=`）
- `api/launcher/v2/register`
- `api/launcher/v2/login`

**游戏服务端接口**：`GameServerStatus`，字段与设计稿第 4.3 节示例一一对应：`version`、`state`、`pvfSha256`、`online`、`startedAt`、`launch`、`channel{host,port}`、`gamePorts`（int[]）、`login`、`admin`、`registration`。另提供 `GameServerStatusValidator.Validate(...)`，返回是否合法以及错误列表。合法的条件：

- 必填字段齐全：`version`、`state`、`pvfSha256` 为 64 位十六进制、`launch`、`channel`（host 非空，port 在 1–65535）、`login` 以 `/` 开头、`registration`；
- `gamePorts`、`online`、`startedAt`、`admin` 是可选字段。

网关以后用这个校验器区分"健康"与"无效"。路径常量 `internal/v1/status`。

### 3. 签名（BD-001）

- `ManifestCanonicalizer.GetSigningBytes(string json)`：用 `JsonNode.Parse` 解析，要求顶层是对象，删除顶层 `signature`，再用 `ToJsonString(new JsonSerializerOptions { WriteIndented = false })` 输出 UTF-8 字节。数字与字符串的原文要保持不变：先用测试确认 `JsonNode` 再序列化时会保留原始数字文本；如果不保留，改用 `Utf8JsonReader`/`Utf8JsonWriter` 逐 token 复制，并跳过顶层 `signature`。
- `Ed25519Signer`：从 32 字节私钥（base64）创建，`Sign(string json)` 返回填入 `signature` 的新 JSON 文本（缩进输出，便于人工阅读，签名输入与缩进无关）。
- `Ed25519Verifier`：从 32 字节公钥（base64）创建，`Verify(string json)` 返回 bool。签名缺失、不是 base64、长度不对、JSON 非法时一律返回 false，不抛异常。
- `Ed25519KeyPair.Generate()`：返回 base64 编码的私钥和公钥。
- `SignedDocument.Parse<T>(string json, Ed25519Verifier verifier)`：先校验签名再反序列化，失败时返回明确的结果类型，不用异常做控制流。

### 4. 版本号

`ReleaseVersion` 解析由点分隔的 1–4 段非负整数（如 `0.2.14`、`1.4.0`），按段比较，缺失的段视为 0，`1.4` 等于 `1.4.0`。不支持预发布后缀。提供 `TryParse`、比较运算与 `ToString`，`ToString` 返回原文。

### 5. 接口约定文档

新建 `Document/GameServer-Interface.md`，标题为《游戏服务端接口约定》，用中文写。内容：

- 目的；
- 认证：Bearer token，由服务端配置生成，网关保存；
- `GET /internal/v1/status`：字段表（类型、必填、含义）、示例、401 与其他错误的语义、网关如何判定健康、无效、失联；
- 注册与登录：路径由 `login` 字段给出，请求与响应形状与现有 v1 一致，含错误体 `{code,message,fieldErrors?}`；网关转发时带 `Authorization: Bearer` 与 `X-Forwarded-For`；
- 兼容规则：新增字段不破坏网关，网关忽略未知字段；
- 服务端仓需要做的改动清单：新增状态接口与 token 认证；`/api/launcher/v1` 只对网关开放；`pvfSha256` 可复用 GM `server-info` 的计算。

不写解释性的废话，示例值可以用设计稿第 4.3 节里的。

### 6. 测试（放在 Updates.Tests 的 `Contracts/` 目录下）

- 签名往返通过。
- 改动任意字段（版本号、某个文件的 sha256、protect 中的一项）、新增顶层字段、删除签名、换用另一把密钥签名、签名损坏，都导致校验失败。
- 重排空白、缩进后校验仍通过。
- 数字（大 size 值）的原文在签名输入中保持不变。
- `ReleaseVersion` 的比较与解析边界。
- 状态校验器：合法与各种非法情况。
- 网关 DTO 的 JSON 字段名与设计稿和 v1 一致：序列化后断言属性名。

### 执行顺序

先建项目和包引用，确认能还原并构建；然后依次做签名与测试、模型与测试、文档；最后跑全量构建与测试。

## Result

- **Outcome**：done。
- **Changed**：
  - `Launcher/Dfo.Launcher.Contracts/`（net10.0 类库）：`ContractJson.Options`、`ChannelEndpoint`、`ReleaseVersion`；`Manifests/`（`ContentManifest`+`ManifestFile`，含 `FindFile`/`FindPvf`；`LauncherManifest`）；`Gateway/`（`GatewayStatus`+`GatewayStates`/`UnavailableReasons`/`ServerInfo`，`NoticeItem`、`EventItem`、`ChangelogPage`/`ChangelogEntry`/`ChangelogKinds`，`ApiError`/`ApiErrorCodes`，`CredentialsRequest`/`RegisterResponse`/`LoginResponse`，`GatewayRoutes`）；`GameServer/`（`GameServerStatus`、`GameServerRoutes` 含 `LoginPath`/`RegisterPath`、`GameServerStatusValidator.Validate`/`Parse`）；`Signing/`（`ManifestCanonicalizer`、`Ed25519Signer`、`Ed25519Verifier`、`Ed25519KeyPair`、`SignedDocument.Parse<T>` + `SignedDocumentResult<T>`/`SignedDocumentStatus`）。
  - `Launcher/Dfo.Launcher.Updates.Tests/`（net10.0 xunit）：`Contracts/SigningTests.cs`、`ReleaseVersionTests.cs`、`GameServerStatusValidatorTests.cs`、`ContractJsonTests.cs`。
  - `Launcher/Directory.Packages.props` 加 `BouncyCastle.Cryptography` 2.7.0；`DNF-JP-86-Launcher.slnx` 加两个项目。
  - `Document/GameServer-Interface.md`《游戏服务端接口约定》。
- **Why**：
  - BouncyCastle.Cryptography 选 2.7.0：nuget.org 上最新稳定版，发布于 2026-07-30（满两周）；更新的只有 2.8.0-beta。
  - 签名输入保留 `JsonNode` 方案：实测 `JsonNode.Parse` → `ToJsonString` 保留数字原文（`9007199254740993`、`1.50`、`1e3` 不变），无需改 `Utf8JsonReader` 逐 token 复制。字符串按值重新编码（默认编码器），所以 `.` 与 `.` 等转义写法不影响签名，只有值的改变才影响；有测试固定这一行为。
  - 签名输入解析时禁止重复属性名、注释、尾随逗号（`AllowDuplicateProperties=false`），防止同名字段造成签名与反序列化看到不同内容。
  - `Ed25519Signer.Sign` 输出用 `\n` 换行、`UnsafeRelaxedJsonEscaping`（中文路径可读），`signature` 放在最后；已有签名会被替换。
  - `ContractJson.Options` 除 Web 默认与忽略未知字段外，还开启 `WhenWritingNull`（`reason`/`server`/`zsize`/`fieldErrors` 缺省时不写出）、`RespectNullableAnnotations` 与 `RespectRequiredConstructorParameters`，模型用 `required` 属性或位置记录，缺字段时反序列化失败；`GameServerStatus` 全部字段可空，由校验器给出错误列表。
  - `GameServerStatusValidator` 在计划之外加了几条：`login` 不能以 `//` 开头（协议相对地址会把转发目标换到别的主机）、不能含 `?`/`#`/`\`；可选字段出现时 `online` ≥ 0、`gamePorts` 每项 1–65535；`pvfSha256` 接受大小写十六进制。均写入接口约定文档。
  - `login` 是路径前缀，注册/登录路径为 `{login}/register`、`{login}/login`（与服务端现有 `/api/launcher/v1/register|login` 一致），由 `GameServerRoutes` 统一拼接并去掉末尾 `/`。
  - `ReleaseVersion` 拒绝前导零（`1.02`）与非 ASCII 数字，避免同一版本号有多种写法。
  - `NoticeItem`/`EventItem` 的 `id` 定为 long（网关 SQLite 行号）；`ApiErrorCodes` 另加 `invalid_request`（与 v1 一致，供 BD-008 管理 API 400 使用）。
- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 个警告，0 个错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：Dfo.Launcher.Tests 79/79 通过；Dfo.Launcher.Updates.Tests 123/123 通过；共 202，失败 0。
- **Remaining**：
  - 字符串的签名输入依赖 .NET 默认 `JavaScriptEncoder` 的转义集合；若将来 .NET 改变该集合，含需转义字符的旧签名可能失效。签名方与校验方目前同为 .NET 10，暂不处理。
  - 接口约定文档第 6 节的服务端改动需在服务端仓开 issue（设计稿第 13 节未决项 3）。
  - 现有 `Launcher/Dfo.Launcher/Api/LauncherApiClient.cs` 仍用私有的 v1 模型，待界面接线单元改用 Contracts。

### 第 2 轮（快速评审 changes_required 后的返工）

- 评审第 1 轮：changes_required。B1：接口约定文档没写服务端现有的 `CredentialTransportGateMiddleware`，非 HTTPS 且非 loopback 的注册、登录返回 400 `secure_transport_required`。
- 返工内容：
  - `Document/GameServer-Interface.md` 第 2 节：
    - 写明同一内网可以用 HTTP，跨公网必须用 HTTPS；
    - 定义绑定地址只含 `scheme://host:port`，不带路径；
    - 说明传输限制必须对带有效网关 token 的请求放行。
  - 第 4 节错误表补上 400 `secure_transport_required` 和 500 `internal_error`。
  - 第 6 节第 2 条写明服务端要对 token 认证通过的请求放行该中间件。
  - 采纳非阻塞建议 2：`SigningTests` 增加启动器配置的 `url`、`sha256`、`size`、`version` 篡改测试。
  - TASK-03 计划中的重复注册错误码改为 `account_exists`，与约定一致。
- Checks：`dotnet test Launcher/Dfo.Launcher.Updates.Tests` 127/127 通过。
- 留给后续单元的非阻塞建议：
  - 3. 版本文件的 `files:[null]` 与 `schema` 校验，交给 TASK-06 的消费端。
  - 5. `GatewayStatus` 的一致性检查（`ready` 必须带 `server`，`unavailable` 必须带 `reason`），交给启动器消费端。
  - 4. 设计稿 5.2 节缺少 `size`，作为偏差记入 T-009。

- 快速评审第 2 轮：approved（B1 已解决，无新问题）。按评审提醒，在接口约定第 6 节第 2 条补充了"token 认证须在传输限制判断之前完成"。
