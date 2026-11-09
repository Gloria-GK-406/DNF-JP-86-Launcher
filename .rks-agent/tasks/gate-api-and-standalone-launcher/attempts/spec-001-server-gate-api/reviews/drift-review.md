---
kind: rks-review
verdict: approved
disposition: aligned
---

# Drift Review：spec-001 服务端 gate API 与退役旧登录接口

```yaml
kind: rks-review
verdict: approved
disposition: aligned
```

## 评审对象与依据

- **阶段**：Governed 流程 drift-check，评审累积工作是否仍朝契约与 Spec 的目标推进。评审者独立于本子任务的 Spec、Plan 与实现。
- **累积改动**：服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，`a60a0a400..70b6bf33b` 共 5 个提交（`8ccb5019b`、`07f42443f`、`2acaa00e3`、`f59643cf0`、`70b6bf33b`），46 个文件，+2789/−581。工作区干净，没有未提交改动。
- **启动器仓**：分支 `task/gate-api-and-standalone-launcher` 自基线 `7cefb3e` 以来只改了 `.rks-agent/`，符合子契约 Scope Out "启动器仓的任何改动"。
- **依据**：
  - 父契约 `../../TaskContract.md`（revision 4），重点是 Source Request 中的用户裁定；
  - 根 map `../../multi-spec-map.md`；
  - 子契约 `TaskContract.md`（revision 2）；
  - `spec.md`（含 Amendment A-1）；
  - `plan.md`（task-units 模式）；
  - `tasks/TASK-01.md`～`TASK-05.md` 的 Result、快审与控制者裁定；
  - 服务端仓 `Document/ArchitectureReview.md`。
- **准则**：reviewing-work 的 Drift 准则。只判断累积结果与路线是否一致，不替代最终产品评审，也不替代完成验证（EV-001）。
- **实际检查**：
  - 通读 `git diff a60a0a400..HEAD -- Server/src` 的全部生产代码 diff；
  - 查看 `Tool/Release`、文档、执行模型 spec 的 diff，以及 `Document/GateApi.md`；
  - 核对 `ServerConfiguration.cs` 的配置源顺序；
  - 核对 questprobe 与 `QuestAcceptanceDomainService` 的历史；
  - 查看 issue #304 的提交正文与 EV-005；
  - 核对启动器仓网关的 `GameServerRoutes`，确认它与新 `login` 前缀的拼接方式兼容。

## 1. 是否仍朝契约与 Spec 的目标推进，是否偏离用户裁定

结论：一致，没有偏离用户裁定。

| 用户裁定 | 落地情况 | 证据 |
|---|---|---|
| 登录、网关接口聚合到 `/api/gate/…`，status 也在其中 | 三个端点挂在 `MapGroup("/api/gate/v1")` 下；status 的 `login` 字段固定为 `/api/gate/v1` | `HttpApiApplicationExtensions.MapGateEndpoints`、`GateRoutes`、`GateEndpoints.StatusAsync` |
| token 可以来自环境变量或配置文件，环境变量优先 | 走现有 `ServerConfiguration` 管线，环境变量覆盖 `appsettings*.json`，由 AC-001 的子进程测试验证；启动时读取一次，只保存 SHA-256 摘要 | `GateOptions.FromConfiguration`；TASK-03 AC-001 两组 Theory 及 M3/M4 变异 |
| 不设网关专用端口，凭 token 访问 | 没有新增监听面。gate 端点沿用已有的 `LauncherAuth` 监听面，网关与单机启动器共用。`GateAuthenticationMiddleware` 是唯一的 token 判定。原有的 HTTPS/loopback 传输拦截已删除，改为由 token 决定能否访问 | `GateAuthenticationMiddleware`、`CredentialTransportGateMiddleware` 已删除；文档与 issue 写明"不设网关专用端口" |
| 退役 v1，旧版启动器不再兼容 | v1 三个端点、`BootstrapResponse`、`CredentialEndpointMetadata` 及路径常量已删除。进程内和真实 Host 上访问 v1 都返回 404。EV-004 搜索结果为空 | TASK-03 的 `RetiredLauncherV1RoutesAreNotFound` 与真实 Host 用例；`evidence/task-05/ev-004-search.txt` |

子 SC 覆盖情况：

- SC-1～SC-4、SC-6 都已有实现与证据。
- SC-5 的全量测试最后一次跑在 TASK-03。TASK-04 与 TASK-05 只改了 Tool 与文档，其中 GameplayLoad 已构建为 0 警告，Release 的 python 单测通过。
- EV-001（`verification/` 下的最终构建与全量测试日志）属于下一阶段的完成验证，是有意推后的工作，不算遗漏。

跨 Spec 接口：

- 启动器仓网关用 `GameServerRoutes.RegisterPath(login)`/`LoginPath(login)` 在 `login` 前缀后拼 `/register`、`/login`，并发送 Bearer 和 `X-Forwarded-For`。服务端返回的前缀 `/api/gate/v1`、Bearer 认证、只对有效 token 采信 XFF，都与它兼容。
- spec-002 只需把 `GameServerRoutes.Status` 改为 `api/gate/v1/status`。
- map Overall Direction 列出的共享约定（两种 401 的 `code`、429 `too_many_requests`、未配置时 404、状态字段），实现与文档都已一致落地。

## 2. 范围蔓延、遗漏、单元间矛盾

结论：没有阻断级问题。

- **超出 Plan 的改动**：都是交付所需的最小补足，没有引入新目标。
  - TASK-02 补了 RQ-002 的启动 Warning：这是 Spec 要求但计划漏排的项。
  - `ServerRuntimeInfo` 一并收入 `ChannelPort`：避免 GmWeb 留下第二份端口解析。
  - TASK-04 把 WireSmoke 的第三个 Game 端口改为空闲端口：工具本身的修正，不改就跑不起来。
  - TASK-05 的 `Tool/Release` 打包：见第 3 节。
- **单元间的过渡状态已收口**：
  - TASK-02 的过渡断言（4 条 `http:`、5 条 `EnqueuesItself`、bootstrap 暂留）与附录 A 的过渡行，都在 TASK-03 改为最终口径。
  - `GateTestToken` 在 TASK-02 上移到 `Server/tests/Support`。
  - 快审的 R-1、N-1、N-2 都已在后续单元落实。
  - 没有残留的矛盾。
- **历史资料边界**：`Document/tasks|Verification|deployments|outputs`、`.rks-agent`、`protocol` 下没有改动。唯一的例外是 `.rks-agent/tasks/serial-gameplay-executor/spec.md` 的附录 A、B，而这是 RQ-010 与 RQ-012 明文要求同步的位置，不矛盾。
- **token 不入库**：
  - 测试和工具中交给 Host 的有效 token 都在运行时生成（AC-015 的逐处核对）。
  - AC-001 会在构建输出目录写一个临时的 `appsettings.<唯一 env>.json`，用后删除，不在仓库内。Plan 的 AC-001 行事先安排了这一做法。

## 3. 控制者裁定是否引入漂移

三处都没有引入漂移。

### TASK-04：WireSmoke 的 questprobe 过期断言判为遗留风险

- **AC-011 的实质已满足**：AC-011 要求两个工具"经 gate 端点注册、登录，并连上 Game 端口"。`evidence/task-04/runs.md` 与 `host-*-key-lines.txt` 显示，WireSmoke 两轮都经过 status 200、register 201、login 200，并完成 Game 建角；GameplayLoad 退出码为 0。
- **基线问题的判断经本评审独立核实**：
  - `questprobe.py` 第 77–80 行期望"重复接 1016 幂等成功"，最后一次改动在 `d305fa0dd`。
  - `QuestAcceptanceDomainService` 对已携带的任务返回 `AlreadyCarried`（`00 12`），注释引用协议页 0x001F。
  - 本分支没有改动 `Server/src/Dfo.Server.Application/**`。
  - 因此基线上 WireSmoke 同样会以退出码 1 结束。
- **不修是正确的**：修改这条断言会改变玩法验收的语义，超出子契约范围。把它作为遗留风险，没有缩小本 Spec 的验收，所以不构成漂移。

### TASK-05：控制者补做 Tool/Release 打包与 issue 标题

- **打包**：
  - 发布包会平铺复制 `server-ci-release.md` 与 `host-component-composition.md`，这两篇现在都链接到 `GateApi.md`。不把 `GateApi.md` 一起打包，包内的部署说明就缺少 token 配置的说明。
  - 这项补足属于 RQ-013"现行部署说明"的交付内容，改动只有 3 个文件，并经快审 R1、R2 独立复核，Release 单测通过。
- **issue 标题**：
  - 原标题写的是已作废的 `/internal/v1/status` 方案，与 RQ-014"issue 反映新方案"直接冲突。改标题落在父契约 Authorization"更新 issue #304"的范围内，Requires Confirmation 只列了推送、PR、合并。
  - TASK-05 合同写的"只用 `--body-file` 编辑正文"是单元级的操作约束，控制者已在"Controller Rework"一节记录扩展原因，没有改变结果。
- **流程瑕疵（不构成漂移）**：两项扩展都没有把 Task Unit Contract 的 Revision 从 1 升版，只在 Rework 一节和快审中说明。见 NB-3。

### Spec A-1：探针替代

- **A-1 的内容**：只补了一点。没有 PVF 的测试环境里，status 按 RQ-008 恒为 503，不能当就绪探针，所以改用 gate login/register 发 `{}` 的"503 → 400"行为。
- **约束没有被打破**：
  - RQ-011"不新增免认证的就绪探针"不受影响，替代探针同样要带 token。
  - 验收对象（AC）不变。plan-review 第 3 轮独立核对了 A-1 的原文。
- **实现与 A-1 一致**：
  - 有 PVF 的 `CharacterizationHost`、GameplayLoad、WireSmoke 用 status 等 200；
  - 无 PVF 的 harness 用 `GateProbe`，遇到非预期状态立即失败，比原来的 bootstrap 轮询更严。
- 它也没有改变 RQ-008 让 status 依赖 PVF 摘要的设计。这一设计在 Spec 评审阶段已获批准，网关由此能在 PVF 不可读时看到服务不可用。

## 4. 架构方向与 `Document/ArchitectureReview.md`

结论：通过，附建议。没有阻断级错位。

- **职责归属**：认证、限流、状态端点都在 `Dfo.Server.HttpApi`，即启动器 HTTP 的原有 owner。GmWeb 只做两处小改，依赖方向仍是 GmWeb → HttpApi。没有新增项目，Application 与 Infrastructure 的分层没有被触动。
- **第二真源与同义判定**：
  - `version`、`gamePorts`、`channelPort` 的读取从 `GmServerInfoEndpoints` 整体移到 `ServerRuntimeInfo`，server-info 与 status 共用这一份实现，读取实现的数量不变。
  - `channel` 取自 `IPublicEndpointSource` 快照，与 login 同源。
  - token 判定只有 `GateOptions.Matches` 一处。
  - `GateAuthFailureLimiter` 与 `GmLoginLimiter` 的计数语义不同：前者按来源 IP 只计 token 失败，后者按账号计数并在成功时退回。按规范"复用依据是相同责任、语义和不变量"，分开实现是合理的。
- **专项业务进入共享机制**：没有。admin 地址经 DI 贡献 `GateAdminAddress`，没有给 `IHttpApiFeature` 增加 admin 概念，GmWeb 未启用时不注册。认证中间件只处理带 `GateEndpointMetadata` 的端点，与原 `CredentialTransportGateMiddleware` 的元数据门控是同一形状。
- **执行模型**：status 标 `OutsideGameplay`，只读配置、档案摘要与就绪标志；register/login 沿用 `EnqueuesItself`。路由判据测试和附录 A、B 都已同步。
- **非阻断建议**：见 NB-4、NB-5。

## 5. 最早偏离点与纠正起点

没有发现漂移，因此没有偏离点需要回溯，也不需要纠正。

## 非阻断事项（交给控制者，不阻塞本 checkpoint）

- **NB-1（遗留风险，写入 spec-result，并在联调前告知用户）**：`ServerConfiguration` 的顺序是 json → 环境变量 → 命令行 → `experience.json`。
  - 这意味着写在 `experience.json` 或命令行里的 `LauncherAuth:GateToken` 会覆盖环境变量。
  - 用户的原话是"环境变量优先"。目前只靠文档约束（`GateApi.md` 第 54 行），代码中没有强制。
  - 这一点在 spec-review 中作为 R-2 接受。在文档规定的放置位置下，行为符合裁定，因此不判为漂移。但它与用户原话存在字面差异，宜在联调交付时明说。
- **NB-2（遗留风险清单，写入 spec-result）**：
  1. WireSmoke 的 `questprobe.py` 幂等期望已经过期，工具在基线上同样以退出码 1 结束；
  2. 带 PVF 运行时有 15 个基线既有失败：14 条 Characterization 转录比对，1 条预热目录多出 `dark-elf-ruins`；
  3. 最后一次全量 `dotnet test` 跑在 TASK-03 的 HEAD 上，EV-001 需要在完成验证阶段对 `70b6bf33b` 重跑并落到 `verification/`。
- **NB-3（流程）**：TASK-05 的 Owned boundary 由控制者扩展到 `Tool/Release/` 与 issue 标题，Task Unit Contract 没有升版。结果已经独立快审，这里只要求在 spec-result 中如实列出控制者亲自完成的改动。
- **NB-4（架构，非阻断）**：`ServerRuntimeInfo` 名义上是"服务端运行信息"，但放在 HttpApi 中。原因是 GmWeb 引用 HttpApi，反向不行，这个位置在依赖上是正确的。`Networking:GamePorts` 在 `NetworkingModule`、`PublicEndpointSource`、`ApplicationModule`、`InfrastructureModule` 中另有读取，这是本分支之前就存在的情况，本分支没有增加。后续如果统一端口读取，可以把它并入同一个 owner。
- **NB-5（行为细节，非阻断）**：`GateOptions` 无条件注册并在启动时校验。因此在只开 GmWeb 的 Host 上，如果配置了不合法的 `LauncherAuth:GateToken`，也会启动失败。这符合 RQ-001 的字面要求，可以在 `GateApi.md` 中补一句，避免运维误解。
- **NB-6（台账）**：根 map 的 Success Condition Progress 仍全部是 `not_started`，在封存 spec-001 这一行时按证据更新。
