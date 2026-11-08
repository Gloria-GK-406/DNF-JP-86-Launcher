---
kind: rks-plan
spec:
  path: ./spec.md
mode: task-units
state: ready
---

# Implementation Plan: 启动器网关与更新闭环

## Planning Choice

配置了 `attention_review: on-drift`，并且后续单元的细节依赖前面单元的产物（共享契约的模型与签名规则、mock 服务端的接口形状、更新子系统的服务接口），所以按 Task Units 渐进规划。本 Plan 只定路线、共享决定与拆分。

## Approach and Shared Decisions

先定所有组件共用的契约（模型、签名、接口约定文档），再做两侧的产物：服务端一侧依次是 mock 服务端、网关、后台页面；客户端一侧依次是发布工具、更新子系统、自更新与引导器、界面接线。最后搭环境，写 e2e 流程并实际跑完。

**项目布局**：全部新增 .NET 项目放在 `Launcher/` 下，共用 `Launcher/Directory.Build.props` 与 `Directory.Packages.props`（警告即错误、中央包管理），不依赖 Windows 的项目在 csproj 中把 TFM 覆盖为 `net10.0`。设计稿第 11 节写的是 `Tool/Dfo.ReleaseTool`，实际放 `Launcher/Dfo.ReleaseTool`，以便共用构建配置；这一偏差记入设计稿。所有项目都加入根目录的 `DNF-JP-86-Launcher.slnx`。

| 项目 | 类型 / TFM | 职责 |
|---|---|---|
| `Dfo.Launcher.Contracts` | 类库 / net10.0 | 网关公开 API 模型、游戏服务端接口模型、版本文件与启动器配置模型、Ed25519 签名与校验、版本号比较 |
| `Dfo.Launcher.Updates` | 类库 / net10.0 | 网关客户端（v2）、检查更新、PVF 校验、差异、下载器、应用、路径防护、修复、自更新（下载 + 版本化目录 + `current.json`） |
| `Dfo.Launcher.Bootstrapper` | NativeAOT 可执行 / net10.0 | 游戏目录中的固定入口 `DfoLauncher.exe`，启动、确认与回退 |
| `Dfo.Launcher`（已有） | WPF + Blazor | 接入 Updates 与网关客户端，替换占位实现 |
| `Dfo.Launcher.Gateway` | ASP.NET Core / net10.0 | 公开 API、管理 API、后台页面（静态资源）、SQLite、轮询 |
| `Dfo.ReleaseTool` | 控制台 / net10.0 | 密钥生成、内容发布、启动器发布 |
| `Dfo.Launcher.Mocks` | 类库 + 控制台 / net10.0 | mock 游戏服务端（测试中进程内托管，也可作为独立进程）、mock CDN、假 `DNF.exe` |
| 测试 | xunit | `Dfo.Launcher.Updates.Tests`（Contracts、Updates、ReleaseTool、引导器逻辑）、`Dfo.Launcher.Gateway.Tests`、已有 `Dfo.Launcher.Tests`（界面） |

**共享决定**（多个单元依赖，现在定死）：

- **BD-001 签名**：用 Ed25519（BouncyCastle.Cryptography，纯托管）。签名输入是：把文档解析成 JSON 节点，去掉顶层 `signature` 属性，按原属性顺序紧凑序列化成 UTF-8 字节。签名者与校验者用同一段代码。这样空白不影响结果，而任何字段的增删改都会让签名失效。公钥与签名都用 base64 表示原始字节。
- **BD-002 信任根**：启动器的公钥由 MSBuild 属性 `LauncherSigningPublicKey` 在构建时嵌入程序集元数据；没有这个属性时更新服务拒绝一切更新。测试信任根只在测试项目和 e2e 环境脚本的构建命令中传入。网关的公钥来自网关配置。
- **BD-003 压缩**：zstd 用 ZstdSharp.Port（纯托管）。对象路径是 `objects/<sha256 前两位>/<sha256>`。发布工具只在压缩后至少小 5% 时才存压缩版并写 `zsize`。
- **BD-004 游戏服务端接口**：路径、认证与负载都以 Spec RQ-001 的约定文档为准。网关转发注册和登录时，带上绑定的 Bearer token 和 `X-Forwarded-For`。
- **BD-005 网关接口与存储**：
  - 公开 API 在 `/api/launcher/v2/*`，管理 API 在 `/admin/api/*`（Cookie 认证），后台页面在 `/admin/`。只用一个监听端口：设计稿第 4.1 节写的是"两个监听面"，这里改成按路径区分，记为偏差。
  - 存储用 SQLite（Microsoft.Data.Sqlite），直接写 ADO。
  - 后台账号密码用 PBKDF2 哈希。首次启动时，如果还没有账号，就从配置项或环境变量 `Gateway__Admin__InitialPassword` 创建；另外提供重设密码的命令行。
- **BD-006 后台页面技术**：把定稿原型的 HTML/CSS/原生 JS 移植成网关的静态页面，示例数据换成调用管理 API。这样最接近原型，也不引入前端框架。
- **BD-007 游戏目录与自更新布局**：
  - 引导器所在目录就是游戏目录，启动器位于 `launcher/app-<版本>/Dfo.Launcher.exe`。
  - 引导器用 `--game-dir <目录>` 拉起启动器。启动器不是由引导器拉起时（开发运行），游戏目录取自身所在目录。
  - `current.json` 形如 `{ current, previous, confirmed, attempts }`。引导器每次启动未确认的版本时把 `attempts` 加 1，已累计 2 次失败时回退到 `previous`。启动器在窗口显示并完成自检后，写 `confirmed=true`、`attempts=0`。
  - 引导器随启动器安装包一起分发。新版本确认后，如果包内的引导器与已安装的不同，就替换已安装的引导器。
- **BD-008 状态码约定**：网关拒绝登录时返回 HTTP 503，响应体为 `{code,message}`，`code` 取 `maintenance`、`server_unavailable` 或 `pvf_mismatch`。管理 API 的校验错误统一返回 400，响应体为 `{code,message,fieldErrors?}`。

## Work and Dependencies

| 编号 | 交付结果 | 覆盖 | 依赖 | 为什么单独拆 |
|---|---|---|---|---|
| T-001 | Contracts 项目（模型、签名、版本比较）+ 《游戏服务端接口约定》文档 + 测试 | RQ-001, RQ-002 | — | 其余所有单元都消费它，错了会层层传递 |
| T-002 | 发布工具：密钥生成、内容发布、启动器发布 + 测试 | RQ-020–RQ-022 | T-001 | 为更新测试与 e2e 产出真实签名产物 |
| T-003 | Mocks：mock 游戏服务端（可切换状态、记录请求）、mock CDN（Range、可删对象）、假 `DNF.exe` | RQ-050–RQ-052 | T-001 | 网关测试与 e2e 都要用 |
| T-004 | 网关核心：存储、公开 API、绑定与轮询、维护与 PVF、转发、版本、公告、活动、操作记录、管理 API 与认证 + 测试 | RQ-010–RQ-016, RQ-018 | T-001, T-003 | 后端行为边界清晰，可以完整自动化测试；体量大时拆成两个单元（公开侧 / 管理侧） |
| T-005 | 运营后台页面（移植原型）+ 浏览器验证 | RQ-017, RQ-061 | T-004 | 验证方式不同（浏览器），而且依赖管理 API 已定型 |
| T-006 | Updates 更新子系统：网关客户端、检查更新与 PVF 校验、差异、下载器、应用、路径防护、修复 + 测试 | RQ-032–RQ-037, RQ-040（信任根部分） | T-001（测试产物可借助 T-002） | 无界面的核心，可完整单测；体量大时拆成"检查与差异"和"下载与应用"两部分 |
| T-007 | 自更新与引导器：启动器安装包下载与版本化目录、`current.json`、引导器（NativeAOT）、确认与回退 + 测试 | RQ-038, RQ-039 | T-006 | 涉及进程与文件布局，风险集中，单独验证 |
| T-008 | 启动器接线：`Launcher.ini` 指向网关、状态与提示、经网关登录与启动、资讯区两个标签、更新日志、更新进度与暂停、限速设置、修复入口、自更新横幅、启动器确认；替换占位实现 + 组件测试 | RQ-030, RQ-031, RQ-041, RQ-034 的界面部分 | T-006, T-007 | 只涉及界面层，依赖服务接口已定型 |
| T-009 | 本地环境脚本、e2e 验收流程文档、实际执行与记录、设计稿进度与偏差 | RQ-053–RQ-056 | T-002–T-008 | 集成验收；执行中发现的问题回到对应单元修复 |

T-004 和 T-006 之间没有依赖，但它们写的是同一个工作区，所以按顺序执行：先做 T-001→T-002→T-003→T-004→T-005，再做 T-006→T-007→T-008，最后 T-009。T-005 也可以放到 T-008 之后，只要在 T-009 之前完成就行。

## Verification

- 每个单元自带自动化测试（Task Unit 的 Required checks）。T-005 和 T-009 另外用浏览器和真实进程取证。
- 完整结果先由独立评审对照 TaskContract 与 Spec 检查（代码、文档、页面混合标准），再做一次全新验证：干净构建、全部测试、e2e 执行记录逐条对应 SC-1 到 SC-12。

## Next Planning Boundary

下一个单元是 T-001（TASK-01）：只依赖现有代码和设计稿，现在就能做详细规划。T-004 和 T-006 等 T-001 的模型落地后再细化，看是否需要各拆成两个单元。T-007 的引导器在 NativeAOT 下的序列化与进程细节，等 T-006 的服务接口定下后再规划。
