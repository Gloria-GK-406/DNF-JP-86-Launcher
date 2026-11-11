# TASK-01 — gate 认证基础设施（只新增，旧行为不变）

## Task Unit Contract

- Revision: 1
- Outcome and references：交付 token 选项与校验、限流器、认证中间件、客户端 IP 特性及其单元测试。此时还没有端点挂 gate 元数据，所以 v1 和 GM 的行为与基线完全一致。对应 Plan TASK-01 行；覆盖 Spec RQ-001（读取与校验）、RQ-003、RQ-004、RQ-006（机制部分）。端到端的 AC 由 TASK-02、TASK-03 完成。
- Owned boundary：
  - `Server/src/Dfo.Server.HttpApi/` 下的新增文件；
  - `HttpApiModule.cs`、`HttpApiApplicationExtensions.cs` 中注册与管线的改动；
  - `Server/tests/Dfo.Server.HttpApi.Tests/` 下的新增测试文件。

  不改 `CredentialTransportGateMiddleware` 的行为，也不改任何 v1 端点。
- Required checks：
  - `dotnet build Server/86JP.Server.slnx`，零警告；
  - `dotnet test Server/tests/Dfo.Server.HttpApi.Tests`；
  - `dotnet test Server/tests/Dfo.Server.Host.Tests`，确认只开 GmWeb、只开 LauncherAuth 两种组合都能启动；
  - 全量 `dotnet test Server/86JP.Server.slnx`。
- Dependencies：无。
- Result review：required。理由：TASK-02、TASK-03 都直接建立在这里的中间件、选项与限流语义之上，而它们是访问控制的核心。时序泄露、计数口径错误、token 进入日志这类问题，单元测试未必能全部暴露。

## Detailed Plan

工作目录：`E:\Project\DNF\DNF-JP-86-Server-gate`。命名空间沿用 `Dfo.Server.HttpApi`，新类型默认 `internal`，测试经 `InternalsVisibleTo` 访问。

1. **`GateOptions`**（新文件 `GateOptions.cs`）
   - 提供 `static GateOptions FromConfiguration(IConfiguration)`。
   - token 处理：
     - 先 trim。为空或缺失时，`TokenConfigured = false`。
     - 非空时，长度必须不少于 32，且每个字符都在 0x21–0x7E 范围内。否则抛 `InvalidOperationException("Launcher HTTP configuration 'LauncherAuth:GateToken' is invalid: …")`，原因只说"too short"或"contains unsupported characters"，不带值。
     - 通过后保存 `byte[] TokenSha256`（对 UTF-8 字节做 SHA-256），不保存原文。
   - 限流参数：
     - `GateAuthFailureLimit` 为正整数，默认 10；
     - `GateAuthFailureWindowSeconds` 为正整数，默认 900；
     - 非法值启动失败，消息中写明键名。
   - `Launch`：trim 后为空时取 `"a21"`。
   - `AdminUrl`：trim 后为空则为 null。非空时必须是绝对的 http(s) URI，否则启动失败。
   - 用 `sealed class`，而不是 record，以免自动生成的 `ToString` 打印出摘要；同时重写 `ToString()`，不输出敏感字段。
   - token 比较方法 `bool Matches(ReadOnlySpan<char> presented)`：对传入值计算 SHA-256，再用 `CryptographicOperations.FixedTimeEquals` 比较。未配置时返回 false。

2. **`GateAuthFailureLimiter`**（新文件）
   - 构造函数参数：`TimeProvider`、`GateOptions`。
   - `void RecordFailure(IPAddress? source)`：
     - 键为 `source?.ToString() ?? "unknown"`；IPv4 映射的 IPv6 地址先转成 IPv4。
     - 窗口已过期时重置为新窗口。
   - `bool IsLimited(IPAddress? source)`：失败次数达到上限，且仍在窗口内时返回 true。
   - 容量 `internal const int Capacity = 4096`。新键插入时如果已满，先清理过期条目；仍然满，就淘汰开始时间最早的条目。
   - 全部操作在一把 `lock` 下完成。

3. **`GateEndpointMetadata`**：internal sealed，单例 `Instance`，与原 `CredentialEndpointMetadata` 同形。

4. **`GateClientAddress`**：`internal sealed record GateClientAddress(IPAddress Address)`，放在 `HttpContext.Features` 中。解析规则：
   - 取 `X-Forwarded-For` 头中最后一个逗号分隔项，trim 后用 `IPAddress.TryParse` 解析；
   - 头缺失、为空或无法解析时，回落为连接地址；
   - 连接地址也为 null 时，用 `IPAddress.None`。

5. **`GateAuthenticationMiddleware`**（新文件）
   - 端点元数据中没有 `GateEndpointMetadata` 时，直接调用 `next`。
   - 未配置 token：写 404，JSON 为 `{code:"not_found", message:"…"}`，使用 `ApiResponses.WriteErrorAsync`。
   - 读取 `Authorization` 头，要求恰好一个值，格式为 `<scheme> <token>`：
     - scheme 按 `OrdinalIgnoreCase` 等于 `Bearer`；
     - 中间允许一个或多个空格；
     - token 部分原样取出，不 trim 尾部。
   - `options.Matches(token)` 为真：设置 `GateClientAddress` 特性后调用 `next`。
   - 否则按顺序执行：
     1. 记下 `var limited = limiter.IsLimited(remoteIp)`；
     2. 调用 `limiter.RecordFailure(remoteIp)`；
     3. `limited` 为真时写 429 `too_many_requests`，否则写 401 `unauthorized`，并设置 `WWW-Authenticate: Bearer`。
   - 这样第 1～10 次失败返回 401，第 11 次起返回 429，与 Spec AC-004 一致。测试按这个次序断言。
   - 日志：只记录 401 或 429 与来源 IP，不记录头内容。
   - 中文消息：
     - 401 为"网关授权无效。"
     - 429 为"授权失败次数过多，请稍后重试。"
     - 404 为"接口不存在。"

6. **注册与管线**
   - `HttpApiModule.ConfigureServices` 在 `if (!options.Enabled) return;` **之前**无条件执行：
     - `TryAddSingleton(TimeProvider.System)`；
     - `TryAddSingleton(GateOptions.FromConfiguration(configuration))`；
     - `TryAddSingleton<GateAuthFailureLimiter>()`。
   - `UseHttpApiMiddleware` 在 `HttpListenerBoundaryMiddleware` 之后加入 `GateAuthenticationMiddleware`。本单元保留原 `CredentialTransportGateMiddleware`，放在它之后，TASK-03 删除。

7. **测试**（新文件 `GateAuthenticationTests.cs`，以及必要的 `GateOptionsTests.cs`）
   - 用最小 `WebApplication` 或 `ApplicationBuilder` 挂一个带 `GateEndpointMetadata` 的测试端点（仅存在于测试中），配合可控时钟。如果仓库中央包管理里已有 `Microsoft.Extensions.TimeProvider.Testing` 就直接用，没有则写一个最小的手动 `TimeProvider` 子类。不为此新增包。
   - 选项校验：
     - 未配置、仅空白、31 个字符、含空格、含非 ASCII，都按规则处理；
     - 首尾空白会被去掉；
     - 异常消息含 `LauncherAuth:GateToken`，不含 token 值；
     - 非法限流值时启动失败；
     - `ToString()` 不含摘要。
   - 认证：
     - 以下情况都返回 401，并带 `WWW-Authenticate`：缺少头、`Basic` scheme、token 长度不同、长度相同但内容不同、空 token、多个 Authorization 值；
     - `bearer` 小写加正确 token 返回 200；
     - 未配置时返回 404，且不调用端点；
     - 不带元数据的端点不受影响。
   - 限流：
     - 同一来源连续 10 次失败后，第 11 次返回 429；
     - 此时带正确 token 仍返回 200；
     - 推进时钟越过窗口后，失败重新返回 401；
     - 另一来源不受影响；
     - 达到容量上限后插入新来源，被淘汰的是开始时间最早的条目，请求不会被拒绝；
     - 配置项能改变上限和窗口长度；
     - 来源为 null 时归入 `unknown`。
   - 客户端 IP：
     - 有效请求带 `X-Forwarded-For: 203.0.113.9, 198.51.100.7` 时，特性值为 `198.51.100.7`；
     - 头无法解析时，回落为连接地址；
     - 无效请求不设置特性。
   - 泄露：
     - 用捕获型 `ILoggerProvider` 运行上述失败用例，断言所有日志文本都不含正确 token，也不含请求所带的 token；
     - 401、429 响应体中也不含这两个值。

8. **检查**：按 Required checks 执行。保存全量测试输出的摘要，写在 Result 的 Checks 中，包括命令、通过数、失败数和跳过数。

## Result

- **Outcome**：done（执行第 1 轮；改动在服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，基线 `a60a0a400`，未提交）。
- **Changed**：
  - 新增 `Server/src/Dfo.Server.HttpApi/GateOptions.cs`：`FromConfiguration` 读取并校验 `LauncherAuth:GateToken`（trim；空即未配置；少于 32 字符报 "too short"，含 0x21–0x7E 以外字符报 "contains unsupported characters"，消息只含键名）、`GateAuthFailureLimit`（默认 10）、`GateAuthFailureWindowSeconds`（默认 900）、`Launch`（默认 `a21`）、`AdminUrl`（空为 null，非空须为绝对 http(s) URL）。token 只以 SHA-256 摘要存在私有字段；`Matches` 对传入值做 SHA-256 后用 `CryptographicOperations.FixedTimeEquals` 比较，是代码中唯一的 token 判定；`ToString()` 重写，不含摘要。
  - 新增 `Server/src/Dfo.Server.HttpApi/GateAuthFailureLimiter.cs`：按来源 IP 的固定窗口计数，null 归 `unknown`，IPv4 映射地址归一为 IPv4；`Capacity = 4096`，新键插入时满则先清过期、仍满淘汰开始最早的窗口；全部操作在一把 lock 下。
  - 新增 `Server/src/Dfo.Server.HttpApi/GateAuthenticationMiddleware.cs`：中间件本体、`GateEndpointMetadata`、`GateClientAddress`（含 `Resolve`：取 `X-Forwarded-For` 最后一个逗号分隔项，解析失败回落连接地址，再无则 `IPAddress.None`）。处理顺序与 Detailed Plan 第 5 步一致（无元数据放行 → 未配置 404 → 先比较 token，成功设特性放行 → 失败时先 `IsLimited` 再 `RecordFailure`，429 或 401 + `WWW-Authenticate: Bearer`）。头格式不合法时以空 token 走同一比较路径。
  - `HttpApiModule.ConfigureServices`：在 `if (!options.Enabled) return;` 之前 `TryAdd` 注册 `TimeProvider.System`、`GateOptions`、`GateAuthFailureLimiter`。
  - `HttpApiApplicationExtensions.UseHttpApiMiddleware`：在 `HttpListenerBoundaryMiddleware` 之后加入 `GateAuthenticationMiddleware`，原 `CredentialTransportGateMiddleware` 保留在其后，行为未改；未改任何 v1 端点。
  - 新增测试 `Server/tests/Dfo.Server.HttpApi.Tests/GateOptionsTests.cs`、`GateAuthenticationTests.cs`、`GateTestSupport.cs`（运行时随机 token 生成器 `GateTestToken.New()`、手写 `ManualTimeProvider`、捕获型 `GateLogCapture`）。认证测试用 `WebApplication.CreateEmptyBuilder` + `UseKestrelCore()` 组一个只含测试端点的管线，经 `HttpApiModule.ConfigureServices` 注册服务，因此不读测试进程的环境变量与 appsettings。
- **Why**：
  - 429 的拒绝日志用 Debug，401 用 Warning。401 每来源每窗口最多 10 条，429 没有上限；如果都用 Warning，同一来源的洪泛会灌满默认日志。两者都只记状态码和来源 IP。Detailed Plan 没有规定日志级别。
  - 中央包管理里没有 `Microsoft.Extensions.TimeProvider.Testing`，按计划手写了最小的 `ManualTimeProvider`，没有新增包。
  - 有效 token 一律用运行时随机值（AC-015 的口径），只有故意构造的反例用字面量。Plan 的 `Server/tests/Support/GateTestToken` 不在本单元的 Owned boundary 内，所以先放在 HttpApi.Tests 内部，TASK-02/03 可以上移到 Support。
- **Checks**：
  - RED：stub 实现（方法抛 `NotImplementedException` 或直接放行）下运行 `dotnet test Server/tests/Dfo.Server.HttpApi.Tests --filter "FullyQualifiedName~Gate"`，结果失败 58、通过 0。失败原因都是行为缺失：断言不符、未抛异常、`NotImplementedException`、特性为 null。第一次运行时 harness 缺 `IServer`，补上 `UseKestrelCore()` 后再取证。"bearer 大小写"3 个用例在直通 stub 下天然会过，实现后由同文件的 401 用例共同约束。
  - GREEN：同一命令结果为通过 58、失败 0。
  - `dotnet build Server/86JP.Server.slnx`：0 警告，0 错误。最终改动后重新构建，并确认输出 DLL 比源文件新。
  - `dotnet test Server/tests/Dfo.Server.HttpApi.Tests --no-build`：通过 117，失败 0，跳过 0。
  - `dotnet test Server/tests/Dfo.Server.Host.Tests --no-build`：通过 216，失败 0，跳过 13，跳过的都是既有的真实 PVF 条件跳过。两种组合都已覆盖：只开 GmWeb 的是 `GmTestHost`（`LauncherAuth:Enabled=false`）下的全部 GM 用例；只开 LauncherAuth 的是 `ComponentLifecycleTests(http: true, game: false)`，它不带 GmWeb feature。两者都已通过。
  - 全量 `dotnet test Server/86JP.Server.slnx --no-build`，exit 0，共 9 个测试程序集。合计通过 9629、失败 0、跳过 1058，跳过都是既有的条件跳过，本单元没有新增 skip。各程序集结果：
    - Pvf：73/0/9
    - HttpApi：117/0/0
    - Infrastructure：675/0/360
    - DbMigrate：25/0/0
    - Networking：189/0/22
    - Protocol：2081/0/60
    - Persistence：457/0/0
    - Host：216/0/13
    - Application：5796/0/594

    完整输出在 `C:\Users\Gloria\AppData\Local\Temp\claude\093ab855fc578072\c781df52-7aaf-41e4-88dd-ad5e56281e0c\scratchpad\full-tests.log`。
- **Remaining**：
  - gate 端点、405 约定、`HostStartTime`、端到端 AC 都在 TASK-02、TASK-03。
  - `GateTestToken` 视需要上移到 `Server/tests/Support`。

## Result Review

```yaml
kind: rks-review
verdict: approved
```

- **轮次与对象**：Independent Quick Review 第 1 轮，审 Result 执行第 1 轮；合同 Revision 1，无 amendment。评审者未参与本 Task 的计划与实现。
- **改动标识**：服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，基线 `a60a0a400`，未提交。
  - 修改：`HttpApiModule.cs`（+5）、`HttpApiApplicationExtensions.cs`（+1）。
  - 新增：`GateOptions.cs`（blob `25d5b21`）、`GateAuthFailureLimiter.cs`（`a405f34`）、`GateAuthenticationMiddleware.cs`（`e76adcc`），以及测试 `GateOptionsTests.cs`、`GateAuthenticationTests.cs`、`GateTestSupport.cs`。
- **评审依据**：reviewing-work 的 Task Unit 与 Code 准则（局部范围）；Spec 的 Definitions、RQ-001、RQ-003、RQ-004、RQ-006；Plan TASK-01 行与容量、token 生成条目；本文件 Detailed Plan。
- **复核检查**：`dotnet test Server/tests/Dfo.Server.HttpApi.Tests --filter "FullyQualifiedName~Gate"`，通过 58、失败 0、跳过 0，与 Result 的 GREEN 一致。全量日志 `full-tests.log` 中 9 个程序集的汇总行与 Result 所列数字逐一相符。其余 Required checks 未重跑，按 Result 与日志采信。

### 核对结论

- **常量时间比较**：成立。`GateOptions.Matches` 对传入值做 SHA-256，再与启动时保存的摘要用 `CryptographicOperations.FixedTimeEquals` 比较，两边恒为 32 字节。哈希耗时只随攻击者自己提交的长度变化，与配置的 token 无关。头格式不合法时以空串走同一路径，不会因此跳过比较。全代码只有这一处 token 判定。
- **不泄露**：成立。
  - 原文不保存，只保留私有摘要字段；临时字节缓冲用后清零。
  - `sealed class` 加自定义 `ToString()`，输出中没有摘要。
  - 三类异常消息只含键名与规则。
  - 拒绝日志只含状态码与 `Connection.RemoteIpAddress`，不含 Authorization 与 `X-Forwarded-For`。
  - 401、429、404 的响应体都是固定文案。
  - 测试 `RefusalsKeepBoth…` 用 Trace 级捕获，断言日志与响应体中都没有正确 token（取 `token[..^1]`，因此同样覆盖完整 token）和请求所带 token。
- **计数口径**：成立。中间件先 `IsLimited` 再 `RecordFailure`。第 1～10 次失败时，判断前计数为 0～9，返回 401；第 11 次时计数为 10，返回 429。测试逐次断言 10 个 401 后出现 429，"先记录再判断"的错误实现（第 10 次即 429）会被抓住。
- **有效 token 始终放行**：成立。比较在查询限流器之前完成，成功即放行，不读也不写限流器。测试在被限流状态下用正确 token 得到 200。
- **未配置返回 404**：成立。在 token 比较之前直接写 404 `not_found`，不调用端点，也不计数。测试覆盖了带与不带 Authorization 两种请求。
- **`X-Forwarded-For` 只对有效请求采信**：成立。`GateClientAddress` 只在比较成功后设置；限流键与拒绝日志都只用连接地址。生产代码中没有 `UseForwardedHeaders`，连接地址不会被该头改写。测试覆盖了：无效请求不设置特性、计数记在连接地址、日志中不出现该头的 IP、头无法解析时回落为连接地址、连接地址为空时为 `IPAddress.None`。
- **窗口时序**：成立。过期判据为 `Start + window <= now`。测试在第 899 秒仍为 429、第 900 秒恢复 401，能抓住 `<` 与 `<=` 的差一错误。可配置的上限与窗口另有用例覆盖（上限 2、窗口 60 秒）。
- **容量**：成立。只有新键插入且已满时才腾位置：先清理过期条目，仍满就按 `Start` 用 `MinBy` 淘汰最早的条目，不拒绝请求。到期的已有键在原位置重置，不会增加条目数。
- **边界与旧行为**：成立。
  - 改动全部落在 Owned boundary 内。
  - `CredentialTransportGateMiddleware` 与 v1 端点未改。
  - 新中间件对没有 `GateEndpointMetadata` 的端点直接放行。目前生产端点都没有这个元数据，所以 v1 与 GM 的请求路径不变。
  - 服务注册放在 `Enabled` 判断之前。原因是 GmWeb 单开时同样走 `UseHttpApiMiddleware`，中间件依赖的服务必须已注册。Result 记载 Host 测试覆盖了两种单开组合，且已通过。
- **声明的偏离**：都合理，没有改变 Spec 语义。
  1. 429 用 Debug、401 用 Warning：两者都有记录，只是级别不同。Spec 没有规定日志级别。
  2. 手写 `ManualTimeProvider`：Plan 已预先允许。
  3. `GateTestToken` 暂放在 HttpApi.Tests：原因是 Plan 指定的 Support 位置在 Owned boundary 之外。
  4. 头格式不合法时以空 token 走同一比较路径：契合 RQ-003"被限流时仍然照常比较"和 RQ-005"只保留一处判定"。
  5. `GateEndpointMetadata`、`GateClientAddress` 与中间件放在同一个文件，测试 harness 用空 builder 隔离进程环境：都是局部实现选择。

### 发现（均不阻断）

- **R-1（低，测试强度）**：`FullLimiterEvictsTheEarliestWindowInsteadOfRefusingANewSource` 中，最早开始的条目恰好也是最先插入的条目。因此，"淘汰字典里第一个条目"这类按插入顺序淘汰的错误实现同样能通过。这种实现的实际后果是：某来源窗口到期后在原位置重置，开始时间变新，但插入位置仍在最前，于是会被误淘汰，该来源的计数提前清零。
  - 建议：补一个用例。让最先插入的键过期并重置，再填满容量；插入新来源后，断言重置过的键仍然被限流，被淘汰的是开始时间最早的另一个键。可在 TASK-02 顺手补上。
- **R-2（信息，测试命名）**：`FullLimiterPrefersDroppingExpiredWindows` 中，被清理的过期条目同时也是最早的条目，所以只按开始时间淘汰的实现也能通过。按当前语义，过期条目一定是开始最早的条目，而且过期条目本来就不会判为限流，"先清过期"与"只淘汰最早"在外部行为上几乎没有区别，差别主要在内存与性能。这不构成缺陷。
  - 建议：可以改一下用例名，避免读者误以为它约束了"先清过期"。
- **R-3（信息，并发口径）**：`IsLimited` 与 `RecordFailure` 各自加锁，两次调用之间不是原子的。同一来源的并发失败请求在边界处可能多拿到几个 401。这符合 Detailed Plan 规定的调用次序，而 RQ-004 的取舍已说明限流只用于压制噪声，所以不影响验收。
  - 建议（可选）：如果后续希望边界严格，可以合并成一个在同一把锁内"返回旧状态并记录"的方法。

无阻断发现。

## Controller Disposition

- 快审 approved（见上节 Result Review）。
- 服务端提交 `8ccb5019b`（`feature/304-gate-api`）。
- 全量测试摘要已归档到 `../evidence/task-01-tests-summary.log`。
- 快审的 R-1（容量淘汰的反例）并入 TASK-02 第 6 步。
