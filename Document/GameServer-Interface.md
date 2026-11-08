# 游戏服务端接口约定

本文约定启动器网关与游戏服务端之间的 HTTP 接口。网关只通过这些接口调用游戏服务端，游戏服务端不依赖网关。设计背景见《启动器 V2 设计方案》（`LauncherV2-Design.md`）第 4.2–4.4 节。

共享模型与校验代码在 `Launcher/Dfo.Launcher.Contracts`：`GameServer.GameServerStatus`、`GameServer.GameServerStatusValidator`、`GameServer.GameServerRoutes`、`Gateway.CredentialsRequest` / `RegisterResponse` / `LoginResponse` / `ApiError`。

## 1. 目的

- 网关绑定服务端时确认对方是合法的游戏服务端，并取得启动所需的信息（启动方式、Channel 公共地址、是否开放注册）。
- 网关每 10 秒轮询服务端状态，判定健康 / 无效 / 失联，并用 `pvfSha256` 与当前有效版本文件中的 `Script.pvf` 比对。
- 网关把启动器的注册、登录请求转发给服务端，原样返回结果。

## 2. 认证

- 全部接口使用 `Authorization: Bearer <token>`。
- token 由服务端配置生成，运营在网关后台绑定服务端时填写，由网关保存；网关保存后不再以明文返回给后台页面。
- token 缺失或不匹配时服务端返回 401。两类接口的 401 含义不同：
  - 状态接口（第 3 节）：401 只表示 token 错误。服务端更换 token 后，网关在下次轮询时收到 401，判定为"无效"，需运营重新绑定。
  - 注册、登录接口（第 4 节）：401 可能是 token 错误，也可能是账号或密码错误，按响应体的 `code` 区分：`unauthorized` 为 token 错误，`invalid_credentials` 为账号或密码错误。
- 服务端地址必须只对网关可达（内网或防火墙白名单）。网关与服务端在同一内网时可以用 HTTP；跨公网时必须用 HTTPS。
- **绑定地址**只含 `scheme://host:port`（或 `scheme://域名`），不带路径。状态接口路径 `internal/v1/status` 与 `login` 字段都相对于这个地址的根拼接。
- 服务端现有的凭据接口传输限制（非 HTTPS 且非 loopback 的注册、登录返回 400 `secure_transport_required`）对带有效网关 token 的请求放行，见第 6 节第 2 条；否则网关经内网 HTTP 转发的注册、登录会全部失败。

## 3. 状态接口

```
GET {绑定地址}/internal/v1/status
Authorization: Bearer <token>
```

成功时返回 200，`Content-Type: application/json`，UTF-8，字段名 camelCase。

### 3.1 字段

| 字段 | 类型 | 必填 | 含义 |
|---|---|---|---|
| `version` | string | 是 | 服务端程序版本，非空。网关只展示。 |
| `state` | string | 是 | 运行状态，如 `running`，非空。网关只展示，不据此判定健康。 |
| `pvfSha256` | string | 是 | 服务端正在使用的 PVF 的 sha256，64 位十六进制。网关比对时不区分大小写。 |
| `online` | int | 否 | 当前在线人数，不小于 0。 |
| `startedAt` | string（ISO 8601，UTC） | 否 | 服务端启动时间。 |
| `launch` | string | 是 | `DNF.exe` 的启动方式，如 `a21`，非空。网关原样转给启动器。 |
| `channel` | object | 是 | Channel 公共地址：`host`（string，非空）、`port`（int，1–65535）。网关原样转给启动器，不另存一份。 |
| `gamePorts` | int[] | 否 | Game 端口，每项 1–65535。网关只展示。 |
| `login` | string | 是 | 注册、登录接口相对绑定地址的路径前缀，以 `/` 开头，不能以 `//` 开头，不能含 `?`、`#`、`\`。末尾的 `/` 会被去掉。 |
| `admin` | string | 否 | 服务端 GM 后台地址，后台显示为"后台路径"。 |
| `registration` | bool | 是 | 是否开放注册。网关原样转给启动器。 |

### 3.2 示例

```json
{
  "version": "0.2.6",
  "state": "running",
  "pvfSha256": "ab12…77c3",
  "online": 214,
  "startedAt": "2026-11-01T02:00:00Z",
  "launch": "a21",
  "channel": { "host": "203.0.113.7", "port": 7001 },
  "gamePorts": [10010, 10011, 10100],
  "login": "/api/launcher/v1",
  "admin": "http://10.0.0.12:7080/gm/",
  "registration": true
}
```

（`pvfSha256` 示例值有省略，实际必须是完整的 64 位十六进制。）

### 3.3 错误语义

| 响应 | 含义 |
|---|---|
| 200 且内容合法 | 正常 |
| 401 | token 缺失或不匹配（状态接口的 401 只有这一种含义）。响应体不作要求。 |
| 200 但内容不合法 | 不是合法的服务端（JSON 非法、必填字段缺失、类型或取值不符第 3.1 节） |
| 其他状态码（含 3xx、404、5xx） | 不是合法的服务端。网关不跟随跳转。 |
| 连接失败、超时 | 服务端不可达 |

### 3.4 网关的判定

绑定（运营填写名称、地址、token 后）：

| 状态接口结果 | 绑定结果 |
|---|---|
| 200 且内容合法 | 允许绑定，保存名称、地址、token 与本次返回内容 |
| 401 | 拒绝，提示 token 错误 |
| 连接失败、超时 | 拒绝，提示无法连接 |
| 其他 | 拒绝，提示不是合法的服务端 |

轮询（绑定后每 10 秒一次，后台可手动刷新），按最近一次结果判定：

| 状况 | 条件 |
|---|---|
| 健康 | 200 且内容合法 |
| 无效 | 能连上，但 401、内容不合法或其他状态码 |
| 失联 | 连接失败或超时 |

- 网关保存最后一次成功（健康）的返回内容；无效或失联时后台显示最后成功值并弱化。
- 健康状况只描述服务端本身，与网关的维护开关无关。
- 只有健康时网关才可能返回 `ready`；此外还要求 `pvfSha256` 与当前有效版本文件中 `Script.pvf` 的 sha256 一致（有效版本文件不含 `Script.pvf` 条目时不比较）。

## 4. 注册与登录

路径由状态响应的 `login` 字段给出：

```
POST {绑定地址}{login}/register
POST {绑定地址}{login}/login
Authorization: Bearer <token>
X-Forwarded-For: <启动器客户端 IP>
Content-Type: application/json
```

请求与响应与现有 `/api/launcher/v1` 完全一致：

| 接口 | 请求体 | 成功 |
|---|---|---|
| `register` | `{ "loginId": "…", "password": "…" }` | 201 `{ "loginId": "…" }` |
| `login` | `{ "loginId": "…", "password": "…" }` | 200 `{ "mId": "…", "ticket": "…", "expiresAtUtc": "…", "channel": { "host": "…", "port": 7001 } }` |

错误响应体统一为 `{ "code": "…", "message": "…", "fieldErrors": { "字段": "错误" } }`，`fieldErrors` 可省略或为 null。现有 v1 使用的错误：

| 状态码 | `code` | 场景 |
|---|---|---|
| 400 | `invalid_request` | 请求字段无效，可带 `fieldErrors` |
| 401 | `unauthorized` | token 缺失或不匹配（注册、登录都可能返回；第 6 节第 2 条） |
| 401 | `invalid_credentials` | 登录时账号或密码错误 |
| 400 | `secure_transport_required` | 凭据请求未经 HTTPS 且不来自 loopback（第 6 节第 2 条改动后，带有效网关 token 的请求不会再收到） |
| 409 | `account_exists` | 注册时账号已存在 |
| 500 | `internal_error` | 服务端内部错误 |
| 503 | `service_unavailable` | 服务端尚未就绪 |

网关的转发规则：

- 网关 `status` 为 `ready` 时才转发，否则直接拒绝（503，`code` 为 `maintenance`、`server_unavailable` 或 `pvf_mismatch`），不调用服务端。
- 转发时带绑定的 Bearer token 与 `X-Forwarded-For`（启动器客户端的 IP）。
- 服务端返回的状态码与响应体原样返回给启动器，包括错误响应。登录响应中的 `channel` 由服务端给出，网关不改写。
- 网关不记录、不缓存密码与票据。
- 注册、登录返回 401 时，网关同样原样转发，不区分原因，也不据此改变对服务端健康的判定（健康只由状态接口决定）。启动器按 `code` 区分：`invalid_credentials` 提示账号或密码错误；`unauthorized`（服务端换了 token、网关下次轮询前的转发会遇到）不当作账号或密码错误，显示服务端给出的消息。

## 5. 兼容规则

- 服务端可以在任何响应中新增字段，网关忽略未知字段，不因此判定为无效。
- 删除必填字段、改变字段类型或含义属于不兼容变更，需要新路径（`/internal/v2/…`），并与网关同步发布。
- 可选字段可以缺省，网关在后台显示为空。

## 6. 服务端仓需要的改动

1. 新增 `GET /internal/v1/status`，返回第 3.1 节字段，并做 Bearer token 认证：token 由服务端配置生成，比较时用常量时间比较。
2. `/api/launcher/v1/register`、`/api/launcher/v1/login` 只对网关开放：要求同一个 Bearer token（并在网络层只允许网关访问），token 缺失或不匹配时返回 401 `unauthorized`，不能用 `invalid_credentials`。只有认证通过的请求才采信 `X-Forwarded-For` 作为客户端 IP。现有 `CredentialTransportGateMiddleware`（`Dfo.Server.HttpApi/HttpApiApplicationExtensions.cs`）要对 token 认证通过的请求放行，不再要求 HTTPS 或 loopback；网关与服务端跨公网时仍须部署 HTTPS。token 认证必须在该中间件判断之前完成（或在中间件内完成），否则它无法区分已认证的网关请求。
3. `pvfSha256` 复用 GM 接口 `server-info` 的计算（`Dfo.Server.GmWeb/GmServerInfoEndpoints.cs` 中的 `archive.Sha256Async`）。
4. `channel` 与登录响应使用同一份 Channel 公共地址配置；`admin` 取 GM 后台的监听地址；`registration` 取注册开关配置。
5. 启动器 v2 不再调用 `/api/launcher/v1/bootstrap`，其信息由状态接口经网关提供。
