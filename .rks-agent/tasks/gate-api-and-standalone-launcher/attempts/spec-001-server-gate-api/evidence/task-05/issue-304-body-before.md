## 背景

启动器 V2 新增了独立的**启动器网关**，代码在 Gloria-GK-406/DNF-JP-86-Launcher。启动器只和网关通信，网关再通过 HTTP 调用游戏服务端：

- 每 10 秒轮询服务端状态，据此判断服务端是健康、无效还是失联，并比对 PVF；
- 转发启动器的注册与登录请求。

网关侧已经实现完毕，并用 mock 服务端跑通了 e2e。接口约定写在启动器仓的 `Document/GameServer-Interface.md`（`claude/project-thread-550fso` 分支），本 issue 把服务端需要实现的部分摘录在下面，读者不必另看那份文档。关联 #291（CDN 热更新占位）。

## 接口约定（服务端要实现的）

### 1. 认证

- 网关调用的每个接口都带 `Authorization: Bearer <token>`。token 由服务端配置提供，运营在网关后台绑定服务端时填入。
- token 缺失或不匹配时返回 401，响应体为 `{ "code": "unauthorized", "message": "…" }`。
- 绑定地址只包含 `scheme://host:port`，不带路径；下文的路径都从根拼接。

### 2. `GET /internal/v1/status`（新增）

返回 200，`application/json`，UTF-8，字段名用 camelCase：

| 字段 | 类型 | 必填 | 含义 |
|---|---|---|---|
| `version` | string | 是 | 服务端程序版本，与 GM `server-info` 的 `version` 相同 |
| `state` | string | 是 | 例如 `running`；网关只展示，不参与判断 |
| `pvfSha256` | string | 是 | 当前使用的 PVF 的 sha256，64 位十六进制 |
| `online` | int | 否 | 当前在线人数 |
| `startedAt` | string（ISO 8601，UTC） | 否 | 本进程的启动时间 |
| `launch` | string | 是 | `DNF.exe` 的启动方式，目前为 `a21` |
| `channel` | `{host, port}` | 是 | Channel 公共地址，必须与登录响应里的 `channel` 是同一份配置 |
| `gamePorts` | int[] | 否 | Game 端口 |
| `login` | string | 是 | 注册与登录接口的路径前缀，以 `/` 开头，为 `/api/launcher/v1` |
| `admin` | string | 否 | GM 后台的地址，在网关后台显示为"后台路径" |
| `registration` | bool | 是 | 是否开放注册 |

网关如何判定服务端状态：

| 服务端的响应 | 网关判定 |
|---|---|
| 200，且内容符合上表 | 健康 |
| 401、其他状态码、内容不合法、对方回的不是 HTTP | 无效 |
| 连接失败或超时 | 失联 |

网关会忽略未知字段，所以服务端可以随时加字段；删除必填字段或改变字段类型属于不兼容变更。

### 3. 注册与登录（现有接口，需要改造）

- 路径 `POST /api/launcher/v1/register` 和 `/login`，请求体、响应体、错误码都**保持现状不变**。
- 网关转发时带上同一个 Bearer token，以及 `X-Forwarded-For: <启动器客户端 IP>`。
- 网关把响应的状态码和响应体原样返回给启动器。
- 401 用 `code` 区分两种情况：`unauthorized` 表示 token 错误，`invalid_credentials` 表示账号或密码错误。

## 实现方案

### A. 配置（`LauncherAuth` 节扩展）

| 键 | 默认值 | 说明 |
|---|---|---|
| `LauncherAuth:GatewayToken` | 空 | 网关 token。只通过环境变量 `LauncherAuth__GatewayToken` 或机器本地配置提供，**不进仓库**。为空时，状态接口不可用（404），注册与登录保持现状（兼容过渡期）；非空时长度至少 32 个字符 |
| `LauncherAuth:Launch` | `a21` | 状态接口的 `launch` 字段 |
| `LauncherAuth:AdminUrl` | 空 | 状态接口的 `admin` 字段。为空且 GmWeb 已启用时，取 `GmWeb:ListenUrl` + `/gm/`。GmWeb 只监听 127.0.0.1 时，这个地址对网关无用，可以在这里写成内网可达的地址 |
| `LauncherAuth:PublicChannel` | 现有 | 继续作为 Channel 公共地址的唯一来源，状态接口和登录响应都从这里读 |

token 生成方式写进运维文档，例如 PowerShell：`[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))`。

### B. 网关 token 中间件（`Dfo.Server.HttpApi`）

- 新增 `GatewayEndpointMetadata`，标在状态、注册、登录三个端点上。
- 新增 `GatewayTokenMiddleware`，放在 `UseRouting` 之后、`CredentialTransportGateMiddleware` **之前**：
  - 端点带 `GatewayEndpointMetadata` 且已配置 token 时，校验 `Authorization: Bearer`，用 `CryptographicOperations.FixedTimeEquals` 做常量时间比较。不通过就返回 401 `unauthorized`；通过就在 `HttpContext.Items` 里记下"已认证的网关请求"。
  - 没有配置 token 时，状态接口一律返回 404，注册与登录照旧。
- `CredentialTransportGateMiddleware` 遇到已认证的网关请求时**放行**，不再要求 HTTPS 或 loopback。否则网关经内网 HTTP 转发的注册、登录会全部返回 400 `secure_transport_required`。跨公网部署时，仍由运维给这个监听端口配置 HTTPS。
- 只对已认证的网关请求采信 `X-Forwarded-For`，作为客户端 IP，目前只写日志；未认证的请求忽略这个头。

### C. 状态端点（`Dfo.Server.HttpApi`，新文件，例如 `GatewayStatusEndpoints.cs`）

- 挂在 LauncherAuth 监听面上，即现有 `HttpListenerScope`，与 `/api/launcher/v1/*` 同一个端口。
- 各字段的来源：
  - `version`：与 `GmServerInfoEndpoints` 相同，取 InformationalVersion 去掉 `+` 之后的部分。抽成共享的小工具类，两处共用。
  - `pvfSha256`：`IContentArchiveIdentity.Sha256Async`，与 GM `server-info` 同源。
  - `gamePorts`：读 `Networking:GamePorts`，和 `server-info` 用同一套读取与默认值，同样抽成共享方法。
  - `startedAt`：Host 启动时记录的时间（`TimeProvider`）。
  - `channel`：`LauncherAuth:PublicChannel`；`launch`、`admin` 按 A 节；`login` 固定为 `/api/launcher/v1`。
  - `registration`：与现有 bootstrap 一致，第一版固定为 `true`。是否加注册开关见"待定"。
  - `online`：第一版不报（字段可选）。有了现成的只读在线计数后再补，见"待定"。
- `HttpApiReadiness` 未就绪时返回 503 `service_unavailable`。网关会把它判为"无效"，不会转发登录。就绪时 `state` 为 `running`。
- 执行模型：这个路由只读配置、档案摘要和就绪标志，不碰玩法状态。按现有约定标 `OutsideGameplay`，理由与 `server-info` 相同（"PVF 内容源与缓存：配置与档案摘要"），并在规格附录 B 补一行。

### D. `/api/launcher/v1/bootstrap`

V2 启动器不再调用它，它的信息改由状态接口提供。建议在配置了 `GatewayToken` 之后，这个接口也要求网关 token。旧版启动器反正已经无法直接登录，保留它没有意义。也可以在本 issue 里直接删除，见"待定"。

### E. 测试（对应的测试项目）

- 未配置 token：状态接口返回 404，注册与登录的行为与现在完全相同（回归测试）。
- 已配置 token：
  - 状态接口：缺少 token、token 错误时返回 401 `unauthorized`；token 正确时返回 200，字段名、类型与上表逐项一致；`pvfSha256` 与 `server-info` 相同；`channel` 与登录响应相同。
  - 未就绪时返回 503。
  - 注册与登录：没有 token 时返回 401 `unauthorized`；有 token、经非 loopback 的 HTTP 访问时**不再**返回 `secure_transport_required`；没有 token、经非 loopback 的 HTTP 访问时，按 token 中间件先行拒绝。
  - `X-Forwarded-For` 只在 token 正确时被采信。
  - token 比较不因长度不同而抛异常。
- 监听边界：状态接口在 GmWeb 端口上访问返回 404，与现有 `HttpListenerBoundaryMiddleware` 的行为一致。

### F. 实测

用启动器仓的网关绑定真实服务端：先填错 token、再填对，确认后台显示"健康"，PVF 一致。启动器经网关注册、登录并启动客户端，进入选人界面。

## 实现后的 HTTP 接口分布

| 监听面（配置） | 调用方 | 路由 | 认证 |
|---|---|---|---|
| LauncherAuth（`LauncherAuth:ListenUrl`，只对网关开放：内网或防火墙白名单） | **网关** | `GET /internal/v1/status`（新增） | 网关 Bearer token |
| 同上 | **网关**（代启动器转发） | `POST /api/launcher/v1/register`、`POST /api/launcher/v1/login` | 网关 Bearer token；带 token 的请求不受 HTTPS 限制 |
| 同上 | 无（V2 启动器不用） | `GET /api/launcher/v1/bootstrap` | 按 D 节处理 |
| GmWeb（`GmWeb:ListenUrl`，默认 127.0.0.1） | **GM 后台页面** | `/api/gm/v1/auth/*`、`players`、`mail`、`cera`、`initialization`、`daily-refill`、`events`、`items`、`audit`、`server-info`、`health`，以及静态页 `/gm/*` | GM 会话 Cookie + CSRF + 权限，**不变** |
| Channel 7001、Game 端口（TCP） | 客户端 | 游戏协议 | 票据，**不变** |

职责划分：

- 网关只用 LauncherAuth 监听面，只调用上面三个路由，不碰任何 `/api/gm/*`。
- GM 后台只用 GmWeb 监听面，不需要知道网关的存在。
- 状态接口与 GM `server-info` 的部分字段同源（版本、PVF 摘要、Game 端口），实现上共享读取代码，但它们是**两个面向不同调用方的接口**，不合并：`server-info` 继续服务 GM 页面，并带 `gmPort`、`networkEnabled` 等 GM 专用字段。
- 启动器（玩家端）不再直接访问服务端的任何 HTTP 接口，`LauncherAuth:ListenUrl` 不应再对玩家网络开放。

## 待定（实现时请先确认）

1. `bootstrap` 是加上 token 要求，还是直接删除。
2. 是否给注册加开关（`LauncherAuth:RegistrationEnabled`）：关闭时状态接口报 `registration: false`，注册接口返回什么错误码，需要和启动器仓的约定文档同步补上。
3. `online` 的数据来源：Game 端已认证的连接数等，要不涉及玩法线程的只读计数。

## 不在本 issue 范围

- 网关本身（启动器仓，已完成）。
- 服务端到网关的任何反向调用（服务端不依赖网关）。
- 维护状态：维护是网关自己的开关，与服务端无关，服务端不需要感知。

---
_Generated by [Claude Code](https://claude.ai/code)_

