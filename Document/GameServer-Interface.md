# 游戏服务端接口约定（gate API）

本文约定启动器网关、单机启动器与游戏服务端之间的 HTTP 接口。游戏服务端不依赖网关。设计背景见《启动器 V2 设计方案》（`LauncherV2-Design.md`）第 4.2–4.4 节。

服务端行为以服务端仓 `Document/GateApi.md` 为准，实现见服务端 issue Gloria-GK-406/DNF-JP-86-Server#304（分支 `feature/304-gate-api`）。本文只写调用方需要的部分。

共享模型与校验代码在 `Launcher/Dfo.Launcher.Contracts`：
- `GameServer` 命名空间：`GameServerStatus`、`GameServerStatusValidator`、`GameServerRoutes`；
- `Gateway` 命名空间：`CredentialsRequest`、`PasswordChangeRequest`、`RegisterResponse`、`LoginResponse`、`ApiError`。

## 1. 目的

- 网关绑定服务端时，确认对方是合法的游戏服务端，并取得启动所需的信息：启动方式、Channel 公共地址、是否开放注册。
- 网关每 10 秒轮询一次服务端状态，判定为健康、无效或失联，并用 `pvfSha256` 与当前有效版本文件中 `Script.pvf` 的 sha256 比对。
- 网关把启动器的注册、登录、改密请求转发给服务端，原样返回结果。单机启动器则直接调用同样的接口。

## 2. 认证与地址

- 四个接口都在 `/api/gate/v1/` 下，全部要求 `Authorization: Bearer <token>`，scheme 不区分大小写。
- token 由服务端配置提供，键为 `LauncherAuth:GateToken`，也可用环境变量 `LauncherAuth__GateToken` 提供，环境变量优先。token 至少 32 个字符。
  - 网关：运营在后台绑定服务端时填写 token，网关保存后不再以明文返回给后台页面。
  - 单机启动器：token 写在 `Launcher.ini` 里。
- **绑定地址**只含 `scheme://host:port`（或 `scheme://域名`），不带路径。状态接口路径 `api/gate/v1/status` 和 `login` 字段都相对于这个地址的根拼接。
- 服务端不再强制 HTTPS。跨公网部署时，由运维在服务端监听端口配置 HTTPS。网关与单机启动器使用同一个 token。

## 3. 状态接口

```
GET {绑定地址}/api/gate/v1/status
Authorization: Bearer <token>
```

成功时返回 200，`Content-Type: application/json`，UTF-8，字段名用 camelCase。

### 3.1 字段

| 字段 | 类型 | 必填 | 含义 |
|---|---|---|---|
| `version` | string | 是 | 服务端程序版本，非空。网关只展示。 |
| `state` | string | 是 | 运行状态，目前固定为 `running`。网关只展示，不据此判定健康。 |
| `pvfSha256` | string | 是 | 服务端正在使用的 PVF 的 sha256，64 位十六进制。网关比对时不区分大小写。 |
| `online` | int | 否 | 当前在线人数，不小于 0。服务端目前不输出。 |
| `startedAt` | string（ISO 8601，UTC） | 否 | 服务端启动时间。 |
| `launch` | string | 是 | `DNF.exe` 的启动方式，如 `a21`，非空。网关原样转给启动器。 |
| `channel` | object | 是 | Channel 公共地址：`host`（string，非空）、`port`（int，1–65535）。网关原样转给启动器，不另存。 |
| `gamePorts` | int[] | 否 | Game 端口，每项 1–65535。网关只展示。 |
| `login` | string | 是 | 注册、登录、改密接口相对绑定地址的路径前缀，目前为 `/api/gate/v1`。必须以 `/` 开头，不能以 `//` 开头，不能含 `?`、`#`、`\`。末尾的 `/` 会被去掉。 |
| `admin` | string | 否 | 服务端 GM 后台地址，后台显示为"后台路径"。 |
| `registration` | bool | 是 | 是否开放注册。网关原样转给启动器。 |

### 3.2 示例

```json
{
  "version": "0.2.13",
  "state": "running",
  "pvfSha256": "<64 位十六进制>",
  "startedAt": "2026-11-09T02:00:00+00:00",
  "launch": "a21",
  "channel": { "host": "127.0.0.1", "port": 7001 },
  "gamePorts": [10010, 10011, 10100],
  "login": "/api/gate/v1",
  "admin": "http://127.0.0.1:18081/gm/",
  "registration": true
}
```

### 3.3 状态码与网关的判定

| 服务端响应 | 含义 | 网关绑定 | 网关轮询的健康状况与原因 |
|---|---|---|---|
| 200，内容合法 | 正常 | 允许绑定，保存名称、地址、token 和本次返回的内容 | 健康 |
| 200，内容不合法（JSON 非法、必填字段缺失、类型或取值不符第 3.1 节） | 不是合法的服务端 | 拒绝：不是合法的游戏服务端 | 无效，原因为校验错误 |
| 401 `unauthorized` | token 错误 | 拒绝：token 被拒（401） | 无效：`token 被拒（401）` |
| 429 `too_many_requests` | token 错误次数过多，正在被限流 | 拒绝：token 被拒（429） | 无效：`token 被拒（429，失败次数过多）` |
| 404 | 服务端未配置 gate token，或者地址、端口不对 | 拒绝：不是合法的游戏服务端 | 无效：`未启用 gate 接口或地址不对（404）` |
| 503 `service_unavailable` | 服务端未就绪（启动中，或 PVF 摘要取不到） | 拒绝：服务端未就绪（503） | 无效：`服务端未就绪（503）` |
| 其他状态码（含 3xx、5xx） | 不是约定的服务端。网关不跟随跳转 | 拒绝：不是合法的游戏服务端 | 无效：`http N` |
| 连接失败、超时 | 服务端不可达 | 拒绝：连不上服务端 | 失联 |

- 有效 token 不受限流影响。轮换 token 后，网关先收到 401，失败次数过多后收到 429。用新 token 重新绑定即可恢复。
- 网关保存最后一次健康时返回的内容。无效或失联时，后台显示最后一次成功的值，并以弱化样式显示。
- 健康状况只描述服务端本身，与网关的维护开关无关。
- 网关只有在服务端健康时才可能返回 `ready`；另外还要求 `pvfSha256` 与当前有效版本文件中 `Script.pvf` 的 sha256 一致。有效版本文件里没有 `Script.pvf` 条目时，不做这项比较。

## 4. 注册、登录与改密

路径由状态响应的 `login` 字段给出：

```
POST {绑定地址}{login}/register
POST {绑定地址}{login}/login
POST {绑定地址}{login}/password
Authorization: Bearer <token>
X-Forwarded-For: <启动器客户端 IP>（只由网关添加）
Content-Type: application/json
```

| 接口 | 请求体 | 成功 |
|---|---|---|
| `register` | `{ "loginId": "…", "password": "…" }` | 201 `{ "loginId": "…" }` |
| `login` | `{ "loginId": "…", "password": "…" }` | 200 `{ "mId": "…", "ticket": "…", "expiresAtUtc": "…", "channel": { "host": "…", "port": 7001 } }` |
| `password` | `{ "loginId": "…", "oldPassword": "…", "newPassword": "…" }` | 204，无响应体 |

改密要求 HTTP 和游戏服务就绪。旧密码按登录规则校验，新密码沿用注册规则（8–128 个 Unicode 标量值，不能含 NUL）。字段错误沿用请求字段名。网关转发改密请求的上限是 8192 字节，与 Gate 一致。注册和登录的网关上限仍为 4096 字节。

错误响应体统一为 `{ "code": "…", "message": "…", "fieldErrors": { "字段": "错误" } }`，`fieldErrors` 可以省略或为 null。

| 状态码 | `code` | 场景 |
|---|---|---|
| 400 | `invalid_request` | 请求字段无效，可带 `fieldErrors` |
| 401 | `unauthorized` | token 缺失或不匹配 |
| 401 | `invalid_credentials` | 账号不存在，或登录密码、改密旧密码错误 |
| 429 | `too_many_requests` | 该来源 token 错误次数过多 |
| 404 | `not_found` | 服务端未配置 gate token |
| 409 | `account_exists` | 注册时账号已存在 |
| 500 | `internal_error` | 服务端内部错误 |
| 503 | `service_unavailable` | 服务端尚未就绪 |

网关的转发规则：

- 只有网关 `status` 为 `ready` 时才转发。否则直接拒绝，返回 503，`code` 为 `maintenance`、`server_unavailable` 或 `pvf_mismatch`，不调用服务端。
- 转发时带上绑定的 Bearer token 和 `X-Forwarded-For`（启动器客户端的 IP）。服务端只对带有效 token 的请求采信这个头。
- 服务端返回的状态码和响应体原样转给启动器，错误响应也一样。登录响应中的 `channel` 由服务端给出，网关不改写。
- 网关不记录、不缓存密码和票据。
- 注册、登录、改密返回 401 或 429 时，网关同样原样转发，健康判定只看状态接口。启动器按 `code` 区分：
  - `invalid_credentials` 提示账号或密码错误；
  - 改密时账号或旧密码错误使用同一提示。token 错误、服务未就绪和字段错误分别提示。

## 5. 兼容规则

- 服务端可以在任何响应中新增字段。网关忽略未知字段，不会因此判定为无效。
- 删除必填字段、改变字段类型或含义，属于不兼容变更，需要使用新路径（`/api/gate/v2/…`），并与网关同步发布。
- 可选字段可以缺省，网关在后台显示为空。
- 本文旧版约定的状态路径和服务端旧的启动器登录接口都已删除，以本文为准。
