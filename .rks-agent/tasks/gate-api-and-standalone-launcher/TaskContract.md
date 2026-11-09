---
kind: rks-task-contract
revision: 4
state: ready
---

# TaskContract：服务端 gate API、退役旧登录 API、单机启动器

## Context

### Source Request

用户在 2026-11-09 的连续对话中裁定（逐字摘录）：

> token配置最好是环境变量或者配置文件都可以。并且环境变量优先。然后将和登录，网关相关的功能聚合到同一个路径下。如 /api/gate/xxxx这种。也不要弄只对网关开放的端口，控制起来很麻烦，不如就是网关专用的必须用token授权才能访问就行了。也就是status那个也弄到gate下的路径。

> 这里是这样的旧版启动器不在兼容，对于单机场景，启动器要做一份单机版本的，对接到新的api。

> 单机是这样的，直链 gate api，所以不需要判断版本啥的。直接就是可用。只需要在ini配一个token就行了。除此之外和之前版本的单机启动器应该是一致的。

> 单机版本给予新版启动器不过写一份独立的项目。两个启动器的生命周期很可能是不一致的，为了复用代码而添加单机模式可能会导致后续的开发中相互影响。不如最开始就隔离开。

> 那其他的就没有问题了。按顺序就是先将和网关约定的gate api完成，退役掉不再需要的老登录api。完成单机登录器的功能实现。后续我们就可以做联调了。对顺序有没有问题？没有就先写一个任务契约等待

对话中用户认可的补充约定：只共用协议层的两样东西（共享契约 `Dfo.Launcher.Contracts`，以及启动游戏的参数拼装），其余部分两个启动器各自独立；配置了 token 的 gate 接口一律凭 token 访问，不设本机免 token 的例外。

### Current Situation

- 服务端仓 `DNF-JP-86-Server`（主干为 `origin/main`）：
  - 启动器认证接口由 `Dfo.Server.HttpApi` 提供：`GET /api/launcher/v1/bootstrap`、`POST /api/launcher/v1/register`、`POST /api/launcher/v1/login`，挂在 `LauncherAuth:ListenUrl` 监听面上。
  - `CredentialTransportGateMiddleware` 要求凭据请求必须走 HTTPS 或来自 loopback。
  - GM 后台 `/api/gm/v1/*` 在独立的 `GmWeb:ListenUrl` 监听面上，其中 `server-info` 已能算出 `pvfSha256`。
  - 配置加载顺序为：`appsettings.json` → `appsettings.{env}.json` → 环境变量（见 `Dfo.Server.Host/ServerConfiguration.cs`）。
- 服务端 issue Gloria-GK-406/DNF-JP-86-Server#304 记录的是旧方案：`/internal/v1/status`、网关专用端口、保留 v1 路径。需要按本契约的方案更新。
- 启动器仓 `DNF-JP-86-Launcher`（分支 `claude/project-thread-550fso`）：
  - 网关已完成。网关只写死了状态路径，即 `GameServerRoutes.Status = "internal/v1/status"`；注册和登录的路径取自状态接口返回的 `login` 字段。
  - mock 服务端实现的是旧路径，接口约定见 `Document/GameServer-Interface.md`。
  - 联网版启动器（Blazor Hybrid）位于 `Launcher/Dfo.Launcher`，启动参数的拼装在其中的 `Launching/GameLauncher.cs`。
- 旧版单机启动器（WPF，直连 `/api/launcher/v1`）在启动器仓的 `main` 分支上，作为功能对照。

## Goal

服务端在 `/api/gate/v1/` 下提供网关和单机启动器共用的 status、register、login 三个接口，凭 token 访问（token 来自环境变量或配置文件，环境变量优先），并退役 `/api/launcher/v1/*`。启动器仓的网关、mock 与接口约定同步到新路径。新建一个独立的单机启动器项目：直连 gate API，token 配在 `Launcher.ini`，功能与旧版单机启动器一致，不做任何版本或更新判断。做完后可以进入联调。

## Scope

### In

- **服务端仓**：
  - gate API：`GET /api/gate/v1/status`、`POST /api/gate/v1/register`、`POST /api/gate/v1/login`。
  - token 认证：环境变量优先于配置文件；常量时间比较；按 IP 限制认证失败次数。
  - 凭据传输限制对带有效 token 的请求放行；只有带有效 token 的请求才采信 `X-Forwarded-For`。
  - 状态字段按接口约定提供；服务端未就绪时返回 503；按执行模型规范标注路由，并补规格附录 B。
  - 删除 `/api/launcher/v1/*`，同步更新现行的文档与配置说明。
  - 仍在使用旧接口的调用方一律迁到 gate API，测试用 token 在运行时生成。调用方包括：
    - `Tool/GameplayLoad`；
    - `Tool/WireSmoke` 及其说明；
    - 测试支撑代码与集成测试；
    - 仍在使用的任务脚本。
  - 补充测试。
  - 更新 issue #304。
- **启动器仓——约定同步**：
  - 网关的状态路径改为 `api/gate/v1/status`；
  - mock 服务端改为实现 gate API，包括 token 校验与两种 401；
  - 调整相关测试；
  - 更新接口约定文档和设计稿；
  - 确认 e2e 环境脚本在新路径下仍能起好环境。
- **启动器仓——共享启动库**：把启动游戏的参数拼装抽成独立类库，供联网版和单机版共用；联网版行为不变。
- **启动器仓——单机启动器**：
  - 新建独立项目 `Launcher/Dfo.Launcher.Standalone`，界面以新版启动器为底复制改造。
  - 直连 gate API：从 `Launcher.ini` 读取服务端地址和 token；区分 token 错误与账号密码错误。
  - 功能与旧版单机启动器一致：服务器状态、登录、注册、记住账号、开始游戏、游戏启动后的行为。
  - 不包含更新、自更新、资讯、更新日志、修复。
  - exe 名、单实例互斥体、WebView2 用户数据目录、设置文件名都与联网版错开。
  - 补充测试。

### Out

- 网关与真实服务端的联调，以及单机启动器与真实服务端的联调（用户说"后续我们就可以做联调了"）。
- 推送、创建 PR、合并（两个仓库都包括）。
- 一键启动包自动生成并写入 token。
- 在网关侧按玩家 IP 给登录加限流。
- 注册开关、在线人数统计。
- HTTPS 证书的部署。

## Root Intent Coverage

| Intent ID | Source anchor and material intent | Disposition | Contract location or distinct active owner / authority | Rationale and evidence |
|---|---|---|---|---|
| RI-1 | "token配置……环境变量或者配置文件都可以。并且环境变量优先" | in_scope | SC-1 | — |
| RI-2 | "和登录，网关相关的功能聚合到同一个路径下……/api/gate/xxxx"，"status那个也弄到gate下的路径" | in_scope | SC-1、SC-2 | — |
| RI-3 | "不要弄只对网关开放的端口……网关专用的必须用token授权才能访问" | in_scope | SC-1、SC-2、SC-3 | — |
| RI-4 | "先将和网关约定的gate api完成"：网关一侧的约定同步 | in_scope | SC-6 | 网关写死了状态路径，不同步就无法联调 |
| RI-5 | "退役掉不再需要的老登录api"；"旧版启动器不在兼容" | in_scope | SC-4 | — |
| RI-6 | "完成单机登录器的功能实现"：直连 gate API，ini 配 token，不做版本判断，"和之前版本的单机启动器应该是一致的" | in_scope | SC-8 | — |
| RI-7 | "单机版本给予新版启动器不过写一份独立的项目……最开始就隔离开" | in_scope | SC-7、SC-8，以及 Constraints | 共用范围仅限协议层，这一点用户已在对话中认可 |
| RI-8 | "后续我们就可以做联调了" | not_applicable | Scope Out 第 1 条 | 用户把联调放在本任务之后 |
| RI-9 | issue #304 的方案已被新裁定取代 | in_scope | SC-9 | issue 是服务端仓实现的入口，需要与裁定一致 |
| RI-10 | 服务端仓 `AGENTS.md` 与 `Document/FeatureDevelopment.md` 的新功能流程（worktree、功能分支、用户测试后才能建 PR、不改版本号） | in_scope | Constraints | 仓库政策。本任务只执行到"自动验证通过的功能分支"；流程中的用户实机测试与建 PR 在联调时完成（见 Assumptions） |
| RI-11 | 启动器仓 `AGENTS.md`、用户的界面偏好（不放解释性文字）、不提交任何秘密 | in_scope | Constraints | 仓库政策与用户反馈 |

## Constraints

- 执行顺序按用户的安排：先完成服务端 gate API 并退役旧接口，同时同步启动器仓的约定；然后做单机启动器。
- 启动器仓的任务分支从 `claude/project-thread-550fso` 切出，因为 `main` 上只有旧版 WPF 启动器。
- **服务端改动**按服务端仓的新功能流程进行：从最新 `origin/main` 建 worktree 和功能分支；不修改版本号；自动测试使用隔离数据库；遵守分层规则与警告即错误；新路由按执行模型规范标注，并补规格附录 B。
- 服务端功能 PR 必须等用户实机测试通过后才能创建，所以不在本任务内。本任务交付的是"自动验证通过的功能分支"。
- token 不能进入任何仓库，包括服务端配置、`Launcher.ini` 示例和测试固定值；测试中的 token 在运行时生成。
- 单机启动器不引用联网版启动器项目，也不引用 `Dfo.Launcher.Updates`。两个启动器只共用 `Dfo.Launcher.Contracts` 和共享启动库。
- 联网版启动器、网关的现有行为不得被破坏，现有测试全部通过。
- 界面不放解释性文字、不编造示例值；文档用中文写，放在 `Document/`。

## Success Conditions

| ID | Observable condition | Required evidence |
|---|---|---|
| SC-1 | 服务端 `GET /api/gate/v1/status` 返回的字段与接口约定一致。没带 token 或 token 错误时返回 401 `unauthorized`；服务端未就绪时返回 503；没有配置 token 时 gate 接口不可用。token 可以来自配置文件，也可以来自环境变量，两者同时存在时以环境变量为准 | 服务端自动测试（含环境变量覆盖配置文件的用例） |
| SC-2 | `POST /api/gate/v1/register` 和 `/login` 的请求与响应和原 v1 一致，凭 token 访问；带有效 token 时，非 loopback 的 HTTP 请求不再被拒；只有 token 有效时才采信 `X-Forwarded-For` | 服务端自动测试 |
| SC-3 | 同一 IP 的 token 认证失败次数超过阈值后被限流 | 服务端自动测试 |
| SC-4 | `/api/launcher/v1/*` 已删除，访问返回 404。生产代码、测试、`Tool/` 和现行说明文档中没有对旧路径的引用。历史产出与证据记录不改写，包括测试结果文件、验收与部署记录、其他任务的过程资料 | 测试；按上述范围的搜索结果，附排除清单；`Tool/GameplayLoad` 和 `Tool/WireSmoke` 在新路径下实际跑通的记录 |
| SC-5 | 服务端解决方案构建通过、测试全部通过；规格附录 B 已补 | 构建与测试输出，文档 diff |
| SC-6 | 启动器仓：网关使用 `api/gate/v1/status`，mock 服务端实现 gate API（含 token 与两种 401），接口约定文档与设计稿已更新；e2e 环境脚本能起好环境，网关 `status` 为 ready，经网关能登录 | 启动器仓的测试输出；环境脚本实测记录 |
| SC-7 | 共享启动库已抽出，联网版启动器的启动参数与行为不变 | 现有测试和新增测试全部通过 |
| SC-8 | 单机启动器项目可以构建运行，具体包括：<br>- 从 `Launcher.ini` 读取地址和 token，直连 gate API；<br>- 显示服务器状态；<br>- 注册、登录、记住账号、开始游戏、游戏启动后的行为都可用；<br>- token 错误与账号密码错误提示不同；<br>- 没有任何更新、资讯类功能；<br>- 标识与联网版不冲突 | 单元与组件测试；对 mock 服务端加假 `DNF.exe` 的实际运行记录（截图或 DOM 检查） |
| SC-9 | issue #304 已更新为本契约的方案：gate 路径；token 环境变量优先；不设专用端口；删除 v1；单机直连；实现后的 API 分布表（GM web 与 gate 各自的调用方） | issue 链接与正文 |

## Authorization

| Capability | Evidence | Authorized scope |
|---|---|---|
| task | 用户："按顺序就是先将和网关约定的gate api完成，退役掉不再需要的老登录api。完成单机登录器的功能实现。……没有就先写一个任务契约等待"；契约写好后用户："开始任务吧"（2026-11-09） | Scope In 的全部内容，包括独立评审、路由、在两个仓库建 worktree 或任务分支、实现、本地检查点提交、更新 issue #304 |

## Requires Confirmation

- 推送、创建 PR、合并（两个仓库都包括）。
- 服务端用户测试中需要停止或替换用户正在运行的服务时，按服务端流程另行请求授权。

## Assumptions

- 状态接口中 `registration` 固定为 `true`，`online` 不报告（字段可选），与 issue #304 的第一版一致。
- 单机启动器的界面以新版启动器为底，去掉只在联网模式才有意义的区域（资讯、更新日志、更新进度、修复、自更新横幅）；可执行文件名暂定为 `DfoLauncherLocal.exe`。
- 单机启动器在游戏启动后关闭窗口，与旧版一致（旧版见 `main` 分支 `Launcher/Dfo.Launcher/MainWindow.xaml.cs`）。
- 单机启动器的服务端地址沿用旧版规则（`main` 分支 `LauncherConfiguration.cs`）：https 接受任意地址，http 仅限 loopback。
- 服务端功能流程要求的"用户实机测试"，计划在后续联调时用单机启动器或网关来完成，之后再创建服务端 PR。
