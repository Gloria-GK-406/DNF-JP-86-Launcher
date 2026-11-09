# 交付对抗挑战集：spec-001 服务端 gate API 与退役旧登录接口（change-adversarial）

- **目标**：服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，`git diff a60a0a400..70b6bf33b`（5 个提交，46 个文件）。挑战时工作区干净，HEAD = `70b6bf33b8c0b0e2965187f4f0a7e67c64f30bb1`。
- **治理依据**：同目录 `TaskContract.md`（revision 2）、`spec.md`（含 A-1）、`plan.md`。
- **消费方**：启动器仓 `E:\Project\DNF\DNF-JP-86-Launcher`（分支 `task/gate-api-and-standalone-launcher`）的 `Launcher/Dfo.Launcher.Gateway/Servers/GameServerClient.cs`、`Launcher/Dfo.Launcher.Contracts/GameServer/`、`Document/GameServer-Interface.md`。
- **攻击范围**：
  - 安全：token 泄露（日志、异常、命令行、测试产物）、时序、限流绕过与误伤、XFF、中间件顺序、删除传输拦截后的明文路径、405/404；
  - 正确性：status 字段与 `GameServerStatusValidator` 的兼容、503 分支、`startedAt`、`admin`；
  - 回归：GM web、只开 HTTP 或只开 GmWeb、发布包；
  - 测试能否区分对错实现；
  - 文档与代码是否一致；
  - 交付能否让 spec-002 的同步明确可行。
- **挑战者**：独立生成，未参与 Spec、Plan 或实现。只读代码，未修改任何仓库文件。
- **已运行的探针**：
  - `dotnet test Server/tests/Dfo.Server.HttpApi.Tests`：146 个全部通过。
  - 黑盒探针：脚本在会话 scratchpad 的 `probe/probe.py`。它在空闲端口上用临时库拉起本分支构建的 `Dfo.Server.Host.dll`（LauncherAuth 开、GmWeb 开、Networking 关），用原始 socket 发请求，结束时只结束自己启动的进程。结果在各条的 Evidence 中引用。

**已核对、未发现问题（不列为挑战）**：
- token 比较是 SHA-256 加 `FixedTimeEquals`，代码中只有一处。
- 配置错误的异常消息只含键名。
- 拒绝日志不含 `Authorization` 头和 XFF。
- 两个工具只经子进程环境传 token；evidence 中的 token 形状搜索为 0。
- 中间件顺序为 `UseRouting → 边界 → gate`。`Gate_paths_on_the_gm_listener_are_not_found_and_not_counted` 能抓住两者调换。
- 有效 token 先于限流判断，`TheValidTokenReachesEveryGateEndpointFromAThrottledSource` 能抓住顺序反置。
- 限流键只用连接地址，`CredentialLogsNameTheForwardedClientOfAValidRequestOnly` 能抓住误用 XFF。
- status 字段集合与 `GameServerStatusValidator` 的必填规则逐条吻合：
  - `channel` 两端都是 `{host, port}` 记录；
  - `startedAt` 输出带 `+00:00` 偏移，能被 `DateTimeOffset` 解析；
  - `online` 不输出。
- `server-info` 改用 `ServerRuntimeInfo` 后：
  - `channelPort` 与 `gamePorts` 的读取口径不变；
  - `[10011]` 默认值有回归用例。
- 只开 GmWeb 的 Host 能构造认证中间件，`LauncherHttpHostStartupTests` 的组合用例覆盖了这一点。
- 历史目录以外已没有旧路径；`SealedTreasure-Deployment-20261019.md` 属于部署记录，在排除范围内。

---

## CH-1: status 的 429、503、404 对网关没有约定含义；按文档里的轮换步骤，网关会在约 100 秒后把"token 错误"报成"不是合法的服务端"

- Risk: high-risk
- Failure and impact:
  - 服务端对 status 新增了三种非 200 结果：
    - 429：错误 token，且来源已被限流；
    - 503：未就绪，或 PVF 摘要取不到；
    - 404：没有配置 token。
  - 网关现有的分类只认 401 为"token 错误"，其余非 200 一律算"不是合法的服务端"，轮询时判为"无效"（`GameServerClient.GetStatusAsync`，以及接口约定 §3.3、§3.4）。
  - GateApi.md 对这三种结果只描述了服务端在什么时候返回，没有告诉调用方怎么解读。spec-002 能拿到的唯一同步依据就是 GateApi.md，所以它很可能只改路径，沿用现有分类。
  - 确定会发生的场景：
    - 按 GateApi.md 第 63 行的轮换步骤（改配置 → 重启 → 网关重新绑定），重新绑定之前，网关会每 10 秒用旧 token 轮询一次。
    - 第 1～10 次得到 401，网关显示 token 错误。
    - 约 100 秒后，同一来源达到上限（默认 10 次 / 900 秒），之后的轮询得到 429，网关改为显示"不是合法的服务端（http 429）"。
    - 窗口内剩下约 800 秒都是这个显示。每个新窗口重复一遍：先 10 次 401，再变回 429。
    - 运营在后台看到的大部分时间都是误导性的诊断。
  - 另外两个误判：
    - 每次服务端重启、加载 PVF 期间，status 返回 503。这时绑定被拒，提示"不是合法的服务端"，轮询判为"无效"，而不是"未就绪"。
    - 忘记配置 token 时返回 404，网关同样提示"不是合法的服务端"，不会指向"token 未配置"。
  - Appendix U 的联调顺序不覆盖轮换和重启窗口，所以联调测不出这个问题，会直接带到生产。
  - 另有一处约定歧义，spec-002 需要服务端给出口径：
    - 接口约定 §2 写着"服务端地址必须只对网关可达"，并把它当作安全前提。
    - 但 gate 的 LauncherAuth 监听面现在同时服务单机启动器。
    - GateApi.md 没有说这个端口应该怎样暴露，同步时两份文档会互相矛盾。
- Evidence:
  - `DNF-JP-86-Launcher/Launcher/Dfo.Launcher.Gateway/Servers/GameServerClient.cs:48-57`：只有 401 映射为 `TokenRejected`，其余非 200 都是 `NotAServer`。
  - `DNF-JP-86-Launcher/Document/GameServer-Interface.md:76`、`:95`：其他状态码判为"不是合法的服务端 / 无效"。同一文件 `:20`：只对网关可达。
  - `DNF-JP-86-Server-gate/Document/GateApi.md`：
    - `:35`：429 的来历；
    - `:63`：轮换步骤；
    - `:92`：503 的条件；
    - 都没有面向调用方的分类说明。
  - `Server/src/Dfo.Server.HttpApi/GateAuthFailureLimiter.cs`：固定窗口，第 11 次失败起返回 429，过期后重新计数。
- Minimum correction:
  - 在 GateApi.md 加一张面向调用方的 status 结果分类表：
    - 401 和 429 都只表示 token 失败；
    - 503 表示服务端在、但暂时未就绪；
    - 404 表示 token 未配置，或者地址或端口不对；
  - 写明 LauncherAuth 端口的暴露口径：只对网关可达，还是允许单机启动器经 HTTPS 访问。
  - 让 spec-002 以这张表为同步输入。是否在网关增加"未就绪"状态由 spec-002 决定，服务端代码不用改。

## CH-2: 删除传输拦截后，非 loopback 的明文 HTTP 会被静默接受，但 HTTPS 的做法没有落到可执行的说明

- Risk: low-risk
- Failure and impact:
  - 旧版里，非 HTTPS、非 loopback 的凭据请求会被 400 拒绝，这是"误部署也不会明文收口令"的兜底。RQ-005 有意删掉了它，这是已裁定的取舍，本条不挑战这个决定。
  - 但现在，运维只要把 `LauncherAuth:ListenUrl` 改成 `http://0.0.0.0:…`，口令和 token 就会在网络上明文传输。服务端不会有任何提示：启动时不记 Warning，也没有其他信号。
  - GateApi.md 第 100 行只写了"由运维在监听端口上配置 HTTPS"，没有说明怎么配，例如 Kestrel 的 `Kestrel:Certificates:Default`，或者反向代理。
  - 单机启动器的规则是"http 仅限 loopback"，所以远程使用单机启动器的运维一定要配 HTTPS，而现有文档对此帮助很小。
  - 如果运维改用反向代理来终止 TLS，还会出现两个副作用，GateApi.md 只提了第一个：
    - 限流按代理地址合并计数；
    - XFF 的"最后一跳"变成网关或代理的地址，日志里的客户端 IP 就不再是玩家的 IP。
  - 可以等待的理由：默认监听本机 `127.0.0.1:8080`，部署时才会改，而且风险已经写进文档。
- Evidence:
  - `Server/src/Dfo.Server.Host/appsettings.json:71`：默认监听 `127.0.0.1:8080`。
  - `Server/src/Dfo.Server.HttpApi/HttpApiOptions.cs`：接受任意 http/https 地址，不告警。
  - `Document/GateApi.md:100`、`:70`。
  - `GateClientAddress.Resolve` 取最后一跳。
  - 根契约 Assumptions：单机启动器"https 接受任意地址，http 仅限 loopback"。
- Minimum correction:
  - 启用 LauncherAuth、`ListenUrl` 为 http、而且主机不是 loopback 时，启动时记一条 Warning。
  - GateApi.md 的 HTTPS 一节给出证书配置入口（Kestrel 标准证书配置键），并写明反向代理对限流和 XFF 的影响。

## CH-3: 实际的 Kestrel 会裁掉 `Authorization` 值末尾的空白，"token 原样比较、不去空白"与生产行为不符，对应的单元测试也测不到

- Risk: low-risk
- Failure and impact:
  - Spec 的定义、GateApi.md 第 28 行和中间件注释都说 token 部分"原样"比较，不 trim。
  - `EveryOtherAuthorizationIsATokenFailure(TrailingSpace)` 断言 `Bearer <token> ` 返回 401。但这个用例用的是 `DefaultHttpContext`，绕过了 Kestrel 的头解析。
  - 在真实 Host 上，Kestrel 按 RFC 去掉了字段值首尾的空白（OWS），同样的请求会通过认证。
  - 后果：
    - 文档向 spec-002 和 spec-003 承诺了一个服务端实际上并不执行的规则；
    - 测试给出的是错误的信心。这类测试换成"按原样比较"或"会 trim"的实现，都一样能通过，因为生产路径根本没有被测到。
  - 安全上无害：放宽的只是末尾空白，不影响比较强度。但它属于约定的歧义。比如单机启动器从 `Launcher.ini` 读 token 时要不要 trim，答案取决于读的是哪一份说明。
- Evidence:
  - 黑盒探针（本分支 Host，LauncherAuth 开）对 `POST /api/gate/v1/register`、请求体 `{}` 发送：
    - `Bearer <token>`：400 `invalid_request`，token 已通过；
    - `Bearer <token>   `（末尾空格）：400 `invalid_request`，token 已通过；
    - `Bearer <token>\t`（末尾制表符）：400 `invalid_request`，token 已通过。
  - `Server/tests/Dfo.Server.HttpApi.Tests/GateAuthenticationTests.cs:80`：TrailingSpace 用例，经 `GateHarness.SendAsync` 构造 `DefaultHttpContext`。
  - `Server/src/Dfo.Server.HttpApi/GateAuthenticationMiddleware.cs:78-85`。
- Minimum correction:
  - 文档与 Spec 定义改成"首尾空白由 HTTP 层去掉，token 内部不变换"。
  - 把 TrailingSpace 用例改成真实 Kestrel 上的正例，或者删掉；不要保留一个与生产行为相反的断言。

## CH-4: 方法不匹配返回 405，与文档"GmWeb 端口 404""未配置 token 时 404"不一致，并会在 GM 端口暴露 gate 路由的存在

- Risk: low-risk
- Failure and impact:
  - Plan 有意让 405 端点绕开认证，测试也固定了这一点（`MethodMismatchIsMethodNotAllowedWithoutAuthenticationOrCounting`）。但这个测试只覆盖了 LauncherAuth 端口、已配置 token 的情形。
  - 黑盒探针显示，以下两种情况也返回 405 并带 `Allow` 头，而不是 404：
    - 在 **GmWeb 端口**上 `GET /api/gate/v1/login`；
    - **未配置 token** 时 `GET /api/gate/v1/login`。
  - 原因是 405 端点不带 `HttpListenerScope`，监听面边界中间件把它放过了。
  - GateApi.md 第 7 行写"从 GmWeb 端口访问返回 404"，第 32 行写"三个端点都返回 404"，都与此不符。RQ-002 想达到的"未配置即不存在"在方法维度上不成立。
  - 信息泄露很轻，只暴露了路由的存在，没有其他危害。所以本条只要求文档与行为一致，可以等。
- Evidence:
  - 探针输出：
    - 已配置 token 时：`GET login no token: 405`、`GET login on gm port: 405`、`status on gm port: 404`；
    - 未配置 token 时：`GET login no token: 405`、`GET login on gm port: 405`、`no token status: 404 not_found`。
  - `Server/src/Dfo.Server.HttpApi/IHttpApiFeature.cs`（`HttpListenerBoundaryMiddleware`，只看端点上的 `HttpListenerScope`）。
- Minimum correction：GateApi.md 写明"方法不匹配一律 405，不认证、不计数，与端口和 token 配置无关"。如果要严格做到"不存在"，可以另立工作，本交付不必改代码。

## CH-5: 发布与运行环境的两处防护缺口：gate 配置不论 LauncherAuth 是否启用都会校验；发布包检查不拦 gate token

- Risk: low-risk
- Failure and impact:
  - **第一处：配置不论是否启用都校验。**
    - `HttpApiModule` 无条件执行 `GateOptions.FromConfiguration`。原因是为了让只开 GmWeb 的 Host 能构造中间件。
    - 后果是 LauncherAuth 关闭时，`LauncherAuth:GateToken` 过短或含非法字符、`AdminUrl` 或限流值非法，也会让只开 GmWeb 的 Host 启动失败。
    - GateApi.md 只说"值不合法时 Host 启动失败"，没有说 LauncherAuth 关闭时同样会失败。
    - `release.py` 的 `smoke()` 隔离了 Networking、LauncherAuth、GmWeb 的开关和地址，但没有隔离 `LauncherAuth__GateToken`。构建机上如果留着一个不合法的同名环境变量，发布冒烟就会失败，而且失败信息指向的是一个"已关闭"组件的键，难以定位。
  - **第二处：发布包检查不拦 gate token。**
    - `release.py` 的发布包检查会拒绝 `appsettings.json` 中的 GM bootstrap 口令，但不检查 `launcherauth:gatetoken`。
    - GateApi.md 指导运维"token 放在部署机的 `appsettings*.json`"。开发者在本地 worktree 的 `Server/src/Dfo.Server.Host/appsettings.json` 里试填 token 后，如果在这个 worktree 上本地打包，token 就会随包发出，没有任何拦截。
    - AC-001 的仓库搜索只是一次性检查，不是持续的防护。
- Evidence:
  - `Server/src/Dfo.Server.HttpApi/HttpApiModule.cs:20-25`。
  - `Tool/Release/release.py`：
    - 第 163-167 行：只拦 GM bootstrap 口令；
    - 第 180-195 行：`fixed` 与 `isolated_keys` 不含 GateToken。
  - `Document/GateApi.md`："限流、`AdminUrl` 的值不合法时 Host 启动失败"。
- Minimum correction:
  - 发布包检查拒绝非空的 `launcherauth:gatetoken`；
  - 冒烟环境显式清除 GateToken 的各种别名；
  - GateApi.md 补一句：LauncherAuth 关闭时 gate 配置仍会校验。

## CH-6: AC-001 的子进程用例把 token 写进 Host 构建输出目录，偏离 RQ-012 的"不写入任何文件"，异常中断时文件会残留

- Risk: low-risk
- Failure and impact:
  - RQ-012 要求运行时生成的 token"通过配置或环境变量交给 Host，不写入任何文件"。Plan 原定的做法是"在独立临时目录放 `appsettings.<env>.json`"。
  - 实现改成了写入 `Dfo.Server.Host.Tests` 输出目录中 Host 程序集旁边的 `appsettings.GateTokenTest<guid>.json`，用 `Dispose` 删除。
  - 理由已写在注释里：`ServerConfiguration` 使用 `AppContext.BaseDirectory`。
  - 问题：
    - 测试进程被终止时（超时、调试器停止、CI 取消），这些文件会残留在共享的构建输出目录里，而且会随测试次数累积。
    - token 是一次性的随机值，又只在环境名完全匹配时才生效，所以实际危害很小。
    - 但这是对 Spec 硬性措辞的偏离，需要记入修正案或 Result。目前 Plan 和 Spec 都还写着临时目录或"不写入文件"。
  - 相关的轻微问题：
    - `SetOrRemove` 只处理 `LauncherAuth__GateToken` 这一种写法。父进程里如果存在 `LauncherAuth:GateToken` 这种别名的环境变量，它仍会漏进子进程，让"只用文件中的 token"那个用例误判。
    - `release.py` 对别名做了归一化，测试 harness 没有。
- Evidence:
  - `Server/tests/Dfo.Server.Host.Tests/LauncherHttpHostStartupTests.cs:428-429`（写文件）。
  - 同文件 `SetOrRemove`。
  - `plan.md` 中"AC-001 的新测试"一行。
- Minimum correction:
  - 在 Spec 或 TASK-03 Result 中记录这处偏离及理由；
  - 子进程环境清除 GateToken 的别名；
  - 可选：启动时清理前次残留的 `appsettings.GateTokenTest*.json`。
