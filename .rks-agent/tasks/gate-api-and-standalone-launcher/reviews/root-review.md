---
kind: rks-review
review: root
verdict: approved
contract: ../TaskContract.md (revision 4)
targets:
  launcher: task/gate-api-and-standalone-launcher @ e85ccaa（基线 7cefb3e）
  server: feature/304-gate-api @ e7a6e5a27（基线 a60a0a400）
reviewer: 独立评审者（未参与本任务任何阶段）
reviewed_at: 2026-11-09
references: reviewing-work / code.md + deliverable.md（混合交付，含跨仓库接口一致性）
---

# 根级评审：gate API、退役旧登录 API、单机启动器

## 结论

**approved**。三个子 Spec 合起来实现了用户的六条原话，跨仓库的路径、状态码、`code`、Bearer、status 字段理解一致。Constraints 与 Scope Out 都守住了，没有发现阻断问题。

下面的非阻断事项中，N-1、N-2、N-5 必须写进根级交接，在联调时告知用户。

## 评审范围与方法

- **读过的材料**：
  - 根契约 r4、契约评审、路由（含"跨仓库适配"）、根 map；
  - 三个子 Spec 的 spec-result、completion-evidence，以及 spec-003 的评审中涉及两步登录的段落。
- **服务端（抽查实际代码与文档）**：`GateOptions`、`GateAuthenticationMiddleware`、`GateEndpoints`、`HttpApiApplicationExtensions`、`ServerConfiguration.Load`、`Document/GateApi.md`、issue #304 正文（`gh issue view`）。
- **启动器（抽查实际代码与文档）**：Contracts 的 diff，网关 `GameServerClient`、`ServerModels` 的 diff，`MockGameServer` 的 diff，单机版 `GateClient`、`StandaloneConfigurationParser`、`StandaloneShell`、Razor 组件、csproj、`Launcher.ini.example`，以及 `Document/GameServer-Interface.md`、`Document/StandaloneLauncher.md`。
- **对照旧版**：`main` 分支上旧版 WPF 的 `LauncherViewModel.cs` 与 `Launcher.ini.example`。
- **本次重新运行的检查**：
  - 服务端 `dotnet test Server/86JP.Server.slnx`（不带 PVF）：9 个程序集全部通过，失败为 0。
  - 启动器 `dotnet test DNF-JP-86-Launcher.slnx`：Launching 13、Launcher 150、Standalone 229、Gateway 341 通过；Updates 691/692，见 N-3。
  - 两个工作区测试后 `git status` 均干净。
  - 服务端分支没有远端头；`gh pr list` 在两个仓库都为空。启动器远端只有 `main` 与 `claude/project-thread-550fso`。
  - 在两个仓库的 diff 中搜索 token 字面量。
  - 在服务端仓排除历史目录后搜索 `launcher/v1` 与 `internal/v1`。

## 1. 对照根契约

### 用户原话逐条核对

| 用户原话 | 落实情况 | 结论 |
|---|---|---|
| token 来自环境变量或配置文件，环境变量优先 | `GateOptions.FromConfiguration` 读 `LauncherAuth:GateToken`。管线 `ServerConfiguration.Load` 为 appsettings → appsettings.{env} → 环境变量，所以环境变量覆盖配置文件。AC-001 子进程用例覆盖了这一点（本次 Host.Tests 230 通过） | 满足；边界见 N-2 |
| 网关与登录接口聚合在 `/api/gate/` 下，status 也在其中 | `MapGateEndpoints` 只映射 `/api/gate/v1/{status,register,login}`，整组带 `GateEndpointMetadata` | 满足 |
| 不设网关专用端口，凭 token 访问 | 三个端点挂在已有的 LauncherAuth 监听面上，没有新增端口。中间件对整组强制 Bearer，未配置 token 时返回 404，没有 loopback 免 token 的例外。`GateApi.md` 的"端口暴露"一节与 issue #304 一致 | 满足 |
| 旧版启动器不再兼容，退役旧接口 | v1 端点和 `CredentialTransportGateMiddleware` 已删除。排除历史目录后搜索，只剩 `GateApi.md` 的退役说明，以及一份 2026-10-19 的部署记录（属于排除清单中的"验收与部署记录"）。调用方 GameplayLoad、WireSmoke、测试支撑都已迁移 | 满足 |
| 单机版直连 gate，ini 配 token，不做版本判断，功能与旧版一致 | `Launcher.ini` 只有 `BaseUrl` 与 `Token` 两个键。`GateClient` 直连并带 Bearer，不走代理、不跟随跳转。单机版代码中没有 pvf、版本或更新比较（预览场景的占位值除外）。旧版的状态、注册（确认密码）、登录、记住账号、同目录 `DNF.exe`、启动后关窗、https 不限且 http 仅 loopback，都有对应 | 满足；流程差异见 N-1 |
| 单机版是独立项目，与联网版隔离 | `Dfo.Launcher.Standalone` 只引用 Contracts 和 `Dfo.Launcher.Launching`。exe 为 `DfoLauncherLocal`；互斥体、WebView2 目录、偏好文件名都与联网版错开。共享库只引用 Contracts，`GameLauncher.cs` 原样迁移（diff 为 0 行） | 满足 |

### 契约其他部分

- **Goal、Scope In**：全部有对应交付。
- **SC-1～SC-9**：根 map 的进度表与三个子 Spec 的完成证据一一对应。本次复跑的测试支持 SC-1～SC-3、SC-5、SC-7 和 SC-8 的自动化部分。SC-9 已核对 issue 正文：gate 路径、环境变量优先、不设专用端口、删除 v1、单机直连、API 分布表都在。
- **Assumptions**：都已兑现。
  - `registration` 固定为 `true`，不输出 `online`。
  - 单机版去掉了资讯、更新等区域。
  - exe 名为 `DfoLauncherLocal.exe`。
  - 启动后关窗。
  - 地址规则沿用旧版。
  - 用户实机测试留到联调，测试顺序写在 `GateApi.md` 与 issue 中。

## 2. 跨仓库一致性

| 项 | 服务端（代码 / `GateApi.md`） | 启动器约定文档 | 网关 | mock | 单机版 `GateClient` | 一致 |
|---|---|---|---|---|---|---|
| 状态路径 | `/api/gate/v1/status` | 同 | `GameServerRoutes.Status = "api/gate/v1/status"` | 同 | 同一常量 | 是 |
| `login` 前缀 | 固定 `/api/gate/v1` | 同 | 按状态响应的 `login` 拼接 | `LoginPrefix = "/api/gate/v1"` | 按 `login` 拼接，并限制在 BaseUrl 主机上 | 是 |
| 认证 | `Authorization: Bearer`，scheme 不区分大小写，token 原样比较 | 同 | 带绑定时保存的 token | 精确匹配 `"Bearer " + token` | `AuthenticationHeaderValue("Bearer", token)` | 是（mock 更严格，不影响） |
| token 错误 | 401 `unauthorized` + `WWW-Authenticate` | 同 | 判为 TokenRejected（401） | 同 | 判为 TokenRejected | 是 |
| 限流 | 429 `too_many_requests`（只针对错误 token） | 同 | 判为 TokenRejected（429） | `RateLimited` 模式 | 判为 TokenRejected | 是 |
| 未配置 token | 404 `not_found` | 同 | 判为 NotAServer，原因为"未启用 gate 接口或地址不对" | `GateDisabled` 模式 | 判为 GateDisabled | 是 |
| 未就绪 | 503 `service_unavailable`，先认证 | 同 | 判为 NotReady，绑定时返回 `server_not_ready` | `NotReady` 先认证 | 判为 NotReady | 是 |
| 账号错误 | 401 `invalid_credentials`；400 `invalid_request`；409 `account_exists` | 同 | 原样转发 | 同 | 按（状态码，`code`）组合判为 Failed | 是 |
| status 字段 | version、state、pvfSha256、startedAt、launch、channel、gamePorts、login、admin（可省略）、registration | §3.1 相同（`online` 为可选，服务端不输出） | 由 `GameServerStatusValidator` 校验 | — | 同一 Validator | 是 |
| token 最小长度 | 32，可打印 ASCII | 32 | — | — | ini 解析器要求至少 32 且为可打印 ASCII | 是 |
| XFF | 只对有效 token 采信，取最后一项 | 只由网关添加 | 添加 | 记录 | 不发送 | 是 |

已知的差异都已登记，不影响分类：

- mock 的 `RateLimited` 模式对正确 token 也返回 429（spec-002 遗留，属于有意的简化）。
- Kestrel 会去掉 Authorization 头值首尾的空白，文档已按实际行为写。

## 3. Constraints

- **token 不进仓库**：
  - 服务端仓库内的 `appsettings*.json` 不含 `GateToken`；`release.py` 拒绝打包非空 token。
  - 服务端测试的 token 由 `GateTestToken.New()` 在运行时随机生成。`test_gm_package.py` 中的 `"test-only"` 用来验证发布冒烟不继承环境变量，不是 token。
  - 单机版测试由 `TestTokens.Create()` 随机生成；`Launcher.ini.example` 中的 Token 是注释掉的占位行。
  - 仓库中没有 `Launcher.ini` 或 `*.preferences.json`。
  - 残留情况见 N-4。
- **服务端流程**：
  - 从 `origin/main`（`a60a0a4`）建了 worktree 和功能分支。
  - diff 中没有 `*.props` 或版本文件的改动。
  - 没有推送，也没有 PR，等待用户实机测试。
  - 附录 A、B 已补（`.rks-agent/tasks/serial-gameplay-executor/spec.md`）。
- **联网版与网关不被破坏**：
  - 联网版 150 个测试通过；原 `GameLauncherTests` 迁入 Launching.Tests，共 13 个，合计等于基线的 163 个。
  - 网关 341 个测试通过；网关行为只增加了 429、404、503 的分类。
- **界面无解释性文字**：
  - 单机版的文字是状态胶囊、短提示和按钮。
  - "请先在右侧登录"是联网版原有的提示，原样沿用。
- **文档**：
  - 服务端 `Document/GateApi.md`；
  - 启动器 `Document/GameServer-Interface.md`、`Document/StandaloneLauncher.md`；
  - 都是中文，都在 `Document/` 下。

## 4. 遗留项汇总与判断

| 来源 | 遗留项 | 是否违反根契约 | 封存前是否必须处理 |
|---|---|---|---|
| spec-001 | 命令行与 `experience.json` 排在环境变量之后 | 否（见 N-2） | 否，交接时告知 |
| spec-001 | AC-001 测试临时写入设置文件 | 否。文件写在构建输出目录，用后删除，不进仓库 | 否 |
| spec-001 | WireSmoke 中重复接取任务 1016 的断言过期，退出码为 1 | 否。属于基线问题，gate 部分已跑通 | 否，另开 issue |
| spec-001 | 带 PVF 时有 15 个失败 | 否。与主干失败集合相同 | 否 |
| spec-001 | 限流并发边界、admin 通配地址、HTTPS 未实机验证、测试并行时残留清理 | 否 | 否 |
| spec-001 / spec-003 | 一键启动包与旧版启动器不再能登录 | 否。这是"旧版不再兼容"的直接后果，改造一键包属于 Scope Out | 否，交接时告知（N-5） |
| spec-002 | 网关 token 失效窗口内，联网版看到的是通用错误；mock 的 `RateLimited` 是简化 | 否 | 否 |
| spec-003 | 两步登录流程 | 否（见 N-1） | 否，但必须在联调时请用户确认 |
| spec-003 | 旧版记住的账号不迁移 | 否。偏好文件名必须错开，这是隔离要求的结果 | 否，交接时告知 |
| spec-003 | token 回显、ticket 未核对值、WebView2 目录赋值未测、检查锁竞态、自包含发布的副作用、Updates 偶发失败 | 否 | 否 |

没有任何一项违反根契约或必须在封存前处理。

## 5. 范围

- 没有推送，也没有 PR 或合并。
- 没有做联调；e2e 只针对 mock，不连真实服务端。
- 一键包没有改动。
- 网关侧没有加限流。服务端限流属于 Scope In 的 SC-3。
- 注册开关、在线人数都没有实现。
- 没有越出 Scope Out。

## 非阻断事项

- **N-1 两步登录（需要用户确认）**：
  - 旧版是一键"登录并启动"（`main` 分支 `LauncherViewModel.SubmitAsync`）。单机版沿用新版界面：先在本地登录，点"开始游戏"时才联网登录。因此，账号或密码错误要到点开始游戏时才会暴露。
  - 功能项没有缺失，也符合根契约 Assumption"以新版启动器为底"，所以不构成违约。
  - 但它改变了旧版用户的操作习惯，子契约已登记为联调时请用户确认。根级交接必须带上这一条。
- **N-2 环境变量优先的边界**：
  - 管线中命令行与 `experience.json` 排在环境变量之后，所以环境变量只保证优先于 `appsettings*.json`。`experience.json` 是已有的玩法数值文件，不是 token 的配置来源。
  - `GateApi.md` 与 issue 都写明了 token 只放在 `appsettings*.json` 或环境变量里。
  - 这与用户原话"环境变量或者配置文件……环境变量优先"的实际含义相符。按 spec-001 的要求，交接时向用户说明即可。
- **N-3 Updates 测试复现失败**：
  - 本次全量运行中，`ObjectDownloaderTests.DownloadsVerifiesAndStagesEveryObjectOnce` 失败；单独运行 3 次，3 次都失败。失败原因是 `DownloadProgress.BytesPerSecond` 这个浮点值，在最后一次进度报告和结果之间不相等，与时间有关。
  - 本任务没有改动 `Dfo.Launcher.Updates` 及该测试（自基线以来 diff 为空），spec-003 的 test.log 中这条测试也是通过的。所以这是既有的不确定性测试，不是本任务造成的回归。
  - 这条测试不在 spec-003 列出的两条偶发失败之内，建议一并登记为技术债。
- **N-4 基线遗留的假 token 字面量**：
  - Gateway.Tests 中有 `gateway-test-token-0123456789` 与 `other-token-abcdefgh`，Updates.Tests 中有 `mock-token-0123456789`。三者在基线 `7cefb3e` 就已存在，只用于 mock 和网关的测试。
  - 它们都短于服务端要求的 32 个字符，不可能通过真实服务端认证，不是秘密，不违反"token 不进仓库"的本意。
  - 如果要严格满足"测试固定值也在运行时生成"，可以另开小项清理，不阻断本任务。
- **N-5 部署切换**：
  - 服务端合并后，一键包的启动脚本（启动的是 `Dfo.Launcher.exe`，轮询的是 v1 bootstrap）和旧版启动器会一起失效。
  - 需要按 `StandaloneLauncher.md` 第 6 节和 spec-003 的交接改用 `DfoLauncherLocal.exe`，并在 `Launcher.ini` 中配置 Token。
  - 应当与服务端 PR 的发布一起安排。

## 阻断发现

无。
