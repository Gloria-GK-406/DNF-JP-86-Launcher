> 本 issue 的方案已于 2026-11-09 按用户裁定改为 gate 方案，旧方案（`/internal/v1/status` 与网关专用端口）作废。下文为现行方案。

## 背景

启动器 V2 有两种调用方访问游戏服务端：

- **启动器网关**（Gloria-GK-406/DNF-JP-86-Launcher）：轮询服务端状态、比对 PVF，转发联网版启动器的注册与登录；
- **单机启动器**：不经网关，直接调用服务端注册、登录。

两者使用同一组服务端接口，统一放在 `/api/gate/v1/` 下，凭同一个 token 访问，不设网关专用端口。旧版启动器不再兼容，`/api/launcher/v1/*` 删除。关联 #291（CDN 热更新占位）。

## 接口约定

三个端点只挂在 LauncherAuth 监听面（`LauncherAuth:ListenUrl`），从 GmWeb 端口访问返回 404。

| 端点 | 用途 |
|---|---|
| `GET /api/gate/v1/status` | 服务端状态 |
| `POST /api/gate/v1/register` | 注册；请求体、响应、错误码与原 v1 register 相同 |
| `POST /api/gate/v1/login` | 登录；请求体、响应、错误码与原 v1 login 相同 |

### 认证

- 请求头 `Authorization: Bearer <token>`，scheme 不区分大小写；token 原样比较（先 SHA-256，再固定时间比较）；HTTP 服务器会去掉头值首尾的空白。
- 方法不匹配一律 405 并带 `Allow` 头，不认证、不计数，与 token 配置和监听端口无关；GmWeb 端口上用正确方法访问 gate 路径返回 404。
- 服务端未配置 token：三个端点一律 404 `not_found`，不读请求体、不计数；启用 LauncherAuth 时启动日志有 Warning。
- token 缺失、错误或用了其他认证方式：401 `unauthorized`，带 `WWW-Authenticate: Bearer`。
- 两种 401 以 `code` 区分：`unauthorized` 是 token 错误，`invalid_credentials` 是账号或密码错误。

### 限流

- 只计 token 失败，按 TCP 对端地址计数，不看 `X-Forwarded-For`；账号或密码错误不计入。
- 同一来源在窗口内失败达到上限后，窗口剩余时间内的 token 失败返回 429 `too_many_requests`，窗口过后恢复 401。
- 有效 token 始终放行，不受限流影响。
- 内存上限 4096 个来源，满时淘汰最早开始的窗口，不因容量拒绝请求。

### status

有效请求得到 200 JSON（camelCase）：

| 字段 | 类型 | 取值 |
|---|---|---|
| `version` | string | 与 GM `server-info` 同源 |
| `state` | string | 固定 `running` |
| `pvfSha256` | string | 64 位十六进制，与 `server-info` 同源 |
| `startedAt` | string | Host 启动时间，UTC，ISO 8601 |
| `launch` | string | `LauncherAuth:Launch`，默认 `a21` |
| `channel` | `{host, port}` | `LauncherAuth:PublicChannel`，与 login 响应同一份快照 |
| `gamePorts` | int[] | 与 `server-info` 同一读取规则 |
| `login` | string | 固定 `/api/gate/v1` |
| `admin` | string | `LauncherAuth:AdminUrl`；为空且 GmWeb 启用时为 `GmWeb:ListenUrl` 去掉末尾 `/` 后加 `/gm/`；仍为空则省略 |
| `registration` | bool | 固定 `true` |

不输出 `online`。

**503 `service_unavailable`**：HTTP 未就绪、游戏服务未就绪、PVF 摘要取不到，任一成立。

### 调用方如何解读 status 结果

| 结果 | 含义 | 网关、单机启动器应如何提示 |
|---|---|---|
| 200 | 正常 | — |
| 401 `unauthorized` | token 错误 | token 错误 |
| 429 `too_many_requests` | token 错误次数过多，正被限流 | 按 token 错误处理 |
| 404 | 未配置 gate token，或路径、端口不对 | — |
| 503 `service_unavailable` | 服务端未就绪 | 暂不可用 |
| 连接失败或超时 | — | — |

401 与 429 都只表示 token 失败：轮换后重新绑定之前，旧 token 的轮询先得到 401，同一来源达到失败上限后得到 429，两者给同一种提示。

### 端口暴露

网关和单机启动器都直连 LauncherAuth 监听端口。只用网关时，可以只对网关开放；有单机启动器直连时，按单机启动器所在的网络开放。

### 传输与客户端 IP

- 删除 `CredentialTransportGateMiddleware`：带有效 token 的 register/login 经 HTTP 访问，不论来源是否 loopback，都不再返回 400 `secure_transport_required`。
- 跨公网部署必须由运维在监听端口配置 HTTPS，否则口令和 token 以明文传输。网关与单机启动器持有同一个 token。
- 只对有效请求采信 `X-Forwarded-For`（取最后一项）作为客户端 IP，目前只写入 register/login 日志；无效请求中的该头不写日志、不参与限流。

## 配置

| 键 | 默认值 | 说明 |
|---|---|---|
| `LauncherAuth:GateToken` | 未配置 | 环境变量 `LauncherAuth__GateToken` |
| `LauncherAuth:GateAuthFailureLimit` | 10 | 窗口内 token 失败上限 |
| `LauncherAuth:GateAuthFailureWindowSeconds` | 900 | 窗口长度（秒） |
| `LauncherAuth:Launch` | `a21` | status 的 `launch` |
| `LauncherAuth:AdminUrl` | 空 | status 的 `admin` |

- token 来源与优先级：按现有配置管线读取，环境变量覆盖 `appsettings*.json`。命令行与 `experience.json` 排在环境变量之后，token 只放在 `appsettings*.json` 或环境变量里；仓库内的 `appsettings*.json` 不含 token。
- token 至少 32 个字符，只允许可打印 ASCII 且不含空白；不合法时 Host 启动失败，错误信息指出键名和违反的规则，不含 token 值。启动时读取一次，修改后需重启。
- 生成：PowerShell `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))`。
- token 等同凭据。轮换：改服务端配置 → 重启 → 网关重新绑定 → 更新单机启动器的 `Launcher.ini`。

## 实现位置（分支 `feature/304-gate-api`）

- `Dfo.Server.HttpApi`
  - `GateOptions`：读取上表配置并校验，token 只保留 SHA-256 摘要，唯一一处 token 比较。
  - `GateAuthenticationMiddleware`：位于 `HttpListenerBoundaryMiddleware` 之后，只处理带 `GateEndpointMetadata` 的端点；认证通过后放入 `GateClientAddress`。
  - `GateAuthFailureLimiter`：按来源 IP 的固定窗口计数，与 `GmLoginLimiter` 独立。
  - `GateEndpoints`、`GateRoutes`：status 端点（`OutsideGameplay`）；register/login 沿用原处理函数（`EnqueuesItself`），并记录客户端 IP。
  - `ServerRuntimeInfo`：`version`、`gamePorts` 的读取，status 与 GM `server-info` 共用。
  - `HostStartTime`：Host 启动时记录，供 `startedAt`。
  - `GateAdminAddress`：GmWeb 启用时由 `GmWebModule` 注册，供 `admin` 推导。
  - 删除：v1 三个端点、`BootstrapResponse`、`CredentialTransportGateMiddleware`、`CredentialEndpointMetadata`。
- `Dfo.Server.GmWeb`：`GmServerInfoEndpoints` 改用 `ServerRuntimeInfo`；`GmWebModule` 注册 `GateAdminAddress`。
- 测试：`GateOptionsTests`、`GateAuthenticationTests`、`GateEndpointTests`、`HttpApiPipelineTests`（HttpApi.Tests），`GateHttpHostTests`、`LauncherHttpHostStartupTests`（Host.Tests，含子进程验证 token 来源优先级）；测试与工具中的 token 都在运行时随机生成。
- 调用方迁移：`Server/tests` 全部测试支撑，`Tool/GameplayLoad`、`Tool/WireSmoke`。
- 文档：`Document/GateApi.md`（新增），并更新 `Architecture.md`、`host-component-composition.md`、`server-ci-release.md`、`E2E-协议覆盖对照-20261027.md`、`README.md`、`AGENTS.md`。
- 发布：`Tool/Release/release.py` 把 `GateApi.md` 打进发布包。

## 实现后的 HTTP 接口分布

| 监听面 | 调用方 | 接口 | 认证 |
|---|---|---|---|
| GmWeb（`GmWeb:ListenUrl`） | GM 页面 | `/api/gm/v1/*`、`/gm/*` | GM 会话 Cookie + CSRF + 权限，不变 |
| LauncherAuth（`LauncherAuth:ListenUrl`） | 网关、单机启动器 | `/api/gate/v1/*` | gate token |
| Channel/Game（TCP） | 游戏客户端 | 游戏协议 | 票据，不变 |

status 与 GM `server-info` 共享部分字段的读取代码，但仍是两个面向不同调用方的接口，不合并。

## v1 删除

`/api/launcher/v1/bootstrap`、`/register`、`/login` 删除，访问返回 404；生产代码不保留旧路径常量或兼容分支，不新增免认证的就绪探针。一键启动包与旧版启动器不再能登录，需改用单机启动器并配置 token。

## 单机启动器直连

单机启动器在 `Launcher.ini` 中配置服务端地址（LauncherAuth 监听面）和 token，直接调用 status、register、login，与网关使用同一组端点和同一个 token。

## 用户测试顺序

1. 按服务端流程，用当前主干数据库准备测试服务，并配置 `LauncherAuth__GateToken`。
2. 网关后台绑定服务端：先填错误的 token，应提示 token 错误；再填正确的 token，状态应为"健康"，PVF 一致。
3. 联网版启动器经网关注册新账号、登录、启动游戏，应进入选人界面。退出后重新登录。
4. 单机启动器在 `Launcher.ini` 中配置地址和 token，用已有账号登录并进入游戏。
5. 把单机启动器的 token 改错，应提示 token 错误，而不是账号或密码错误。
6. 回归：GM 后台登录，并查看服务端信息页。

## 不在本 issue 范围

- 注册开关（`registration` 固定为 `true`）。
- 在线人数（status 不输出 `online`）。
- 联调实机测试与 PR（联调时进行）。
- 启动器仓的改动，包括其接口约定同步 429 与 gate 路径。
- 服务端到网关的反向调用；维护状态是网关自己的开关，服务端不感知。

---
_Generated by Claude Code_

