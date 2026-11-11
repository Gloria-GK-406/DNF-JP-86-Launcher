---
kind: rks-spec
contract:
  path: ./TaskContract.md
  revision: 2
state: ready
---

# Specification：共享启动库与单机启动器

## Why and Outcome

单机场景需要一个直连服务端 gate API 的启动器。玩家在 `Launcher.ini` 中配置服务端地址和 token 后即可注册、登录、进入游戏，不需要网关、CDN 或任何更新机制。

用户要求单机版做成独立项目，与联网版隔离，两者只共用协议层（Contracts）和启动参数拼装。所以本 Spec 交付两样东西：

1. 一个共享启动库；
2. 一个以新版界面为底、功能与旧版单机一致的独立启动器。

## Definitions

- **联网版**：`Launcher/Dfo.Launcher`。
- **单机版**：新项目 `Launcher/Dfo.Launcher.Standalone`。
- **共享启动库**：新项目 `Launcher/Dfo.Launcher.Launching`。
- **游戏目录**：单机版 exe 所在的目录（`AppContext.BaseDirectory`），`DNF.exe`、`Launcher.ini` 和偏好文件都放在这里。
- **gate 约定**：启动器仓 `Document/GameServer-Interface.md`。

## Scope

**包含**：共享启动库、单机版项目与测试、`.gitignore`、解决方案、单机版文档与 README。

**不包含**：
- 联网版除"改为引用共享库"之外的任何改动；
- 安装包；
- 联调。

## Requirements

### 共享启动库

| ID | Requirement |
|---|---|
| RQ-001 | 新建类库 `Dfo.Launcher.Launching`，只引用 `Dfo.Launcher.Contracts`。<br>- 把联网版 `Launching/GameLauncher.cs` 中的全部类型原样迁入，命名空间保持 `Dfo.Launcher.Launching`。这些类型是：`GameLaunchResult`、`GameLaunchKinds`、`IGameLauncher`、`IGameProcessStarter`、`ILauncherEventLog`、`NullLauncherEventLog`、`A21LaunchArgumentBuilder`、`GameLauncher`、`SystemGameProcessStarter`。<br>- `GameLauncherTests` 迁到该库的测试项目 `Dfo.Launcher.Launching.Tests`。<br>- 联网版删除原文件，改为引用共享库；联网版的行为与全部测试不变。 |

### 单机版：项目与隔离

| ID | Requirement |
|---|---|
| RQ-002 | **项目、引用与发布**<br>- 单机版是 WPF + BlazorWebView 项目，`AssemblyName` 为 `DfoLauncherLocal`。<br>- 只引用 Contracts 和共享启动库；不引用联网版、`Dfo.Launcher.Updates`、`Dfo.Launcher.Gateway`、Mocks。<br>- 不带版本自更新、签名公钥、引导器相关配置。<br>- 发布方式：`dotnet publish -c Release -r win-x64 --self-contained true` 自包含发布，把产物放进游戏目录。这样不依赖本机的 .NET，也不会被目录中旧版启动器残留的运行时文件干扰（CH-2）。 |
| RQ-003 | **与联网版的隔离标识**<br>- 单实例互斥体：前缀为 `Local\DfoLauncherLocal-`，后接游戏目录路径的哈希，算法与联网版相同。第二个实例激活已有窗口后退出。<br>- WebView2 用户数据目录：`%LOCALAPPDATA%\DfoLauncherLocal\WebView2`。<br>- 偏好文件：`Launcher.local.preferences.json`。<br>- 以上三项由同一个单机版标识类型（例如 `StandaloneIdentity`）提供，`App` 的组装代码直接使用它，不在其他地方内联拼接。<br>- `.gitignore` 忽略单机版偏好文件和 `*.preferences.json`；`Launcher.ini` 已在忽略之列。 |

### 单机版：配置

| ID | Requirement |
|---|---|
| RQ-004 | **配置文件 `Launcher.ini`**<br>- 文件放在游戏目录，只有一个 `[Launcher]` 节，节中只有 `BaseUrl` 与 `Token` 两个键，都必填。<br>- `;`、`#` 开头的行是注释。<br>- 出现重复键、未知键、第二个节、缺键、空值都算配置错误。<br>**`BaseUrl` 的规则**<br>- 必须是绝对 URI：https 接受任意主机；http 只接受 loopback（`localhost` 或回环 IP）。<br>- 不能带 userinfo、query、fragment。<br>- 路径必须为空或只有 `/`。<br>- 规范化为以 `/` 结尾的根地址。<br>**`Token` 的规则**<br>- 去掉首尾空白后，至少 32 个字符，只允许 0x21–0x7E 的字符。<br>**错误处理**<br>- 配置错误显示配置错误状态，提示文字指出具体是哪个键有问题，不包含 token 值。<br>- 这时不发起任何网络请求，"重试"会重新读取配置。<br>**示例文件**<br>- 仓库中的 `Launcher.ini.example` 只给出 `BaseUrl` 示例，`Token` 一行写成注释占位，不含任何值；复制到输出目录。 |

### 单机版：gate 客户端

| ID | Requirement |
|---|---|
| RQ-005 | **gate 客户端（单机版内部实现）**<br>- 所有请求都带 `Authorization: Bearer <token>`，不跟随 3xx，超时 10 秒。<br>- **不使用代理**（`UseProxy = false`），一律直连 `BaseUrl`。即使系统设置了 `HTTP_PROXY` 等代理，token 和密码也不会经过代理（CH-1）。<br>- status：`GET {BaseUrl}api/gate/v1/status`。<br>- register/login：使用 status 返回的 `login` 前缀，经 `GameServerRoutes.RegisterPath/LoginPath` 拼接。<br>- 请求体、响应体使用 Contracts 中的 `CredentialsRequest`、`RegisterResponse`、`LoginResponse`、`ApiError` 与 `ContractJson.Options`。<br>- token 不得出现在任何日志、异常消息、界面文字、诊断输出，以及配置对象的 `ToString()` 中。 |
| RQ-006 | **服务器状态**<br>按 gate 约定第 3.3 节，把 status 结果映射为下列状态，顶栏的状态胶囊文字和进度区的提示如下：<br>- 200 且通过 `GameServerStatusValidator`：就绪，`服务器正常`，无提示；<br>- 401 或 429：token 错误，`token 错误`，提示 `Launcher.ini 中的 Token 与服务端不一致`；<br>- 404：未启用，`服务器不可用`，提示 `服务端未启用 gate 接口或地址不对`；<br>- 503：未就绪，`服务器不可用`，提示 `服务器暂不可用`；<br>- 连接失败或超时：不可达，`无法连接`，提示为客户端的连接错误文字；<br>- 200 但内容不合法、其他状态码或 3xx：响应无效，`服务器异常`，提示 `服务器响应无法识别`；<br>- 配置错误：`配置错误`，提示为配置错误文字。<br>**进度区**：标题用胶囊文字，详情用提示，并带"重试"，格式沿用联网版 ActionBar 中服务器状态的展示方式。<br>**刷新**：启动时检查一次；用户点重试时检查；每 60 秒自动刷新一次，与联网版相同。<br>**就绪时**：保存 status 中的 `launch`、`login`、`registration`，注册入口的可用状态随 `registration` 变化。 |

### 单机版：账号与游戏

| ID | Requirement |
|---|---|
| RQ-007 | **账号流程**（沿用新版界面的流程与文案）<br>- 登录表单：账号、密码、"记住账号和密码"。<br>- 注册表单：账号、密码、确认密码；两次密码不一致时在本地提示 `两次输入的密码不一致。`，不发请求。注册成功后回到登录表单，提示 `账号注册成功，请登录。`。<br>- 本地登录后显示账号卡，可以"切换账号"。<br>- 勾选"记住账号和密码"时，网络登录成功后保存账号与密码，保存方式沿用新版：明文 JSON，原子替换写入。下次启动时直接显示为已登录的账号卡。<br>**服务端返回的错误**<br>- `invalid_credentials`，或 400 带 fieldErrors：显示服务端给出的消息，属于账号错误，不改变服务器状态。<br>- `unauthorized`、`too_many_requests`：按 token 错误处理，服务器状态变为 token 错误，提示与 RQ-006 相同，不提示为账号或密码错误。<br>- `account_exists`：显示服务端给出的消息。<br>- `service_unavailable`（503）：服务器状态变为未就绪。<br>- 404 `not_found`：服务器状态变为未启用。<br>- 连接失败、超时：服务器状态变为不可达。<br>- 3xx、500、其他状态码、非 JSON 错误体：显示 `操作失败，请重试。`，不改变服务器状态。<br>- 以上规则对注册和登录同样适用。<br>- 不勾选"记住账号和密码"时，在网络登录成功的那一刻清除已保存的偏好，与新版相同。 |
| RQ-008 | **开始游戏**<br>- 只有服务器就绪、并且已在本地登录时，"开始游戏"才可用。<br>- 点击后执行网络登录，拿到票据后，由共享库 `GameLauncher` 按 status 的 `launch` 以 `DNF.exe` 启动，`DNF.exe` 位于游戏目录。<br>- 启动方式不受支持、票据过期、缺少 `DNF.exe`、进程启动失败时，沿用共享库给出的提示，并允许重试。<br>**游戏启动成功后**：关闭单机版窗口，与旧版一致，没有可配置项，也不等待游戏退出。 |
| RQ-009 | **界面范围**<br>- 只保留：顶栏（logo、服务器状态胶囊、最小化、关闭）、账号区、消息、底部进度区与"开始游戏"按钮。<br>- 不包含：资讯（公告与活动）、更新日志、设置页、更新、下载、暂停、修复、自更新横幅、齿轮菜单、打开游戏目录、网关维护或 PVF 不一致提示。<br>- 不加入解释性文字。<br>- 窗口尺寸、缩放、无边框、圆角、拖动、WebView2 运行时缺失检查，都沿用新版。 |
| RQ-010 | **预览模式**：保留 `--preview[=场景]`，用于不连服务端检查界面。至少提供以下场景：`ready`、`token`、`offline`、`config`。预览全部使用内存假实现：不发起网络请求，不读写真实的 `Launcher.ini` 与偏好文件，不取单实例锁。 |

### 文档与质量

| ID | Requirement |
|---|---|
| RQ-011 | **文档**：新增 `Document/StandaloneLauncher.md`，写明：<br>- 用途；<br>- 构建与发布命令；<br>- 部署位置（游戏目录，与 `DNF.exe` 同级）；<br>- `Launcher.ini` 格式与规则；<br>- token 从服务端获取、等同凭据；<br>- WebView2 运行时要求；<br>- 部署边界：单机版与联网版不部署在同一游戏目录，两者都读 `Launcher.ini`，但内容不兼容；<br>- 覆盖旧版单机启动器时，先删除旧版启动器的文件（列出文件名），再拷入新产物；<br>- token 的分发等于让持有者绕过网关直接调用 gate 接口，只发给自己信任的单机用户；<br>- 与联网版的差异。<br>README 的项目表加入共享库与单机版两项。 |
| RQ-012 | 解决方案构建零警告，全部测试通过（包括新的两个测试项目）。 |

## Acceptance Criteria

| ID | Covers | Criterion |
|---|---|---|
| AC-001 | RQ-001 | 共享库的测试项目包含原 `GameLauncherTests` 的全部用例，并全部通过。联网版不再有 `Launching/GameLauncher.cs`，对共享库有项目引用，`Dfo.Launcher.Tests` 全部通过。共享库 csproj 只引用 Contracts。 |
| AC-002 | RQ-002, RQ-003 | 单机版 csproj 的 `AssemblyName` 为 `DfoLauncherLocal`，项目引用只有 Contracts 和共享库（附 csproj 摘录）。有测试断言：互斥体名带 `DfoLauncherLocal` 前缀、WebView2 目录、偏好文件名，而且断言对象是 `App` 组装实际使用的那个标识类型（代码检查确认 `App` 中没有内联拼接）。`git check-ignore` 对单机版的偏好文件和 `Launcher.ini` 都命中。 |
| AC-003 | RQ-004 | 配置对象的 `ToString()` 不含 token。配置测试覆盖以下情况：<br>- 合法的 https 远端地址；<br>- 合法的 http loopback（含 `localhost`、`127.0.0.1`、`[::1]`）；<br>- 根路径 `/`；<br>- 非 loopback 的 http 被拒；<br>- 带路径、query、userinfo 被拒；<br>- 缺 Token、Token 过短、含空格、含非 ASCII；<br>- 未知键、重复键、第二个节；<br>- 注释行；<br>- 错误消息中不含 token 值。 |
| AC-004 | RQ-005, RQ-006 | 客户端测试以 Contracts 风格的测试服务端或 mock 服务端为对端，断言：<br>- 请求带 Bearer；<br>- 路径正确；<br>- 200、401、429、404、503、连接失败、超时、内容不合法、其他状态码各自映射到 RQ-006 的状态与文字；<br>- 不跟随 3xx；<br>- 客户端的 handler 配置为不使用代理（设置 `HTTP_PROXY` 指向一个记录请求的本地监听，断言它收不到请求）；<br>- 捕获的日志、异常与 Shell 暴露给界面的全部文字属性中没有 token。 |
| AC-005 | RQ-007, RQ-008 | Shell 测试覆盖：<br>- 注册：两次密码不一致、成功后回到登录、account_exists；<br>- 登录时 `invalid_credentials` 与 `unauthorized` 给出不同的提示，并且后者把服务器状态改为 token 错误；<br>- 记住账号：保存、恢复、取消勾选后清除；<br>- 开始游戏：调用共享库并传入 status 的 launch 与登录响应，成功后请求关闭窗口；<br>- 启动失败可以重试；<br>- 服务器未就绪时"开始游戏"不可用；<br>- 注册、登录的错误映射逐条覆盖 RQ-007（含注册遇到 token 错误、404、连接失败、500）；<br>- 配置错误时客户端零请求，重试会重新读取配置；<br>- 60 秒自动刷新（用可控时钟）。 |
| AC-006 | RQ-009, RQ-010 | 用组件测试或预览场景检查 DOM：RQ-009"不包含"清单中的每一项都不存在，包括齿轮菜单、打开游戏目录、网关维护和 PVF 提示；四个预览场景都能渲染，预览运行时游戏目录中的 `Launcher.ini` 与偏好文件不被读写。 |
| AC-007 | RQ-002, RQ-005, RQ-008 | **实际运行**：<br>- 用 mock 服务端（gate 约定）与假 `DNF.exe`（`Dfo.Launcher.FakeGame`）组成游戏目录；<br>- 写入 `Launcher.ini`，token 在运行时生成；<br>- 运行单机版，完成以下步骤：服务器状态正常、注册、登录、开始游戏、假游戏记录到参数、窗口关闭；<br>- 再把 token 改错，显示 token 错误；<br>- 另做一次覆盖部署：游戏目录预先放入旧版单机启动器的文件（从 `main` 分支按旧版方式发布，或从 `DNFClient-OneKey` 只读复制旧启动器文件），按文档覆盖部署后，单机版能正常启动并显示服务器正常；<br>- 记录方式为截图或 DOM 检查，可以通过 WebView2 远程调试或 `launcher_cdp.py`；<br>- 只停止自己启动并核实过身份的进程。 |
| AC-008 | RQ-011, RQ-012 | 文档与 README 的 diff；`dotnet build` 零警告；`dotnet test` 全部通过。 |

## Success Evidence

日志与运行记录放在本子目录的 `evidence/`，完成验证写入 `verification/`。
