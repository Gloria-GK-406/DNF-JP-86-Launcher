---
kind: rks-review
verdict: approved
---

# Change Review（final-review）：spec-001 服务端 gate API 与退役旧登录接口

```yaml
kind: rks-review
verdict: approved
```

## 评审对象、范围与依据

- **目标**：服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，`a60a0a400..e7a6e5a27`，共 6 个提交：`8ccb5019b`、`07f42443f`、`2acaa00e3`、`f59643cf0`、`70b6bf33b`，以及修复提交 `e7a6e5a27`。46 个文件，+2930/−582。评审时工作区干净，HEAD 为 `e7a6e5a27`。
- **阶段**：Governed 流程 final-review，评审完整交付（代码与非代码混合）。评审者没有参与 Spec、Plan、实现、挑战生成或修复。
- **准则**：reviewing-work 的 Code 与 Deliverable 准则，并检查两者在接口上是否一致；服务端仓 `Document/ArchitectureReview.md`。
- **依据**：
  - `TaskContract.md`（revision 2）；
  - `spec.md`（含 A-1）；
  - `plan.md`；
  - `reviews/drift-review.md`（approved，aligned）；
  - `reviews/change-challenges.md`（CH-1～CH-6）；
  - `reviews/remediation-1.md`；
  - `tasks/TASK-01～05.md` 及 `evidence/`。
- **消费方参照**：启动器仓 `Document/GameServer-Interface.md`，以及 `Launcher/Dfo.Launcher.Contracts/GameServer/`（`GameServerStatus`、`GameServerStatusValidator`、`GameServerRoutes`）。
- **本评审实际做的检查**：
  - 通读 `Server/src` 的全部生产 diff、`Tool/` diff、文档 diff 与 `Document/GateApi.md` 全文；
  - 抽读主要测试：`GateAuthenticationTests`、`GateEndpointTests`、`GateHttpHostTests`、`LauncherHttpHostStartupTests` 中 AC-001 的部分，以及 `GmGameplayRouteTests` 的 diff；
  - 核对 `ServerConfiguration` 的配置源顺序与 `HttpApiHostingExtensions` 的装配；
  - 用 `gh issue view 304` 只读查看 issue 正文；
  - 自行运行的检查：

| 检查 | 结果 |
|---|---|
| `dotnet test Server/tests/Dfo.Server.HttpApi.Tests` | 146 通过，0 失败 |
| `dotnet test Server/tests/Dfo.Server.Host.Tests`，过滤 `GateHttpHostTests`、`LauncherHttpHostStartupTests`、`GmGameplayRouteTests`、`CredentialEntryHttpTests` | 39 通过，2 跳过（需要 PVF），0 失败。包含修复新增的 Kestrel 空白用例、GmWeb 端口 405/404 用例和 AC-001 子进程用例 |
| `python -m unittest discover -s Tool/Release -p "test_*.py"` | 16 个，OK |
| EV-004 范围内 `git grep "api/launcher"` | 空 |
| 仓库内 `*.json` 中 `gatetoken` | 无 |

## 1. CH-1～CH-6 的严重度与修复判定

| 挑战 | 评审判定 | 严重度（评审） | 修复是否充分 | 是否适度 |
|---|---|---|---|---|
| CH-1：status 的 429/503/404 对调用方没有约定含义；端口暴露口径不清 | **confirmed** | 中。服务端行为本身正确，缺的是给 spec-002 的同步依据。挑战者标为 high-risk，评审认为这是跨 Spec 的约定缺口，不是服务端缺陷 | 充分。`GateApi.md` 与 issue 都新增了「调用方如何解读 status 结果」表和「端口暴露」节。表中 401 与 429 归为同一种提示，503 标为暂时不可用，404 的含义也已写明，足以让 spec-002 改写网关分类。是否在网关增加"未就绪"状态，留给 spec-002 决定 | 适度。只改文档，不改服务端代码 |
| CH-2：明文 HTTP 不再被拦，HTTPS 的做法写得不具体 | **confirmed**（文档层面） | 低 | 充分。补了 Kestrel 证书键与反向代理两条路径，也写明反向代理对限流与 XFF 的影响。挑战提出的启动 Warning 属于可选项，没有做；RQ-005 已裁定删除传输拦截，不做 Warning 可以接受。Kestrel 证书键依据 `ConfigureWebHostDefaults` 的默认行为推断，置信度为 High，未经实机 HTTPS 验证，联调时宜顺带验证 | 适度 |
| CH-3：Kestrel 去掉头值首尾空白，与"原样比较"的说法不符 | **confirmed** | 低 | 充分。文档与 issue 改为"HTTP 服务器会去掉头值首尾的空白"；单元用例改名，注明只覆盖中间件自身；新增真实 Kestrel 上的原始 socket 正例（空格和制表符各一）。Spec 定义原文没有修改，见 N-1 | 适度。中间件不变 |
| CH-4：方法不匹配返回 405，与文档的 404 说法不符 | **confirmed** | 低 | 充分。先用 Host 测试固定 GmWeb 端口和未配置 token 两种情况下的 405，再写入文档；文档中"未配置 token 时 404"一行限定为用正确方法访问 | 适度。路由行为不变 |
| CH-5：gate 配置不论 LauncherAuth 是否启用都校验；发布包与冒烟不拦 token | **confirmed** | 低 | 充分。文档写明了无条件校验；`release.py` 拒绝打包非空的 `launcherauth:gatetoken`，冒烟环境排除各种别名；`test_gm_package.py` 增加正反用例，修复记录也说明在旧版 `release.py` 上这些用例会失败 | 适度 |
| CH-6：AC-001 子进程用例把 token 写进构建输出目录，偏离 RQ-012 的"不写入任何文件" | **confirmed** | 低 | 基本充分。子进程环境清除 GateToken 的别名；首次使用时清理前次残留的文件；偏离已在修复记录中声明，并承诺写入 spec-result。见 N-2 | 适度 |

六条都没有遗留阻断项。

## 2. RQ 与 AC 对照

| ID | 判定 | 依据 |
|---|---|---|
| RQ-001 / AC-001 | 满足 | `GateOptions`：trim 后为空视为未配置；不足 32 个字符或含 0x21–0x7E 以外的字符时抛异常，消息只含键名；只保存 SHA-256 摘要；`ToString` 不含 token。子进程三种来源（env 加文件、仅文件、带空白的文件）和三种非法 token 的用例本轮自跑通过；TASK-03 有 M3、M4 变异证据。仓库 json 中无 token。命令行与 `experience.json` 排在环境变量之后，文档已写明，见遗留项 4 |
| RQ-002 / AC-002 | 满足 | 中间件在 `!TokenConfigured` 时直接返回 404，不读请求体、不计数；`HttpApiStartupService` 在 LauncherAuth 启用时记 Warning；`WithoutAConfiguredTokenEveryGatePathIsNotFoundWithoutReadingAnything` 与 Host 级用例覆盖 |
| RQ-003 / AC-003 | 满足 | 顺序为边界 → 中间件 → 有效 token 先放行 → 限流判定。比较方式为两边先做 SHA-256，再用 `FixedTimeEquals`；被限流时仍照常比较 token。401 带 `WWW-Authenticate: Bearer`。10 种拒绝形状、大小写 scheme 加多个空格的用例都在；日志与响应体不含正确 token 或请求所带 token 的用例在 |
| RQ-004 / AC-004 | 满足 | `GateAuthFailureLimiter`：固定窗口，只按连接地址计数；容量 4096，满时先清理过期条目，再淘汰开始最早的窗口；IPv4 映射地址归一。用例覆盖第 11 次返回 429、正确 token 不受影响、窗口过期、另一来源、20 次 `invalid_credentials` 不计入、容量淘汰、配置可改、GmWeb 端口不计数 |
| RQ-005 / AC-005、AC-016 | 满足 | `CredentialTransportGateMiddleware` 与 `CredentialEndpointMetadata` 已删除；token 判定只有 `GateOptions.Matches` 一处；`GateCredentialRoutesAnswerAlikeOverEveryTransport` 与迁移后的 `HttpApiPipelineTests` 覆盖远端 HTTP；文档写明 HTTPS 与 token 共用 |
| RQ-006 / AC-006 | 满足 | `GateClientAddress` 只在 token 通过后设置，取 XFF 最后一跳，解析失败时回落到连接地址；拒绝日志不含 XFF。`CredentialLogsNameTheForwardedClientOfAValidRequestOnly`、`InvalidRequestsNeitherSetTheClientAddressNorCountOrLogTheForwardedHop` 覆盖 |
| RQ-007 / AC-007 | 满足 | 字段集合精确断言，没有 `online`；Host 级用例对比 `version`、`gamePorts`、`pvfSha256` 与 `server-info` 一致；`channel` 与 login 响应逐字一致；admin 三种取值都有用例，Host 级用例验证由 GmWeb 推导出的值；`AssertLauncherContract` 与启动器仓 `GameServerStatusValidator` 的必填规则逐条吻合（本评审已对照该文件）。`ServerRuntimeInfo` 整体搬移，server-info 改为调用它，默认 `[10011]` 有回归用例。`GateAdminAddress` 走 DI 贡献，没有给 `IHttpApiFeature` 增加 admin 概念 |
| RQ-008 / AC-008 | 满足 | HTTP 未就绪、游戏未就绪、摘要为 null、空白、抛异常，五种情况都返回 503；异常只记类型名 |
| RQ-009 / AC-005 | 满足 | register/login 沿用原处理函数，只增加客户端 IP 日志；就绪判断与哈希位置不变；元数据 `EnqueuesItself` 不变 |
| RQ-010 / AC-009 | 满足 | `GmGameplayRouteTests` 豁免集合加入 status、移除 bootstrap，`http:` CMD 精确为 gate register/login；附录 A、B 已同步。豁免名单的变动是 Spec 明文要求的替换，有具名理由，豁免集合由判据测试钉住，符合 ArchitectureReview 对判据变更的要求 |
| RQ-011 / AC-010 | 满足 | v1 三个端点、`BootstrapResponse` 与路径常量已删除；进程内和真实 Host 上访问 v1 都返回 404；EV-004 搜索结果为空（测试用 `string.Join` 拼出旧前缀的写法见 N-5） |
| RQ-012 / AC-011、AC-015 | 满足（有一项已声明的偏离） | 测试支撑、GameplayLoad 与 WireSmoke 都已迁移；探针替代与 A-1 一致；token 都由 `RandomNumberGenerator` 或 `secrets` 在运行时生成，只经子进程环境传给 Host，不放命令行；EV-003 运行记录与 token 形状搜索的结果都为 0；6 个历史脚本逐个判定；AC-001 写临时设置文件的偏离见遗留项 3 |
| RQ-013 / AC-012 | 满足 | `GateApi.md` 覆盖 RQ-013 所列全部条目（端点、键与环境变量、优先级、最短长度、PowerShell 生成、限流、Launch/AdminUrl、未配置时的行为、v1 删除、token 等同凭据、轮换、一键启动包失效、HTTPS、联调顺序）；`Architecture.md`、`host-component-composition.md`、`server-ci-release.md`、README、AGENTS 已同步；现行文档中没有"只给启动器"一类冲突描述；发布包附带 `GateApi.md` |
| RQ-014 / AC-013 | 满足 | issue #304 标题与正文都是新方案，包含 RQ-014 列出的各节（含 API 分布表与用户测试顺序），也包含修复后加入的调用方解读表和端口暴露节 |
| RQ-015 / AC-014 | 现有证据支持，待 verification 重跑 | TASK-03 HEAD 上全量 9669 通过、0 失败、1059 跳过；修复提交只改测试、文档与 Release 脚本，本评审对相关子集自跑全部通过。按 Plan，EV-001 由 verification 阶段对 `e7a6e5a27` 重跑全量并归档到 `verification/` |

完整结果满足 RQ-001～RQ-015 与 AC-001～AC-016。AC-014 的最终证据由后续 verification 阶段补齐，不属于本评审的放行条件。

## 3. 代码与非代码审查

### 安全

- token 只以摘要保存；比较只有一处，而且是固定时间比较；拒绝日志只记状态码与连接地址；配置异常不含值；冒烟与发布包都有防护。
- 中间件顺序为 `UseRouting → 边界 → gate`，正确。
- 有效 token 先于限流判断，限流不会锁住正确调用方；限流只按连接地址计数，伪造 XFF 绕不过。
- 删除传输拦截是已裁定的取舍，文档已写明风险与做法。
- 未发现阻断问题。

### 正确性

- status 的就绪顺序、503 分支、admin 的优先级、`startedAt` 的捕获时机（`HostStartTime` 作为 `HttpApiStartupService` 的依赖）都正确。
- `TimeProvider` 用 `TryAdd` 注册，与 Application 层的注册不冲突。
- 在只开 GmWeb 的 Host 上，中间件依赖齐全，对 GM 端点直接放行，GM 行为不变（GM 相关用例通过）。

### 架构

- 职责都在 HttpApi，依赖方向为 GmWeb → HttpApi，没有新增项目。
- `ServerRuntimeInfo` 是搬移，没有产生第二份读取实现。
- 限流器与 `GmLoginLimiter` 的语义不同，分开实现合理。
- 没有把专项业务放进共享机制。
- 对照 ArchitectureReview，没有阻断级错位；drift-review 的 NB-4（端口读取 owner）维持为非阻断建议。

### 测试有效性

- 关键顺序与口径都有能区分对错实现的用例，并有变异证据：边界与认证的顺序、有效 token 与限流的顺序、限流键不看 XFF、环境变量优先、trim、`startedAt`、发布包 token 检查、子进程别名清除。
- CH-3 修复后，生产路径上的空白行为由真实 Kestrel 的用例固定，不再只有进程内断言。

### 文档、issue 与代码的一致性

- `GateApi.md`、issue #304 与代码行为逐条一致，包括 405、404、429、503、空白处理、XFF 和限流。
- 对 spec-002 来说，这份交付足以支撑同步：
  - `GameServerRoutes.Status` 改为 `api/gate/v1/status`；
  - `login` 前缀的拼接方式兼容；
  - `GameServerStatus` 的字段与类型兼容（`startedAt` 带 `+00:00`）；
  - 接口约定 §2「只对网关可达」、§3.3/§3.4 的状态码分类、§4 中 `/internal/v1` 与 `/api/launcher/v1` 的描述，都有 `GateApi.md` 中明确的服务端口径可以替换。

## 4. 已声明遗留项的判定

| 遗留项 | 判定 | 条件 |
|---|---|---|
| 1. WireSmoke `questprobe.py` 的"重复接 1016 幂等成功"断言已过期，工具以退出码 1 结束 | **可接受** | AC-011 要求的 gate 注册、登录与 Game 建角已在两轮运行中完成（EV-003）。断言过期是基线问题（`QuestAcceptanceDomainService` 返回 `AlreadyCarried`，本分支未改 Application），修改它会改变玩法验收语义，超出子契约范围。写入 spec-result，并建议控制者在交付时提议另开 issue 跟进 |
| 2. 带 PVF 运行时有 15 个基线既有失败（14 条 Characterization 转录、1 条预热目录多出 `dark-elf-ruins`） | **可接受** | 没有 PVF 时这些用例按条件跳过，不在 AC-014 的口径内。基线对照在 `07f42443f` 上完成，该提交的 harness 仍用 v1/bootstrap，与本改动无关；错误消息逐行比较相同。写入 spec-result |
| 3. AC-001 在构建输出目录写临时 `appsettings.GateTokenTest<guid>.json` | **可接受** | 一次性随机 token，只在唯一的环境名下生效，位于不入库的 bin 目录，用后删除，下次首次使用时清理残留。这是对 RQ-012 措辞的偏离，必须在 spec-result 中如实记载并说明理由（`ServerConfiguration` 使用 `AppContext.BaseDirectory`） |
| 4. 配置顺序为 json → 环境变量 → 命令行 → `experience.json`，后两者可以覆盖环境变量 | **可接受** | Spec RQ-001 已明文接受（spec-review R-2），文档也写明 token 只放在 json 或环境变量里。但它与用户原话"环境变量优先"存在字面差异，联调交付时必须向用户明说（drift-review NB-1） |

## 5. 非阻断发现（交给控制者，不阻塞本 gate）

- **N-1（Spec 文字）**：Spec 定义中"`<t>` 原样（不 trim）"一句没有随 CH-3 修改。按 HTTP 语义，字段值本身不含首尾空白，所以 Spec 与实现可以这样理解为一致；`GateApi.md` 与 issue 已按实际行为说明。建议在 spec-result 中写一句，避免 spec-003 从 Spec 原文取口径。
- **N-2（测试并发）**：`EnvironmentSettingsFile` 的残留清理按进程执行一次，会删除输出目录中所有 `appsettings.GateTokenTest*.json`。如果两个测试进程同时使用同一个 Host.Tests 输出目录（例如人为并行运行两次），后启动的进程可能删掉前一个进程正在使用的文件，导致偶发失败。`dotnet test` 的正常用法不会出现这种情况，风险很低。
- **N-3（限流竞态）**：`IsLimited` 与 `RecordFailure` 分两次加锁，并发失败恰好跨过阈值时，个别请求可能得到 401 而不是 429。不影响安全，也不影响正确 token。
- **N-4（admin 推导）**：`GmWeb:ListenUrl` 为 `0.0.0.0` 等通配地址时，推导出的 `admin` 同样不可达。`GateApi.md` 第 92 行只提到"只监听本机地址"，可以顺带写上通配地址的情况。
- **N-5（搜索口径）**：两个测试用 `string.Join` 拼出旧前缀，用来断言 v1 返回 404。因此 AC-010 搜索为空，但测试代码中实际仍涉及旧路径。EV-004 第 2 节已公开说明，目的正当。建议 spec-result 写明 SC-4 中"测试中没有旧路径"是按这个口径满足的。
- **N-6（issue 细节）**：issue「实现位置」中「发布」一行只写了打包 `GateApi.md`，没有写修复后 `release.py` 拒绝打包 GateToken。可以在下次编辑 issue 时补上，不需要为此单独编辑。
- **N-7（HTTPS 未实测）**：`Kestrel:Certificates:Default` 的说明没有经过实机验证（置信度 High），建议把 HTTPS 列入联调的可选检查项。

## 结论

**approved**。交付满足 TaskContract（revision 2）、Spec（含 A-1）与 Plan；CH-1～CH-6 都已得到充分且适度的处理；四项遗留在所列条件下可以接受；没有阻断发现。

本结论不替代完成验证：EV-001 需要在 verification 阶段对 `e7a6e5a27` 重跑全量构建与测试，并归档到 `verification/`。遗留项 1～4 与 N-1、N-5 要写入 spec-result。
