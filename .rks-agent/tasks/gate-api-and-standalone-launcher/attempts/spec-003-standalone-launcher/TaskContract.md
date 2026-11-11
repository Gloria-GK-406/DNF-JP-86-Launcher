---
kind: rks-task-contract
revision: 2
state: ready
parent: ../../TaskContract.md
contributes_to: [SC-7, SC-8]
depends_on: []
---

# TaskContract：共享启动库与单机启动器（spec-003）

## Context

### Source Request

本子任务对应根契约 `../../TaskContract.md`（revision 4）Scope In 中的"共享启动库"和"单机启动器"两部分，即父 SC-7 与 SC-8。用户原话：

- "单机是这样的，直链 gate api，所以不需要判断版本啥的。直接就是可用。只需要在ini配一个token就行了。除此之外和之前版本的单机启动器应该是一致的。"
- "单机版本给予新版启动器不过写一份独立的项目……不如最开始就隔离开。"

用户同时认可两个启动器只共用协议层：`Dfo.Launcher.Contracts`，以及启动游戏的参数拼装。

### Current Situation

- spec-001 已封存：服务端提供 gate API。spec-002 已同步约定：`GameServerRoutes.Status` 为 `api/gate/v1/status`，并提供 mock 服务端（含 gate 各状态码模式）、`Document/GameServer-Interface.md`。
- 联网版启动器在 `Launcher/Dfo.Launcher`，技术栈为 WPF + BlazorWebView。启动参数拼装在 `Launching/GameLauncher.cs`，依赖 Contracts 中的 `LoginResponse`；测试在 `Dfo.Launcher.Tests/Launching/GameLauncherTests.cs`。联网版引用了 `Dfo.Launcher.Updates`。
- 旧版单机启动器在启动器仓 `main` 分支的 `Launcher/Dfo.Launcher`，技术栈为纯 WPF，作为功能对照：
  - 服务器状态；
  - 登录并启动；
  - 注册（确认密码、本地校验）；
  - 记住账号和密码；
  - 同目录下的 `DNF.exe`；
  - 游戏启动后关闭窗口；
  - `Launcher.ini` 只认 `BaseUrl`，http 仅限 loopback。
- `.gitignore` 目前只忽略 `Launcher.ini` 和文件名恰好为 `preferences.json` 的文件。`Launcher.preferences.json` 不会被忽略。

## Goal

1. 把启动参数拼装抽成独立的共享类库，联网版改为引用它，行为不变。
2. 新建独立项目 `Launcher/Dfo.Launcher.Standalone`，以新版启动器的界面为底：
   - 直连 gate API，服务端地址和 token 都从 `Launcher.ini` 读取；
   - 功能与旧版单机启动器一致；
   - 不包含任何版本判断、更新、自更新、资讯、更新日志、修复功能；
   - 与联网版互不干扰：exe 名、单实例互斥体、WebView2 数据目录、偏好文件名都不同。

## Scope

### In

- **共享启动库**（例如 `Launcher/Dfo.Launcher.Launching`）：迁入 `GameLauncher.cs` 中的全部类型与对应测试。联网版改为引用该库，其行为与测试结果不变。
- **单机启动器 `Launcher/Dfo.Launcher.Standalone`**：
  - 只引用 Contracts 和共享启动库；
  - 界面从新版复制后裁剪：顶栏、账号卡（登录/注册/已记住账号）、消息、底部进度区与"开始游戏"；
  - gate 客户端：Bearer、状态码分类按 `GameServer-Interface.md` 第 3.3 节；
  - 服务器状态显示：就绪、token 错误、未启用、未就绪、不可达、响应无效，各自显示不同；
  - 注册、登录（区分 token 错误与账号或密码错误）、记住账号（与旧版一致，同时保存账号和密码，保存方式沿用新版）；
  - 开始游戏，使用 exe 同目录下的 `DNF.exe`；
  - 游戏启动后关闭窗口；
  - 单实例；
  - 补测试。
- **`Launcher.ini`**：`[Launcher]` 下包含 `BaseUrl` 与 `Token`。
  - 地址规则沿用旧版：https 任意地址，http 只允许 loopback。
  - 不允许带路径（gate 的接口路径是绝对路径），只有根路径 `/` 的地址视为不带路径，可以接受。
  - token 必填，规则与服务端一致：至少 32 个可打印 ASCII 字符，不含空白。
  - 示例文件不写 token 值。
- `.gitignore` 补上单机版偏好文件与 `*.preferences.json` 的忽略规则。
- 解决方案加入新项目；README 和文档补充单机版的构建、发布与配置说明（放在 `Document/`）。

### Out

- 与真实服务端联调（后续进行）。
- 安装包、自更新、引导器。
- 联网版界面与行为的任何改动（抽库除外）。
- 一键包自动写入 token。

## Root Intent Coverage

| Intent ID | Source anchor and material intent | Disposition | Contract location or distinct active owner / authority | Rationale and evidence |
|---|---|---|---|---|
| RI-6 | 单机直连 gate、ini 配 token、不判断版本、与旧版单机一致 | in_scope | SC-2～SC-5 | — |
| RI-7 | 单机是独立项目，与联网版隔离，只共用协议层 | in_scope | SC-1、SC-6，Constraints | — |
| RI-1、RI-2、RI-3、RI-5、RI-9、RI-10 | 服务端 gate API 与流程 | preserved_upstream | 已由 spec-001 交付并封存；根契约持有 | 本子任务只消费约定 |
| RI-4 | 网关一侧的约定同步 | preserved_upstream | spec-002（根 map 第 2 行），根契约持有 | 不同的验收边界 |
| RI-8 | 联调 | not_applicable | 根契约 Scope Out | 用户把联调放在本任务之后 |
| RI-11 | 不提交秘密；界面不放解释性文字 | in_scope | Constraints、SC-6 | — |

## Constraints

- 单机版不引用 `Dfo.Launcher`（联网版）、`Dfo.Launcher.Updates`、`Dfo.Launcher.Gateway`。共享启动库只依赖 Contracts。
- 联网版、网关的现有测试全部通过。
- token 与密码不进仓库。测试使用运行时生成的 token。
- 界面不放解释性文字，不编造示例值。

## Success Conditions

| ID | Observable condition | Required evidence |
|---|---|---|
| SC-1 | 共享启动库已抽出，联网版改为引用它。原 `GameLauncherTests` 在共享库测试中通过，联网版测试全部通过 | 测试输出；项目引用图 |
| SC-2 | 单机版读取 `Launcher.ini` 中的 `BaseUrl`/`Token`，地址与 token 规则按 Scope In 执行，配置错误有明确提示 | 配置测试 |
| SC-3 | 单机版直连 gate：状态分类覆盖 200、401、429、404、503、不可达、无效响应；注册、登录成功；token 错误与账号或密码错误的提示不同 | 客户端与 Shell 测试，以 mock 服务端为对端 |
| SC-4 | 记住账号、开始游戏（同目录 `DNF.exe`，参数由共享库拼装）、游戏启动后关闭窗口都可用 | Shell 测试；实际运行记录 |
| SC-5 | 单机版不含任何更新、自更新、资讯、更新日志、修复功能 | 项目引用图；界面检查（截图或 DOM） |
| SC-6 | exe 名、互斥体、WebView2 数据目录、偏好文件名都与联网版不同；偏好文件和 `Launcher.ini` 被 git 忽略；单机版文档写明部署边界（见 Assumptions） | 代码、`git check-ignore` 结果、文档 |
| SC-7 | 单机版实际运行：以 mock 服务端加假 `DNF.exe` 为对端，完成注册、登录、开始游戏 | 截图或 DOM 检查记录；假游戏记录到的参数 |
| SC-8 | 解决方案构建零警告，全部测试通过 | 构建与测试输出 |

## Authorization

| Capability | Evidence | Authorized scope |
|---|---|---|
| task | 根契约 Authorization：用户"开始任务吧"（2026-11-09） | 本子任务 Scope In，包括在启动器任务分支上的本地提交、本地运行单机版与 mock 服务端 |

## Assumptions

- 单机版沿用新版的账号流程：先在本地登录，点"开始游戏"时才进行网络登录并启动。这是新版界面自带的流程，用户要求"以新版启动器为底"。
- 不保留"游戏启动后"设置，固定为关闭窗口。
- 不新增日志落盘，与旧版一致。
- 单实例是新版的行为，单机版保留，互斥体名改用单机前缀。
- 单机版与联网版不部署在同一个游戏目录。两者都读 `Launcher.ini`，但内容互不兼容：联网版的 `BaseUrl` 是网关地址且只认这一个键，单机版的 `BaseUrl` 是服务端地址并带 `Token`。单机版文档写明这一点。
- 单机版的两步登录流程（先本地登录，开始游戏时再网络登录），在联调时请用户确认。
