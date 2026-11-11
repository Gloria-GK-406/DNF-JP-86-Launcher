---
kind: rks-plan
spec:
  path: ./spec.md
mode: task-units
state: ready
---

# Implementation Plan：服务端 gate API 与退役旧登录接口

## Planning Choice

改动分五步提交，每一步都能单独构建、通过全部测试：

1. 认证基础设施；
2. gate 端点，与 v1 并存；
3. 删除 v1 并迁移测试；
4. 迁移工具并实际运行；
5. 文档、issue 与搜索证据。

第 2、3 步的结果被后续依赖，出错代价高，需要单独评审。各单元由独立 worker 依次执行，便于恢复，所以选 task-units。

## Approach and Shared Decisions

生产改动在 `Dfo.Server.HttpApi`，另有 `Dfo.Server.GmWeb` 的两处小改：贡献 admin 地址、`server-info` 改用共享实现。`Dfo.Server.Host` 不改，测试从进程外验证配置管线。不新增项目。

### 配置与服务注册

- **配置读取**
  - 新增 `GateOptions.FromConfiguration`（HttpApi），读取以下键：
    - `LauncherAuth:GateToken`
    - `LauncherAuth:GateAuthFailureLimit`
    - `LauncherAuth:GateAuthFailureWindowSeconds`
    - `LauncherAuth:Launch`
    - `LauncherAuth:AdminUrl`
  - 按 RQ-001 校验。不合法时启动失败，异常消息只包含键名。
  - token 只以 SHA-256 摘要保存在选项里，原文不进入 `ToString()`、record 打印或日志。
- **服务注册**
  - `HttpApiModule.ConfigureServices` 无论 `LauncherAuth` 是否启用，都注册以下服务：`GateOptions`、`GateAuthFailureLimiter`、`HostStartTime`。
  - 原因：只开 GmWeb 的 Host 也会经过 `UseHttpApiMiddleware` 构造认证中间件，依赖缺失会导致启动失败（CH-4）。
  - `LauncherAuth` 未启用时，没有带 `GateEndpointMetadata` 的端点，中间件直接放行。

### 认证与限流

- **认证中间件** `GateAuthenticationMiddleware`（HttpApi）
  - 位置：替换原 `CredentialTransportGateMiddleware`，排在 `HttpListenerBoundaryMiddleware` 之后。
  - 作用范围：只处理端点元数据中带 `GateEndpointMetadata` 的请求。
  - 处理顺序：
    1. 未配置 token，返回 404；
    2. 解析 `Authorization` 头，算 SHA-256，用 `FixedTimeEquals` 比较；
    3. 成功则放行；
    4. 失败时调用 `RecordFailure`，再按 `IsLimited` 决定返回 429 还是 401。
  - 认证成功后，把 `GateClientAddress` 放进 `HttpContext.Features`。
  - 方法不匹配时，路由会生成 405 端点，它不带元数据。约定：这类 405 不经过认证、不读请求体、不计数，在 RQ-002 的语义里视同"不是 gate 端点"。由测试固定这一行为。
- **限流器** `GateAuthFailureLimiter`（HttpApi，单例）
  - 依赖：注入 `TimeProvider`。
  - 计数方式：按来源 IP 的固定窗口计数。
  - 容量：上限 4096 条。满时先清理过期条目；仍然满，就淘汰开始时间最早的条目。
  - 来源 IP 为 null 时，归入同一个键 `"unknown"`。
  - 与 `GmLoginLimiter` 的关系：两者计数语义不同（见 Spec RQ-004），各自独立实现。

### status 字段来源

- **`version`、`gamePorts`**
  - 新增 `public static class ServerRuntimeInfo`（HttpApi）。
  - 实现方式：把 `GmServerInfoEndpoints` 现有的版本与 GamePorts 读取逻辑整体移入，`server-info` 改为调用它。这样读取实现的数量不变，不新增第二份。
  - **不复用** Data 层的 `ChannelListenerOptions`：它的口径不同，无效值记为 0，也没有默认值。复用会让 `server-info` 在默认配置下从 `[10011]` 变成 `[]`，违反 RQ-007 和 RQ-015。`ServerRuntimeInfo` 保持 `server-info` 现有的读取口径，即只取合法值，没有值时默认为 `[10011]`。
  - TASK-02 补一个默认配置下 `gamePorts` 的回归用例。
- **`startedAt`**
  - 新增单例 `HostStartTime`，用工厂注入 `TimeProvider`，记录构造时刻。
  - `HttpApiStartupService` 把它作为构造参数，因此 Host 启动时就会构造并记下时间，不会等到第一次 status 请求才记录（CH-5）。
- **`channel`**：取 `IPublicEndpointSource.Snapshot.ChannelBootstrap`。
- **`pvfSha256`**：调用 `IContentArchiveIdentity.Sha256Async`。返回 null、空串，或抛出异常（取消除外），都返回 503（CH-1）。
- **admin**
  - HttpApi 定义 `public sealed record GateAdminAddress(string Url)`。
  - `GmWebModule.ConfigureServices` 在 GmWeb 启用时注册 `GateAdminAddress`，值为 `ListenUrl` 加上 `gm/`，复用已解析的 `GmWebOptions`。
  - `LauncherAuth:AdminUrl` 非空时，HttpApi 以它为准。
  - status 端点通过 `IEnumerable<GateAdminAddress>` 取值。
  - 不走 `IHttpApiFeature`：`IHttpApiFeature` 是 HTTP 组件的通用装配机制，给它加 admin 概念，等于把专项业务塞进共享机制，这在审核规范里是阻断项。DI 贡献点只描述"有一个 GM 后台地址"，GmWeb 不启用时为空集合。

### 端点、路由与测试支撑

- **端点**
  - 三个 gate 端点挂在 `MapGroup("/api/gate/v1")` 上，带 `HttpListenerScope`。
  - 路径常量放在 `GateRoutes`（internal）。
  - register/login 沿用原处理函数，元数据改为 `GateEndpointMetadata` + `EnqueuesItself`，日志增加客户端 IP。
- **测试支撑**
  - 新增 `Server/tests/Support/GateTestToken.New()`：用 `RandomNumberGenerator` 生成 43 个字符的 base64url 串。
  - `ApiHarness` 等进程内 harness 注册一个 `IContentArchiveIdentity` 测试替身，返回固定的 64 位十六进制值（CH-4）。
- **工具与子进程传 token**
  - 只通过子进程的环境变量 `LauncherAuth__GateToken` 传递，不放进命令行参数（CH-6）。
  - 子进程环境显式设置这个值，覆盖从父进程继承的同名变量。

## Work and Dependencies

| 单元 | 交付 | Spec 覆盖 | 依赖 |
|---|---|---|---|
| TASK-01 | `GateOptions`、`GateAuthFailureLimiter`、`GateAuthenticationMiddleware`、`GateClientAddress`、`GateEndpointMetadata`，以及无条件的服务注册和单元测试。还没有端点挂元数据，旧行为不变。全量测试通过 | RQ-001、RQ-003、RQ-004、RQ-006（机制） | — |
| TASK-02 | 新增 gate 三端点，与 v1 并存。新增 `ServerRuntimeInfo`（GmWeb 改用）、`HostStartTime`、`GateAdminAddress`，以及 `ApiHarness` 中的 archive 替身。为 gate 端点补测试：AC-002～AC-008 与 AC-016 中不依赖删除 v1 的部分（status 字段、503、限流端到端、XFF、405）。新增 status 路由的豁免并同步附录 B。全量测试通过 | RQ-002、RQ-003、RQ-004、RQ-006～RQ-010 | TASK-01 |
| TASK-03 | 删除 v1 端点、`CredentialTransportGateMiddleware`、`CredentialEndpointMetadata`、`BootstrapResponse`，并迁移 `Server/tests` 中全部旧路径调用（清单见下）。补 AC-001（子进程）、AC-005、AC-010（v1 返回 404）、AC-015 的测试。同步附录 A、B，移除 bootstrap。全量测试通过 | RQ-001、RQ-005、RQ-009、RQ-011、RQ-012（Server 部分）、RQ-015 | TASK-02 |
| TASK-04 | 迁移 `Tool/GameplayLoad` 与 `Tool/WireSmoke`（含 README），token 经子进程环境变量传入。在本分支构建的 Host 上各实际运行一次，保存脱敏后的运行记录 | RQ-012（Tool 部分）、AC-011 | TASK-03 |
| TASK-05 | 新增文档 `Document/GateApi.md`，修改 `Architecture.md`、`host-component-composition.md`、`server-ci-release.md` 中的相关段落。按 EV-004 搜索，逐个判定历史脚本。更新 issue #304 | RQ-013、RQ-014、AC-010（搜索部分）、AC-012、AC-013 | TASK-04 |

### TASK-03 的迁移清单与 bootstrap 替代（RQ-012）

| 文件 | 改法 |
|---|---|
| `tests/Support/TestCredentials.cs` | 路径改为 gate，请求带 Bearer 头；token 由调用方的 harness 提供 |
| `tests/Dfo.Server.Host.Tests/EndToEndHostHarness.cs` | 生成 token 并写入 Host 配置。原先轮询 bootstrap，现在改为向 `POST /api/gate/v1/login` 发送 `{}` 直到返回非 503（就绪时为 400）。原因：测试环境不保证有 PVF，status 会恒为 503（Spec A-1） |
| `tests/Dfo.Server.Networking.Tests/Characterization/CharacterizationHost.cs` | 先确认该 harness 是否保证有 PVF。有 PVF 就轮询 status，否则同上，用 login `{}` |
| `tests/Dfo.Server.Host.Tests/LauncherHttpHostStartupTests.cs`、`ComponentLifecycleTests.cs` | 先逐个确认用例是否只开 HTTP。只开 HTTP 的就绪探针，改为向 `POST /api/gate/v1/register` 发送 `{}`：未就绪时返回 503，就绪时返回 400 `invalid_request`。会运行游戏服务的用例，改为 login `{}` |
| `Tool/GameplayLoad/HostProcess.cs`、`Tool/WireSmoke/capture.py`（TASK-04） | 运行时有真实 PVF，就绪探针从 bootstrap 改为轮询 status 直到返回 200 |
| `tests/Dfo.Server.Host.Tests/CredentialEntryHttpTests.cs`、`tests/Dfo.Server.Networking.Tests/Integration/LifecycleExecutorWireTests.cs` | 路径改为 gate。CMD 链标签取自 `RoutePattern.RawText`，期望值相应改成 `/api/gate/v1/...` |
| `tests/Dfo.Server.HttpApi.Tests/HttpApiPipelineTests.cs` | 路径改为 gate，请求带 token。断言 `secure_transport_required` 的用例改成正例：远端 HTTP 请求带有效 token 时成功；不带 token 时返回 401 |
| `tests/Dfo.Server.Host.Tests/GmGameplayRouteTests.cs` | 豁免集合与按路径前缀筛选的逻辑改为 gate 路径，移除 bootstrap |
| AC-001 的新测试 | 按"本进程编译的同一个 Host"的方式拉起子进程，沿用已有的进程级启动测试写法。具体做法：<br>- 在独立临时目录中放唯一的 environment 名，以及对应的 `appsettings.<env>.json`，内容为 token A；<br>- 子进程环境中设 `LauncherAuth__GateToken` 为 token B，并显式移除或覆盖继承来的同名变量；<br>- 断言 B 返回 200、A 返回 401；<br>- 另一用例不设环境变量，只用文件中的 A，断言 A 有效；<br>- token 不合法时断言子进程启动失败，stderr 含键名，不含 token 值。<br>不修改测试进程自身的环境变量。如果现有拉起方式无法指定配置目录，就在临时目录复制一份构建产物，或用 `--contentRoot` 等现有参数，具体选法写入 Result |

拆分理由：
- TASK-01、TASK-02 只做新增，v1 照常工作，便于独立验证新行为。
- TASK-03 把删除和迁移放在同一个提交里，避免提交之间测试失败。
- TASK-04 需要真实 PVF 和实际运行。
- TASK-05 是文档和外部 issue。

## Verification

- 每个单元都跑 `dotnet build Server/86JP.Server.slnx`，以及相关测试项目。
- 从 TASK-02 起，每个单元都跑全量 `dotnet test`，使用现有 harness 的隔离临时库。
- 最终验证按 Spec EV-001～EV-005 收集，放在本子目录的 `verification/`。
- TASK-04 的实际运行使用工具自带的空闲端口，不用 18080/18081，也不停止用户的 `Dfo.Server.Host` 进程。

## Next Planning Boundary

- 下一个单元是 TASK-01。
- TASK-01 提交后细化 TASK-02，因为中间件签名与选项的落位会影响端点测试的写法。
- TASK-03 到 TASK-05 依次在前一单元提交后细化。
