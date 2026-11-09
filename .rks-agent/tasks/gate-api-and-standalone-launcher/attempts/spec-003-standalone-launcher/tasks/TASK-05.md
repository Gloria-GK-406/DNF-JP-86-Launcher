# TASK-05 — 单机版文档与实际运行验收

## Task Unit Contract

- Revision: 1
- **交付内容**：
  - 文档 `Document/StandaloneLauncher.md`；
  - README 项目表加入共享库与单机版；
  - 一次可重复执行的实际运行，作为 AC-007 的证据：mock 服务端 + 自包含发布的假游戏 + 自包含发布的单机版。运行脚本与记录放在本子目录 `evidence/task-05/`。
- **对应条目**：Plan TASK-05 行与"AC-007 的运行方式"；Spec RQ-011、AC-007、AC-008（文档部分）。
- **Owned boundary**：
  - `Document/StandaloneLauncher.md`、`README.md`；
  - 本子目录 `evidence/task-05/`（运行脚本、截图、DOM 状态、运行记录）。
  - 不改任何 `Launcher/` 代码与 `Tool/e2e`。如果运行中发现单机版缺陷，按 Blocker 返回，由控制者另行安排修复。
- **Required checks**：
  - 运行脚本退出码为 0；
  - 运行记录逐项满足 AC-007；
  - evidence 中搜不到本次运行用到的 token；
  - 运行结束后，自己启动的进程都已结束，并做过身份核对。
- **Dependencies**：TASK-04（已提交）。
- **Result review**：required。理由：AC-007 是单机版唯一的端到端证据，文档又是部署和覆盖旧版的直接依据；运行或文档写错，任何单元测试都发现不了。

## Detailed Plan

工作目录：`E:\Project\DNF\DNF-JP-86-Launcher`。所有临时产物放在会话 scratchpad，或 `artifacts/standalone-e2e/`（`artifacts/` 已被 git 忽略）。

### 1. 文档 `Document/StandaloneLauncher.md`（中文，按 Spec RQ-011 逐条写）

- 用途：直连服务端 gate API 的单机启动器，不需要网关和 CDN。
- 构建与发布：
  - `dotnet publish Launcher/Dfo.Launcher.Standalone -c Release -r win-x64 --self-contained true -o <目录>`；
  - 产物清单：`DfoLauncherLocal.exe`、`wwwroot/`、运行时文件、`Launcher.ini.example`。
- 部署：
  - 产物放进游戏目录，与 `DNF.exe` 同级；
  - 需要安装 WebView2 运行时；
  - 自包含发布会把 .NET 运行时文件放进游戏目录，同目录下其他依赖框架的 .NET 程序会受影响。
- `Launcher.ini`：
  - 格式与规则：BaseUrl 要求 https 任意地址，或 http 仅限 loopback，且不带路径；Token 至少 32 位可打印 ASCII 字符；
  - 配置错误时的提示。
- token：
  - 从服务端配置的 `LauncherAuth:GateToken` 获取，见服务端仓 `Document/GateApi.md`；
  - token 等同凭据，持有者可以绕过网关直接调用 gate，只发给信任的单机用户；
  - 服务端换 token 后，需要同步改 ini。
- 部署边界：
  - 单机版与联网版不部署在同一个游戏目录；两者都读 `Launcher.ini`，但内容不兼容；
  - 单实例互斥体、WebView2 数据目录（`%LOCALAPPDATA%\DfoLauncherLocal\WebView2`）、偏好文件（`Launcher.local.preferences.json`）都与联网版分开。
- 覆盖旧版单机启动器：
  - 删除清单以旧版发布产物的 `Dfo.Launcher.deps.json` 为准，列出旧启动器自带的文件；做法上先删除这些文件，再拷入新产物；
  - 旧的 `Launcher.ini` 必须改写成带 `Token` 的新格式，不能原样保留；
  - 旧版的 `Launcher.preferences.json` 不会被新版读取，可以删除。
- 与联网版的差异：没有资讯、更新、自更新、修复和设置；游戏启动后关闭窗口；登录流程是先本地登录，开始游戏时再联网登录。
- 状态提示对照表：胶囊文字与提示，照抄 Spec RQ-006。

README 的项目表加入 `Dfo.Launcher.Launching`（共享启动库）与 `Dfo.Launcher.Standalone`（单机启动器）各一行，并链接到上述文档。

### 2. 运行脚本 `evidence/task-05/Run-StandaloneAcceptance.ps1`（PowerShell 5.1）

脚本依次完成以下步骤：

1. **准备临时游戏目录** `<tmp>/game`。
2. **自包含发布单机版**到 `<tmp>/publish`。
3. **发布假游戏**：`dotnet publish Launcher/Dfo.Launcher.FakeGame -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o <tmp>/fake`，得到 `DNF.exe`。
4. **启动 mock 服务端**：用 `dotnet run --project Launcher/Dfo.Launcher.Mocks -- gameserver --port 0 --pvf <64 位 0>`，或先构建再直接运行它的 dll。token 经环境变量 `DFO_MOCK_SERVER_TOKEN` 传入，token 在运行时随机生成，长度 ≥ 43。从输出中读取 `listening:` 后面的地址。记录 PID、创建时间、路径。
5. **覆盖部署**：
   - 先在 `<tmp>/game` 放入旧版单机启动器文件。从 `E:\Project\DNF\DNFClient-OneKey` 只读复制该目录 `Dfo.Launcher.deps.json` 列出的、旧启动器自带的文件，外加 `Dfo.Launcher.exe`、`*.runtimeconfig.json`，用来模拟旧环境。如果 OneKey 中没有这些文件，就从 `main` 分支的 worktree 按旧版方式自包含发布，并写入记录。
   - 再放入假 `DNF.exe`。
   - 然后按文档"先删旧文件、再拷新产物"的步骤部署单机版。
   - 写入 `Launcher.ini`，内容为 mock 的地址和 token。
6. **启动单机版**，带上进程级环境变量：
   - `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=<空闲端口>`；
   - `WEBVIEW2_USER_DATA_FOLDER=<tmp>/webview2`，避免使用真实的 `%LOCALAPPDATA%` 目录。

   记录 PID、创建时间、路径。
7. **用 `Tool/e2e/launcher_cdp.py --port <端口>` 驱动界面**：
   - `wait-page`，再用 `state` 或 `eval` 读取胶囊文字，应为 `服务器正常`。截图。
   - 进入注册表单，填写账号、密码、确认密码，注册。断言提示为 `账号注册成功，请登录。`。
   - 登录（勾选记住），点"开始游戏"。
   - 等待 `<tmp>/game/fake-dnf-launch.json` 出现，读取参数并断言：A21 格式，35 个槽位，第 2、3 槽为 mock 的 channel，mId 为 6 位，ticket 为 32 位十六进制。
   - 断言单机版进程在 10 秒内退出（关窗）。
   - 断言 `<tmp>/game/Launcher.local.preferences.json` 存在并含该账号。
8. **结束假游戏**：写入 `<tmp>/game/fake-dnf.stop`，等它退出；核对 PID、创建时间和路径后确认它已不在。
9. **token 错误场景**：把 `Launcher.ini` 中的 Token 改成另一个随机值，再次启动单机版（重复第 6 步）。用 CDP 断言胶囊为 `token 错误`、提示为 `Launcher.ini 中的 Token 与服务端不一致`，截图。然后关闭单机版：优先用 CDP 点关闭按钮，不行再结束已核对身份的进程。
10. **收尾**：结束 mock 服务端（核对身份）。在 `evidence/task-05/` 写出运行记录 `run.md`、截图、DOM 状态 JSON。所有输出中的 token 都要替换为 `***`。最后在 evidence 中搜索两个 token 值，确认搜不到。
11. **进程纪律**：只结束脚本自己启动、并按 PID、创建时间、路径核对过的进程；不按进程名批量结束；不碰用户的 `Dfo.Server.Host`、msedge 等任何进程。参见启动器仓 `Tool/e2e/Stop-LocalEnvironment.ps1` 的核对做法。

`launcher_cdp.py` 依赖 Python 的 `websocket-client`。若本机缺少该依赖，写 Blocker 返回，不自行安装。

### 3. Result

写明：文档的各节对应哪条 RQ-011；运行命令与退出码；`run.md` 的结论；截图文件名；token 搜索结果；进程收尾记录。

## Result

- **Outcome:** done（第 1 轮，未提交；Result review 为 required，待控制者派评审）
- **执行轮次与改动范围**：工作区 `task/gate-api-and-standalone-launcher`，基于 `c6417c8`。改动只有：`Document/StandaloneLauncher.md`（新增）、`README.md`（项目表）、`evidence/task-05/`（新增）。未改 `Launcher/`、`Tool/e2e`。

### Changed

- `Document/StandaloneLauncher.md`，各节与 RQ-011 的对应：
  - 第 1 节 用途 → "用途"；
  - 第 2 节 构建与发布（命令与产物清单）→ "构建与发布命令"；
  - 第 3 节 部署（游戏目录与 `DNF.exe` 同级、WebView2 运行时、自包含运行时文件对同目录框架依赖程序的影响）→ "部署位置"、"WebView2 运行时要求"、Plan CH-1 的文档补充；
  - 第 4 节 Launcher.ini（格式、BaseUrl/Token 规则、7 类配置错误提示原文）→ "`Launcher.ini` 格式与规则"；
  - 第 5 节 token（来自 `LauncherAuth:GateToken`、等同凭据、只发给信任的单机用户、换 token 后改 ini、不经代理）→ "token 从服务端获取、等同凭据"、"token 的分发等于让持有者绕过网关"；
  - 第 6 节 覆盖旧版单机启动器（删除清单以旧版 `Dfo.Launcher.deps.json` 为准，可直接执行的 PowerShell 删除脚本，先删后拷，旧 ini 必须改写，旧 `Launcher.preferences.json` 可删）+ 附录（一键启动包旧版 400 个文件名）→ "覆盖旧版…列出文件名"、Plan N-5；
  - 第 7 节 部署边界（不与联网版同目录、ini 不兼容、互斥体/WebView2 目录/偏好文件对照表）→ "部署边界"；
  - 第 8 节 与联网版的差异；第 9 节 状态提示对照（RQ-006 胶囊与提示原文、RQ-007 账号错误映射）。
- `README.md`：项目表加入 `Dfo.Launcher.Standalone`（链接到文档）与 `Dfo.Launcher.Launching` 两行；`*.Tests` 行补上单机版与共享库。
- `evidence/task-05/Run-StandaloneAcceptance.ps1`：AC-007 的可重复运行脚本（PowerShell 5.1，UTF-8 BOM）。

### Why

- 删除清单除 deps.json 列出的 240 个文件与 4 个启动器文件外，还包括 13 个语言目录中与这些程序集同名的 `*.resources.dll`（156 个）：一键启动包里旧版发布产物带着这些 WPF 语言资源，但 deps.json 不列出它们。规则仍由 deps.json 推出（只删与 deps.json 程序集同名的资源），不按目录整体删除。
- 运行脚本的覆盖部署步骤直接从文档第 6 节取出 PowerShell 脚本原文执行（只替换 `$game` 一行），保证"按文档部署"与文档一致，文档脚本改坏会让 D-2 失败。
- 截图用 JPEG（每张约 200 KB）；首轮 PNG 每张约 1.4 MB，证据目录会进提交。
- 证据中 ticket 也隐去（只保留"32 位十六进制"），偏好文件的密码写成 `***`，依据仓库 AGENTS.md"不提交密码、票据、Launcher.ini 或 preferences.json"。

### Checks

- 运行命令：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File .rks-agent\tasks\gate-api-and-standalone-launcher\attempts\spec-003-standalone-launcher\evidence\task-05\Run-StandaloneAcceptance.ps1`，**退出码 0**（2026-11-09T07:11:38Z–07:12:00Z）。此前一轮带 `-KeepTemp` 的调试运行同样退出码 0，之后改了截图格式和删除步骤取自文档原文，证据以最后一轮为准。
- `run.md` 结论：22 项检查全部通过，逐项对应 AC-007：
  - 覆盖部署：从 `DNFClient-OneKey` 只读复制旧版 400 个文件（D-1）；执行文档脚本删除 400 个，残留 0，DNF.exe 与 Launcher.ini 保留（D-2）；拷入新产物 450 个后旧版独有的 5 个文件（`Dfo.Launcher.*`）均不在（D-3）；
  - 服务器正常（R-1，胶囊/标题均为 `服务器正常`）；注册成功提示 `账号注册成功，请登录。`（R-3）；本地登录并记住（R-4）；
  - 点开始游戏 635 ms 后出现 `fake-dnf-launch.json`（R-5），643 ms 后单机版退出、退出码 0（R-6）；
  - 参数为 A21 格式：35 槽，第 2、3 槽 `127.0.0.1:17001`（mock 的 channel），mId `100001`（6 位，即本次注册账号），ticket 32 位十六进制；mock 记录本账号注册 201、登录 200 各 1 次且 Bearer 正确（R-7）；
  - `Launcher.local.preferences.json` 含该账号，未写旧文件名（R-8）；
  - token 改错后胶囊 `token 错误`、提示 `Launcher.ini 中的 Token 与服务端不一致`、开始游戏禁用（T-1），点关闭按钮后退出（T-2）；
  - WebView2 用户数据在临时目录（R-2），真实的 `%LOCALAPPDATA%\DfoLauncherLocal` 运行前后都不存在（C-3）。
- 截图：`01-ready.jpg`、`02-registered.jpg`、`03-signed-in.jpg`、`04-token-error.jpg`；DOM 状态：`dom-01-ready.json`～`dom-04-token-error.json`。
- token 搜索：脚本在进程内按字节搜索 evidence 全部 16 个文件中的本次 token、错误 token 和密码，命中 0（写在 `run.md` 末尾）；之后又用正则 `[A-Za-z0-9+/]{43}=` 搜索 evidence 中的 json/md/txt，命中 0。token 只在运行时生成，经环境变量传给 mock、写入临时目录的 `Launcher.ini`，临时目录已删除。
- 进程收尾（`processes.json`）：mock 服务端 PID 4168 按 PID、创建时间、可执行文件核对后 Kill；单机版第 1 次 PID 52480 开始游戏后自行退出；假游戏 PID 33280 写 `fake-dnf.stop` 后自行退出；单机版第 2 次 PID 53652 点关闭按钮后自行退出。四者均已确认不在（C-1）；用户数据目录在临时目录下的 WebView2 进程与可执行文件在临时目录下的进程均为 0（C-2）。未按进程名结束任何进程，未触碰其他进程。发布使用 `--disable-build-servers -nodeReuse:false`，运行后没有残留的 MSBuild、VBCSCompiler、testhost 进程。
- 临时文件：`artifacts/standalone-e2e/` 已删除；`DNFClient-OneKey` 只读取。
- 另跑 AC-008 的构建与测试：`dotnet build DNF-JP-86-Launcher.slnx -c Release` 0 警告 0 错误；`dotnet test … -c Release --no-build` 全部通过（Launching.Tests 13、Tests 150、Gateway.Tests 341、Standalone.Tests 223、Updates.Tests 692）。

### Remaining

- 文档附录的 400 个文件名取自一键启动包（运行时 10.0.10）；其他版本的旧版以其 deps.json 为准，文档脚本按实际文件求清单。
- "同目录框架依赖的 .NET 程序可能无法启动"沿用 Plan CH-1 的结论写入文档，本次没有单独复现。

## Result Review

### Independent Quick Review — 第 1 轮

```yaml
kind: rks-review
verdict: approved
```

- **评审对象**：Result 第 1 轮（Contract Revision 1，无修订）；启动器仓 `c6417c8` 之上未提交的改动：`README.md`（M）、`Document/StandaloneLauncher.md`（新增）、`evidence/task-05/`（17 个文件，新增）。
- **范围与依据**：Task Unit 快审（task-unit + deliverable 准则，脚本按 code 准则只看明显缺陷）。依据 spec.md RQ-006、RQ-011、AC-007；plan.md "AC-007 的运行方式"；`Launcher/Dfo.Launcher.Standalone` 现有代码；服务端仓 `Document/GateApi.md`。未重跑运行，未启动任何进程。

#### 核对结果

1. **文档覆盖 RQ-011**：用途（§1）、构建与发布命令（§2）、部署位置（§3）、ini 格式与规则（§4）、token 来源与等同凭据（§5）、WebView2 要求（§3）、部署边界（§7）、覆盖旧版先删后拷并列出文件名（§6 + 附录）、token 分发等于绕过网关（§5）、与联网版差异（§8）逐项都有。README 项目表加了两行，`*.Tests` 行同步。
2. **文档与代码一致**：
   - ini 规则、7 类提示原文与 `StandaloneConfigurationParser`/`StandaloneConfigurationSource` 一致（Ordinal 区分大小写、`?#@\` 原文拒绝、路径只能为空或 `/`、Token ≥32 且 0x21–0x7E）。
   - 标识对照表与 `StandaloneIdentity`、联网版 `SingleInstance`/`App.xaml.cs`/`LauncherPreferencesStore` 一致。"任一方拿到对方的文件都会报配置错误"由联网版 `LauncherConfigurationParser`（只接受 `BaseUrl` 键）证实。
   - 胶囊文字与提示和 `StandaloneShell` 常量、RQ-006 原文一致；WebView2 缺失时弹窗后 `Shutdown(1)` 与 §3 一致。
   - `LauncherAuth:GateToken`、`LauncherAuth__GateToken`、网关与单机共用 token、HTTPS 一节与 `GateApi.md` 一致。
3. **删除清单安全性**：
   - 用 §6 同一规则对 `DNFClient-OneKey` 的 deps.json 只读求出 244 个顶层文件，与纯游戏目录 `DNFClient`、`DNFClient-A21-debug`、`DNFClient-A21-upstream` 比对，撞名的只有 `Dfo.Launcher.*`，没有任何游戏文件。三个目录都没有类似语言目录的子目录。语言目录只删同名 `*.resources.dll`，目录为空才删除。deps.json 不存在时脚本只会删 4 个 `Dfo.Launcher.*` 文件。
   - 新产物（Release win-x64 输出，446 个文件）拷入 `DNFClient-A21-debug` 时，只覆盖 `Launcher.ini.example`。
   - `DNF.exe`、`Launcher.ini` 不在清单内，D-2 实测保留。
4. **运行证据对 AC-007**：
   - mock 与 FakeGame 组成游戏目录，token 运行时生成（44 位）：满足。
   - 服务器正常（R-1）→ 注册（R-3）→ 登录（R-4）→ 开始游戏 → 假游戏记录参数（R-5、R-7）→ 关窗（R-6）：满足。
   - token 改错后显示 token 错误（T-1）：满足。
   - 覆盖部署：从 OneKey 只读复制 400 个旧文件，原文执行文档脚本，再启动并显示服务器正常（D-1～D-3、R-1）：满足。
   - DOM 与截图都有记录；只结束核实过身份的进程（C-1）：满足。
   - 交叉印证：`dom-01`/`dom-04` 与 `01-ready.jpg`/`04-token-error.jpg` 画面一致。04 显示上次记住的账号卡，印证 R-8。`mock-requests.json` 中 register 201、login 200 各一次，loginId 与账号卡一致。`fake-dnf-launch` 中 pid 33280、启动时间 07:11:57.27 与 `processes.json` 一致，且晚于 mock 记录的 login 时间 07:11:57.00。channel `127.0.0.1:17001` 与脚本的 `--channel-port 17001` 一致。mId `100001` 与 mock 初值 `nextMId = 100001` 一致。
5. **安全**：
   - 自行用正则在 evidence 的文本文件中搜索 `[A-Za-z0-9+/_=-]{32,}`，命中只有变量名 `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`；搜索 32 位十六进制，命中 0。四张 jpg 按字节搜索两种模式，命中 0。没有 Bearer 值、密码或 ticket 原文。
   - 结束进程只有一条路径：`Stop-OwnedProcess` → `Open-E2eVerifiedProcess`（核对 PID、创建时间、映像路径）→ `Kill()`。`Select-E2eStopTargets` 与 WebView2 的查询只用于计数和断言，不结束进程。`processes.json` 中 4 个进程记录完整：只有 mock 为 `killed-after-verify`，其余都是自行退出，`gone` 均为 true。
   - `OldLauncherSource` 只作为 `Copy-Item` 的源和 `ReadAllText` 的对象，没有写入 OneKey。临时根目录限定在 `artifacts/` 下并带标记文件才删除，`artifacts/standalone-e2e` 已不存在。
6. **偏离**：以下各项都合理：
   - 删除清单额外包含 156 个语言资源文件，仍由 deps.json 程序集名推出；
   - 部署步骤原文执行文档脚本，让文档写错时运行失败，做法更强；
   - 截图改用 JPEG，减小提交体积；
   - 隐去 ticket 与密码，依据仓库 AGENTS.md；
   - 旧 `Launcher.ini` 按旧格式合成而非复制真实文件；mock 发布成 exe 并显式传 channel 参数，plan 允许"先构建再直接运行"。
7. **范围**：`git status` 只显示 `README.md`、`Document/StandaloneLauncher.md` 与本 attempt 子目录。`Launcher/`、`Tool/` 无改动。

#### 发现（均不阻断）

- **N-1（低）**：文档 §9 写"非就绪时带'重试'"，但 `ActionBar` 在 `Checking` 时不带重试。表中"检查中"一行的提示为"无"，基本自洽。可改成"出错或未就绪时带'重试'"。
- **N-2（低）**：R-7 对 ticket 只核格式，没有与 mock 签发的值比对，因为 mock 不暴露已签发的 ticket。全新 mock 中只有一次 login 200，mId 精确等于 100001，时间先后也吻合，足以支撑"来自本次登录"。记为残余风险。
- **N-3（信息）**：覆盖部署的游戏目录里只有 `DNF.exe` 与 `Launcher.ini`，运行本身没有证明游戏资源能保住；这一点由上面第 3 项的撞名比对补足。
- AC-008 的构建与测试结果按 Result 所述采信，本轮未重跑，留给最终验证。

## Controller Disposition

- 快审 approved。
- N-1 由控制者修正文档第 9 节的措辞。
- N-2 记为残余风险。
- N-3 接受。
