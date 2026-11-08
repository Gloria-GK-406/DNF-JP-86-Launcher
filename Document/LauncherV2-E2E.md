# 启动器 V2 端到端验收流程

本文是启动器 V2（网关、更新子系统、自更新与引导器、运营后台）的书面 e2e 验收流程，对应 Spec RQ-054、AC-050。
执行者照本文逐步操作，把每一步的实际结果和证据记到任务目录 `evidence/e2e/run.md`（RQ-055）。

- 环境由 `Tool/e2e/Start-LocalEnvironment.ps1` 一键准备，`Tool/e2e/Stop-LocalEnvironment.ps1` 停止（RQ-053）。
- 网关、mock 服务端、mock CDN、游戏目录的操作和断言，用 `Tool/e2e/lib/E2eApi.ps1` 中的函数完成。
- 启动器界面用 **CDP** 驱动：通过 WebView2 远程调试端口读 DOM、点击和截图，见 1.8 节。
- 运营后台页面用 Claude 的**内置浏览器**操作（也可以手动用任意浏览器操作），见 1.9 节。
- 文件系统的断言一律比较 sha256。
- 2026-11-09 的执行记录（TASK-14）：`.rks-agent/tasks/launcher-gateway-update-loop/evidence/e2e/run.md`，截图与取证文件在同一目录。

## 0. 执行前已知的问题

| 编号 | 问题 | 影响的步骤 | 处理 |
|---|---|---|---|
| K1 | （已修复）mock 游戏服务端原先签发小写十六进制票据，而启动器拼 A21 参数时要求 `^[0-9A-F]{32}$`。TASK-13 第 2 轮已改为 `Convert.ToHexString`（大写），与真实服务端一致，并有测试固定 | A-02 | 无需处理；A-02 中核对票据为 32 位大写十六进制 |
| K2 | 本机 18080、18081 被用户的测试服务端（`E:\Project\DNF\.task-evidence\party-290-20261108\server\Dfo.Server.Host.exe`）占用，所以默认端口定为 18180–18183。不要结束那个进程 | 环境启动 | 默认端口再被占用时，启动脚本报"端口 … 已被占用"，用 `-GatewayPort` 等参数换端口。所有地址以 `env.json` 为准 |
| K3 | 坏版本会触发"回退 → 再次强制更新"的循环（TASK-09 中等用户裁定的问题） | A-13 | A-13 在第 3 次启动之前先发布修复版 1.0.3，循环就此结束；不发布修复版时的循环现象记为已知行为 |
| K4 | 服务器一直是 ready 时，启动器不重查已是最新的游戏内容（TASK-10 第 2 轮的设计）：只有启动时、开始游戏前、服务器从非 ready 变成 ready 时才重查 | 所有"网关加了新游戏版本后看启动器"的步骤 | 本文统一写成"重启启动器"（`Stop-E2eLauncher`，再 `Start-E2eLauncher`） |
| K5 | （TASK-14 发现，待裁定）同一字节数，后台按 1024 进制换算，启动器按 1000 进制换算，都标"MB"：1.0.1 的下载量后台显示 14.0 MB、启动器显示 14.7 MB；启动器安装包后台 14.1 MB、启动器横幅 14.8 MB | C-05、C-06 | 按实际记录；C-05 的"需下载 14.7 MB"在后台实际显示为 14.0 MB |

## 1. 环境

### 1.1 前置条件

- 按 `global.json` 安装的 .NET 10 SDK、Windows Desktop Runtime，以及 WebView2 运行时。
- Visual Studio（含 C++ 桌面开发工作负载），供引导器 NativeAOT 链接。
  - 脚本会把 `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer` 加进本进程的 PATH，否则 `vcvarsall` 找不到 `vswhere.exe`（TASK-09/12）。
- Windows PowerShell 5.1，用来运行脚本与 `lib` 函数。
- CDP 驱动用 Python 3 和 `websocket-client`（`pip install websocket-client`）。
- `Start-E2eLauncher` 把 WebView2 的用户数据目录设为 `<Root>\webview2`（环境变量 `WEBVIEW2_USER_DATA_FOLDER`，优先于启动器代码指定的 `%LOCALAPPDATA%\DfoLauncher\WebView2`，已实测），所以不会与本机正常使用的启动器共用 WebView2 浏览器进程，调试端口也不受它影响。

### 1.2 启动

在仓库根目录执行：

    powershell -ExecutionPolicy Bypass -File Tool\e2e\Start-LocalEnvironment.ps1 -Clean

| 参数 | 默认值 | 说明 |
|---|---|---|
| `-Root` | `artifacts\e2e` | 环境根目录，已被 git 忽略 |
| `-GatewayPort` | 18180 | 网关（公开 API 与后台共用这一个端口） |
| `-CdnPort` | 18181 | mock CDN |
| `-GameServerPort` | 18182 | mock 游戏服务端 |
| `-RoguePort` | 18183 | 冒牌网关（A-11 用，平时不启动） |
| `-Clean` | — | Root 不为空时，先执行停止脚本，再清空 Root。没加这个开关而 Root 不为空时直接报错。只清空带 `.dfo-e2e-root` 标记的目录 |
| `-ReuseBuild` | — | 与 `-Clean` 一起用：保留 `bin\`、`keys\`，跳过构建，其余全部重建。用于各轮之间快速重置（约 8 秒） |

脚本按以下顺序执行，每一步都打印耗时：

1. 把 vswhere 所在目录加进 PATH。
2. 用 `dotnet publish -c Release` 构建以下组件到 `bin\`：
   - 发布工具、mocks、假游戏、网关、e2e 签名小工具（`Tool\e2e\E2eSigner`）；
   - 两版 AOT 引导器：`-p:Version=1.0.0`、`-p:Version=1.0.1`，字节不同，用来观察"引导器随包更新"；
   - 用发布工具 `keygen` 生成测试密钥到 `keys\`；
   - 启动器 1.0.0、1.0.1：framework-dependent、win-x64，带 `-p:LauncherSigningPublicKey=<测试公钥>` 和 `-p:Version`，每个目录各放一份对应版本的 AOT `DfoLauncher.exe`；
   - 组装损坏的启动器 1.0.2：复制 1.0.1，再把 `Dfo.Launcher.exe` 换成假游戏的 `DNF.exe`，并带上 `DNF.dll`、`DNF.runtimeconfig.json`、`DNF.deps.json`。
3. 生成随机的后台密码与服务端 token，只写进 `secrets.json`。
4. 用固定种子生成假客户端 `client\v1`、`v2`、`v3`（见 1.4 节）。
5. 用发布工具把游戏内容 1.0.0、1.0.1（`--base 1.0.0`）、1.0.2（`--base 1.0.1`）和启动器 1.0.0、1.0.1、1.0.2 发布到 `cdn\`。`objectBase` 与 `url-base` 都指向 mock CDN。
6. 在后台启动 mock CDN、mock 游戏服务端（`--pvf` 为 v1 `Script.pvf` 的哈希；token 经环境变量 `DFO_MOCK_SERVER_TOKEN` 传入，不出现在命令行）、网关。
   - 网关的配置通过环境变量传入：`Gateway__DatabasePath`、`Gateway__SigningPublicKey`、`Gateway__Admin__InitialPassword`、`Gateway__PollIntervalSeconds=2`、`ASPNETCORE_URLS`。
   - 每个端口能连上之后才继续下一个。
7. 通过管理 API 初始化网关：
   - 登录；
   - 绑定服务端，名称为"本地测试"；
   - 添加游戏内容 1.0.0、启动器 1.0.0，都附带更新内容；
   - 添加公告"本地测试服开放"；
   - 添加活动"本地测试活动"：进行中，开启轮播。
8. 准备游戏目录 `game\`：
   - v1 客户端文件；
   - 引导器 1.0.0 `DfoLauncher.exe`；
   - `launcher\app-1.0.0\`，以及 `launcher\current.json`，内容为 `{1.0.0, null, true, 0}`；
   - `.dnfupdate\installed.json`，内容为 content 1.0.0 签名版本文件的原文；
   - `Launcher.ini`，`BaseUrl` 指向网关。
9. 自检，然后写出 `env.json`（`ready: true`）：
   - 网关 `status` 为 `ready`；
   - `content`、`launcher` 都是 1.0.0；
   - 游戏目录与 content 1.0.0 逐文件一致。

预期：最后打印"本地环境已就绪"，退出码 0。实测耗时：obj 中已有增量构建结果时，完整的 `-Clean` 约 35 秒；`-ReuseBuild` 约 8 秒。冷构建（首次还原 NuGet、首次 AOT）会明显更久。

任何一步失败时，脚本会打印"启动失败：…"，自动执行停止脚本，然后以退出码 1 退出。日志在 `logs\`。

### 1.3 产物与 `env.json`

后续一律以 `env.json` 为准，不要手写地址。`env.json`、`secrets.json` 是不带 BOM 的 UTF-8：在 PowerShell 5.1 中用 `Get-Content -Encoding UTF8` 读，或者直接用 `Use-E2eEnvironment`；在 Python 中用 `encoding='utf-8'` 读。常用字段：

| 字段 | 内容 |
|---|---|
| `urls.gateway` / `urls.admin` / `urls.publicApi` / `urls.adminApi` | 网关根地址、后台页面、公开 API 前缀、管理 API 前缀 |
| `urls.cdn` / `urls.objectBase` / `urls.gameServer` | mock CDN、对象前缀、mock 服务端 |
| `ports.*` | 四个端口 |
| `dirs.game` / `dirs.cdn` / `dirs.logs` / `dirs.bin` / `dirs.clients` / `dirs.webView2` | 游戏目录、CDN 根目录、日志、构建产物、假客户端源目录、`Start-E2eLauncher` 用的 WebView2 用户数据目录 |
| `files.secrets` | `secrets.json` 的位置。`env.json` 里不写明文，`secrets.json` 中有 `adminPassword`、`serverToken` |
| `files.privateKey` / `files.publicKey` | 测试签名密钥 |
| `files.installed` / `files.currentPointer` / `files.launcherIni` / `files.fakeGameLaunch` / `files.fakeGameStop` | 游戏目录中的关键文件 |
| `tools.*` | 发布工具、mocks、网关、签名小工具的 exe；`tools.bootstrappers.<版本>.sha256` 为两版引导器的哈希 |
| `content[]` | 三个游戏版本：`version`、`source`、`manifest`、`pvfSha256`、`notes`、`inGateway`（初始是否已加入网关） |
| `launcher[]` | 三个启动器版本：`version`、`source`、`manifest`、`package`、`broken`、`bootstrapperSha256`（包内引导器的哈希）、`notes` |
| `gateway.signingPublicKey` | 测试公钥（公钥，不是秘密） |

### 1.4 测试数据

假客户端的内容固定：伪随机数据用固定种子生成，每次运行得到相同的 sha256。假游戏程序的 4 个文件除外，它们随构建变化。

| 文件 | v1（content 1.0.0） | v2（content 1.0.1） | v3（content 1.0.2） |
|---|---|---|---|
| `DNF.exe`、`DNF.dll`、`DNF.runtimeconfig.json`、`DNF.deps.json` | 假游戏程序 | 同 v1 | 同 v1 |
| `Script.pvf`（4 MiB，不可压缩） | 种子 1001 | 种子 2001 | 回到 v1 |
| `ImagePacks2/sprite_a.NPK`（1 MiB） | 种子 1101 | 同 v1 | 同 v1 |
| `ImagePacks2/sprite_b.NPK`（2 MiB） | 种子 1102 | 种子 2102 | 回到 v1 |
| `ImagePacks2/sprite_c.NPK`（3 MiB） | 种子 1103 | 删除 | 无 |
| `ImagePacks2/sprite_d.NPK`（8 MiB） | 无 | 新增，种子 2104 | 同 v2 |
| `data/manual.txt`（约 2 MiB 的可压缩文本，带 `zsize`） | 有 | 同 v1 | 同 v1 |
| `data/sub/flags.dat`（4 KiB） | 种子 1201 | 同 v1 | 同 v1 |

- `Script.pvf` 的 sha256：v1、v3 为 `9b2abd5d5d4eff18693a59866e05f634f0aaf193dbe7b921dc0ab1fc7c905c4c`，v2 为 `2994d1fb444060315746ac37de90d5f6e7e1dbe7da6fd9de4730cbbbff935acd`。也可以从 `env.json` 的 `content[].pvfSha256` 读取。
- 差异：
  - 1.0.1 相对 1.0.0：新增或变更 3 个文件，需下载 14 680 064 字节，启动器显示"需下载 14.7 MB · 3 个文件"；删除 1 个文件；不再使用的对象 3 个。
  - 1.0.2 相对 1.0.1：变更 2 个文件，需下载 6 291 456 字节，显示"6.3 MB · 2 个文件"；不再使用的对象 2 个。
- 启动器版本：

  | 版本 | 说明 | 包内引导器 |
  |---|---|---|
  | 1.0.0 | 正常版本 | 引导器 1.0.0 |
  | 1.0.1 | 正常版本 | 引导器 1.0.1，与游戏目录中的不同 |
  | 1.0.2 | 损坏版本：`Dfo.Launcher.exe` 实为假游戏，启动后在游戏目录写 `fake-dnf-launch.json` 并一直运行，不会确认 | 引导器 1.0.1 |

  安装包约 14.8 MB。

### 1.5 停止

    powershell -ExecutionPolicy Bypass -File Tool\e2e\Stop-LocalEnvironment.ps1

停止脚本先校验 Root：必须有启动脚本创建的标记文件 `.dfo-e2e-root`，且不能是仓库目录、仓库的上级或盘符根；不通过时退出码 2，不结束任何进程。Root 不存在时直接退出 0。

要结束的进程分三类：

- `pids.json` 记录的进程：mock CDN、mock 服务端、网关、冒牌网关外层的 `cmd.exe`，以及文件占用进程。PID、启动时间（误差小于 1 毫秒）、可执行文件三者都与记录一致才算。
  - 后台进程都经 `cmd.exe /c` 启动：由 cmd 把输出重定向到日志，且不继承调用方的句柄，所以即使启动脚本的输出被管道接收，调用方也能立即返回。
  - `pids.json` 记的是外层 `cmd.exe`，它和目标程序同时存在、同时结束。
- 可执行文件位于 Root 之下的进程：引导器、各版本启动器、假 `DNF.exe`、`bin\` 下的各服务。
- 以上进程沿父子关系向下的后代中，只收两类：可执行文件在 Root 之下的，以及名字为 `conhost.exe`、`msedgewebview2.exe` 并且创建时间不早于其父进程的。后者用来排除这种情况：孤儿进程的父 PID 被环境进程复用，而它本身早于复用者创建。其他后代（例如 ShellExecute 带出的 `explorer.exe`、PID 被复用后挂到环境进程名下的无关进程）连同它们的后代都不收。创建时间只用于这道排除，不用来推断父子关系。

结束时，先对每个候选进程打开句柄，用这个句柄核对启动时间与可执行文件和快照一致，全部核对完再对 Process 对象调用 `Kill()`（先子后父），不按 PID 结束。核对不通过或已退出的跳过。

加 `-DryRun` 只列出将要结束的进程（已逐个打开句柄核对），不结束任何进程。实际停止前先看一遍这个列表。

可以重复执行。预期输出"已结束 N 个进程："加每个进程的名称、PID、路径，以及"环境已停止"；或"没有正在运行的环境进程"。退出码 0；还有进程结束不了时列出它们，退出码 1。

选择与核对规则的自检：`powershell -ExecutionPolicy Bypass -File Tool\e2e\Test-E2eLib.ps1`。它用合成进程表与自己启动的 ping 进程检查，不碰任何别的进程，退出码 0 表示全部通过。

残留检查：

    Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -like '<Root>\*' }    # 应无输出

### 1.6 操作函数（`Tool/e2e/lib/E2eApi.ps1`）

先在 PowerShell 5.1 里加载：

    cd <仓库>
    . .\Tool\e2e\lib\E2eApi.ps1
    $e = Use-E2eEnvironment          # 读 env.json 与 secrets.json；可加 -Root

| 类别 | 函数 | 说明 |
|---|---|---|
| 公开 API | `Get-E2eGatewayStatus`、`Wait-E2eGatewayStatus -Status ready [-Reason pvf]` | 网关 `status` |
| | `Get-E2eGatewayContent`、`Get-E2eGatewayLauncher` | 有效版本：`{Status, Text, Version}` |
| | `Invoke-E2eGatewayRegister/Login -LoginId -Password` | 与启动器走同一个接口；返回 `{Status, Text, Json}` |
| 后台 | `Connect-E2eAdmin`、`Invoke-E2eAdmin -Method -Path [-Body]` | 遇到 401 自动重新登录 |
| | `Get-E2eOverview`、`Get-E2eServer`、`Invoke-E2eServerRefresh`、`Get-E2eAudit` | |
| | `Set-E2eServerBinding -Name -Address -Token` | |
| | `Set-E2eMaintenance -Enabled $true/$false` | |
| | `Test-E2eContentVersion -Version 1.0.1` 或 `-ManifestPath`、`Add-E2eContentVersion -Version [-Notes]` | 预检与添加；更新内容默认取 `env.json` |
| | `Test-E2eLauncherVersion`、`Add-E2eLauncherVersion` | 同上 |
| | `Add-E2eNotice`、`Add-E2eEvent` | |
| mock 服务端 | `Set-E2eMockServer -Mode healthy/unauthorized/invalid/down [-Pvf] [-Registration]` | |
| | `Set-E2eMockPvf -ContentVersion 1.0.1` | 报告该游戏版本的 `Script.pvf` 哈希 |
| | `Get-E2eMockServerRequests` | 注册、登录请求：路径、loginId、`forwardedFor`、`authorizationValid`、状态码 |
| mock CDN | `Get-E2eCdnRequests` | 按到达顺序：method、path、range、statusCode、receivedAt |
| | `Hide-E2eCdnObject <sha256>` / `Restore-E2eCdnObject <sha256>` | 把对象挪开（返回 404），再挪回 |
| | `Get-E2eManifestFile -Version -Path` | 某版本中某文件的条目 |
| 发布 | `Publish-E2eContent -Source -Version [-Base]`、`Publish-E2eLauncher -Source -Version` | 用发布工具输出到 `cdn\` |
| | `New-E2eSignedJson -Json -OutFile`、`New-E2eForgedContent [-BaseVersion] [-Version] [-Path]` | 用测试私钥签任意 JSON；构造"签名有效、内容违规"的版本文件 |
| | `Start-E2eRogueGateway -ContentManifest`、`Stop-E2eRogueGateway` | 冒牌网关，见 A-11 |
| 游戏目录 | `Start-E2eLauncher [-CdpPort 9333]` | 从游戏目录启动引导器，并打开 WebView2 调试端口 |
| | `Stop-E2eLauncher [-DryRun]`、`Get-E2eGameProcesses` | 结束或列出游戏目录下的进程。结束规则同 1.5 节，返回每个进程的结果。`-DryRun` 只列出不结束；选中的进程里只要有一个既不在 Root 下、也不是 conhost 或用户数据目录在 `<Root>\webview2` 的 msedgewebview2，就整组拒绝（TASK-14） |
| 启动器界面 | `Invoke-E2eUi <命令> [参数]` | 调用 `Tool\e2e\launcher_cdp.py`，JSON 输出解析成对象返回，见 1.8 节 |
| | `Stop-E2eFakeGame`、`Get-E2eFakeGameLaunch` | 写 `fake-dnf.stop`；读 `fake-dnf-launch.json` |
| | `Get-E2eGameState` | `installed` 版本、未提交的应用记录、`current.json`、引导器 sha256、版本目录、staging 文件 |
| | `Compare-E2eGameFiles -Version [-ExtraPaths]` | 按某版本逐文件比较 sha256，返回不一致项；为空表示一致 |
| | `Set-E2eLauncherBaseUrl [-Url]` | 改 `Launcher.ini`，不带参数时恢复为网关 |
| | `Start-E2eFileLock -Path`、`Stop-E2eFileLock` | 由另一个进程独占打开一个文件，让启动器写入或删除它时失败 |

### 1.7 日志与取证位置

| 来源 | 位置或方法 |
|---|---|
| 网关、mock 进程 | `logs\gateway.log`、`mock-cdn.log`、`mock-gameserver.log`（`.err.log` 为标准错误）。中文按系统代码页写出，用 `Get-Content -Encoding Default` 读 |
| 发布与构建 | `logs\release-*.log`、`logs\build\publish-*.log` |
| CDN 请求 | `Get-E2eCdnRequests`，记录在请求到达时写入（TASK-13），顺序就是到达顺序 |
| 服务端请求 | `Get-E2eMockServerRequests` |
| 游戏目录状态 | `Get-E2eGameState`、`Compare-E2eGameFiles`、`Get-FileHash` |
| 启动器界面 | CDP 读 DOM 与截图（1.8 节）。启动器本身不写日志文件 |
| 后台 | 内置浏览器截图、`Get-E2eAudit` |

证据文件放在任务目录 `evidence/e2e/`，命名为 `<步骤>-<说明>.<扩展名>`，例如 `A-04-paused.png`、`A-04-cdn-requests.json`。

### 1.8 启动器界面驱动（CDP）

1. 用 `Start-E2eLauncher -CdpPort 9333` 启动。它设置 `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333` 与 `WEBVIEW2_USER_DATA_FOLDER=<Root>\webview2` 后启动 `game\DfoLauncher.exe`。
   - 引导器、启动器及其 WebView2 都继承这个变量。
   - 点"立即重启"后新启动的进程同样继承，端口不变。
2. `GET http://127.0.0.1:9333/json/list`，取 `type` 为 `page`、`url` 以 `https://0.0.0.1/` 开头的那一项（TASK-14 实测；不是 `0.0.0.0`）的 `webSocketDebuggerUrl`。
   - 进程重启（自更新、回退）后要重新取。
   - 启动后窗口出现需要 2–5 秒，`/json/list` 有结果之前要重试。
3. 用 websocket 发送 `Runtime.evaluate`（`returnByValue: true`）读取文字、执行点击。截图用 `Page.captureScreenshot`。
   - 点击：`document.querySelector(sel).click()`，Blazor 的 `@onclick` 能收到。
   - 输入：账号卡的输入框绑定的是 `oninput`，所以先设 `el.value = '…'`，再 `el.dispatchEvent(new Event('input', {bubbles: true}))`。
   - 复选框：直接 `click()`。
4. 判断"界面稳定"：轮询进度区标题，直到它不再是"正在检查更新""正在连接服务器"。超时 30 秒。

| 元素 | 选择器 | 说明 |
|---|---|---|
| 服务器状态胶囊 | `.srv span` | 文字：服务器正常 / 维护中 / 服务器不可用 / 无法连接 / 配置错误 / 正在连接服务器… |
| 胶囊颜色与提示 | `.srv` 的 `data-s`（ok / check / warn / bad）与 `title` | |
| 进度区标题 | `.bar .pl b` | 如"游戏已是最新""发现新版本 1.0.1""正在下载 1.0.1""已暂停 1.0.1" |
| 进度区附加信息 | `.bar .pl .meta span` | 如"当前 1.0.0"，以及已下载/总量、速度、剩余时间 |
| 进度区说明、错误 | `.bar .sub span` | 错误时带 class `bad` |
| 进度区重试 | `.bar .sub button` | |
| 主按钮 | `.bar .go .primary` | 文字与 `disabled` |
| 主按钮下的提示 | `.bar .hint` | 如"请先在右侧登录" |
| 齿轮菜单 | `.bar .gear`，然后 `.menu [role=menuitem]` | "检查并修复游戏文件"等 |
| 自更新横幅 | `.banner`，按钮 `.banner .act` | "正在下载启动器 x""启动器 x 已就绪""立即重启""重试" |
| 顶部导航 | `.top .nav button` | 首页 / 更新日志 / 设置 |
| 账号卡 | `#uid`、`#pwd`、`.acct button.login`、`.acct .linkbtn`（注册账号、切换账号）；注册表单 `#reg-id`、`#reg-pwd`、`#reg-pwd2` | 提示在 `.acct .notice`，错误在 `.acct .err` |
| 设置页 | `.set nav button`（下载与更新 / 游戏 / 关于）、`.seg button[aria-pressed]` | 限速"不限 / 10 MB/s / 5 MB/s / 2 MB/s"；"游戏启动后"选项；"检查并修复游戏文件"；"关于"中的"启动器 x · 游戏内容 y" |
| 资讯区 | `.news .carousel .slide`、`.news .feed` | 公告与活动两个标签 |
| 更新日志 | `.sheet.log .vers`、`.chip`（游戏 / 启动器）、`.detail .notes` | |

驱动脚本是 `Tool/e2e/launcher_cdp.py`（TASK-14），在 PowerShell 中经 `Invoke-E2eUi` 调用，也可以直接 `python Tool\e2e\launcher_cdp.py [--port 9333] <命令>`：

| 命令 | 作用 |
|---|---|
| `wait-page`、`wait-stable`、`wait-title <正则>`、`wait-js <表达式>` | 等页面出现、等界面稳定（第 4 条）、等标题匹配、等表达式为真；都输出当时的状态 |
| `state` | 输出上表各元素的文字与状态（JSON） |
| `click <选择器> [--text 文字]`、`input <选择器> <值>`、`nav <首页\|更新日志\|设置>` | 点击、输入、切换顶部导航 |
| `shot <文件>` | 截图；扩展名 `.jpg` 时为 JPEG（质量 85） |
| `watch <秒> [--interval 0.5]` | 按间隔采样，状态变化时输出一行 JSON |
| `observe`、`log` | 在页面内挂 MutationObserver，记录进度区与横幅的每次变化，再读出。几十毫秒的状态（如"正在检查文件"、本机下载安装包时的横幅进度）采样会漏掉，要用它 |

### 1.9 运营后台驱动

- 地址：`$e.urls.admin`；密码：`(Get-Content $e.files.secrets | ConvertFrom-Json).adminPassword`。密码只在本机使用，不写进记录。
- 用内置浏览器（`mcp__Claude_Browser__*`）操作，截图存到 `evidence/e2e/`。
- 系统的文件对话框没法操作。添加版本时选择版本文件，用脚本把文件内容构造成 `File`，放进 `<input type=file>` 后触发 `change`（与 TASK-06 的做法相同）。文件取自 `cdn\manifests\`。

## 2. 执行顺序

一共分三轮，每轮从全新的环境开始。轮内各步骤按顺序执行，后一步依赖前一步留下的状态。

| 轮次 | 起环境 | 步骤 |
|---|---|---|
| A | `Start-LocalEnvironment.ps1 -Clean`（首轮带构建） | A-01 至 A-13：首次检查、登录与启动、维护、内容更新、PVF 两种不一致、修复、无 `installed.json`、服务端失联与无效、对象 404、路径越界、自更新、回退 |
| B | `Start-LocalEnvironment.ps1 -Clean -ReuseBuild`；A 轮中改过产品代码时去掉 `-ReuseBuild`，让 `bin\` 重新构建 | B-01 至 B-04：应用中断后有效版本变化 |
| C | `Start-LocalEnvironment.ps1 -Clean -ReuseBuild` | C-01 至 C-09：后台各页面 |

最后执行停止脚本并做残留检查（Z-01）。

RQ-054 各场景与步骤的对应：

| RQ-054 场景 | 步骤 |
|---|---|
| 1 首次检查版本 | A-01 |
| 2 内容更新（暂停、继续、断点续传） | A-04 |
| 3 PVF 本地不一致时重新下载 | A-06 |
| 4 PVF 服务端不一致时拒绝登录 | A-05 |
| 5 维护中拒绝登录，但可以更新 | A-03、A-04 |
| 6 服务端失联、无效 | A-09 |
| 7 经网关登录并启动游戏 | A-02 |
| 8 启动器强制自更新并重启（引导器随包更新） | A-12 |
| 9 自更新失败后回退 | A-13 |
| 10 检查并修复 | A-07 |
| 11 没有 `installed.json` | A-08 |
| 12 对象 404 后重新检查 | A-10 |
| 13 路径越界的版本文件被拒绝 | A-11 |
| 14 应用中断后、有效版本发生变化 | B-01 至 B-04 |
| 15 后台各页面的主要操作 | C-01 至 C-09 |

以下步骤中，`$e` 指 `Use-E2eEnvironment` 的返回值，"重启启动器"指先 `Stop-E2eLauncher`，再 `Start-E2eLauncher`。每一步取证时，都先保存当时的截图或命令输出，再进行下一步操作。

## 3. 轮次 A

### A-00 起环境

- **前置**：1.1 节的条件都满足；`artifacts\e2e` 不存在或可以清空。
- **操作**：`powershell -ExecutionPolicy Bypass -File Tool\e2e\Start-LocalEnvironment.ps1 -Clean`。默认端口被占用时加换端口的参数（K2）。然后在另一个 PowerShell 中加载 `E2eApi.ps1`，执行 `Use-E2eEnvironment`。
- **预期**：
  - 输出"本地环境已就绪"，退出码 0；
  - `env.json` 中 `ready` 为 true；
  - `Get-E2eGatewayStatus` 为 `{"status":"ready","server":{"launch":"a21","channel":{"host":"127.0.0.1","port":7001},"registration":true}}`；
  - `(Get-E2eGatewayContent).Version` 为 1.0.0。
- **取证**：启动脚本的完整输出（`A-00-start.txt`），以及上面两条命令的输出。

### A-01 首次检查版本

- **前置**：A-00；启动器未运行。记下 `(Get-E2eCdnRequests).Count`，记为 N0。
- **操作**：
  1. `Start-E2eLauncher`，等界面稳定。
  2. 依次切到"更新日志"和"设置 → 关于"。
- **预期**：
  - 胶囊为"服务器正常"，`data-s` 为 `ok`。
  - 进度区标题为"游戏已是最新"，附加信息为 `1.0.0`，说明为"启动器 1.0.0"。
  - 主按钮为"开始游戏"，处于禁用状态；提示为"请先在右侧登录"。
  - 没有横幅。
  - 资讯区：轮播里有"本地测试活动"；公告标签里有"本地测试服开放"。资讯区只有"公告""活动"两个标签。
  - 更新日志：有"游戏 1.0.0"和"启动器 1.0.0"两条，更新内容按多行原样显示。
  - 关于：显示"启动器 1.0.0 · 游戏内容 1.0.0"。
  - `Get-E2eCdnRequests` 的条数仍为 N0：已是最新时不下载任何对象和安装包。
  - `Get-E2eGameState`：`Current` 为 `{1.0.0, null, true, 0}`，`AppDirectories` 只有 `app-1.0.0`；`BootstrapperSha256` 等于 `$e.tools.bootstrappers.'1.0.0'.sha256`。
- **取证**：`A-01-home.png`、`A-01-changelog.png`、`A-01-about.png`，CDN 请求条数，`Get-E2eGameState` 的输出。

### A-02 经网关注册、登录并启动游戏（AC-030 的 e2e 部分）

- **前置**：A-01，窗口在首页。
- **操作**：
  1. 设置 → 游戏 → "游戏启动后"选"保持打开"，便于观察。回到首页。
  2. 账号卡点"注册账号"。填 `#reg-id`=`e2e01`、`#reg-pwd`=`#reg-pwd2`=`Passw0rd-e2e`，点"注册"。账号 `e2e01` 与口令 `Passw0rd-e2e` 仅用于 mock 环境（只注册在 mock 服务端里，环境清空即失效），不是任何真实服务端的凭据；A-03、A-05 的 `Invoke-E2eGatewayLogin` 用的也是它。
  3. 在登录表单填 `#uid`=`e2e01`、`#pwd`=`Passw0rd-e2e`，勾选"记住账号和密码"，点"登录"。勾选是为了后面各步重启启动器后不必重新登录。
  4. 点主按钮"开始游戏"。
  5. 确认游戏已启动后，执行 `Stop-E2eFakeGame`。
- **预期**：
  - 第 2 步：`.acct .notice` 为"账号注册成功，请登录。"
  - 第 3 步：账号卡显示 `e2e01`；主按钮"开始游戏"变为可用。
  - 第 4 步：进度区依次为"正在登录并启动游戏""游戏运行中"；主按钮为"游戏运行中"，处于禁用状态。
  - `Get-E2eFakeGameLaunch`：
    - `workingDirectory` 等于 `$e.dirs.game`；
    - `args` 只有 1 个元素，格式为 `9?127.0.0.1?7001?<mId>?<ticket>?1?0?6?0?2?1???0?0?0?9n2b1c8r3w7y?0?0?0?0?0?2?0?0?0?0?0?0?0?0?0?0?0?4D87`，其中 `<mId>` 为 6 位数字，`<ticket>` 为 32 位大写十六进制。
  - `Get-E2eMockServerRequests` 中依次有：
    - `/api/launcher/v1/register`：201，`loginId` 为 `e2e01`；
    - `/api/launcher/v1/login`：200。

    两条的 `authorizationValid` 都为 true，`forwardedFor` 为 `127.0.0.1`。
  - 第 5 步之后 1 秒内，假 `DNF.exe` 退出，主按钮回到"开始游戏"。
- **取证**：`A-02-running.png`，`fake-dnf-launch.json` 的副本（`A-02-fake-dnf-launch.json`），`Get-E2eMockServerRequests` 的输出。

### A-03 维护中拒绝登录

- **前置**：A-02，已登录，游戏没有运行。
- **操作**：
  1. `Set-E2eMaintenance -Enabled $true`。
  2. 等启动器定时刷新（最多 60 秒），或者重启启动器。A-02 勾选了"记住账号和密码"，重启后账号卡仍是已登录状态。
  3. `Invoke-E2eGatewayLogin -LoginId e2e01 -Password Passw0rd-e2e`。
- **预期**：
  - `Get-E2eGatewayStatus` 为 `{"status":"maintenance"}`。
  - 胶囊为"维护中"，`data-s` 为 `warn`。
  - 进度区标题为"服务器维护中"，没有"重试"。
  - 主按钮"开始游戏"处于禁用状态；主按钮下没有重复的提示。
  - 第 3 步返回 503，`code` 为 `maintenance`；`Get-E2eMockServerRequests` 的条数与第 3 步之前相同，即没有转发。
- **取证**：`A-03-maintenance.png`、第 3 步的响应、服务端请求条数。

### A-04 维护中可以更新：暂停、继续、断点续传

- **前置**：A-03，仍在维护中。
- **操作**：
  1. 启动器"设置 → 下载与更新 → 下载限速"选"2 MB/s"。
  2. `Add-E2eContentVersion -Version 1.0.1`：预期 201，响应中 `warning` 为空（在维护中）。
  3. 重启启动器（K4），等界面稳定。记下 CDN 请求条数，记为 N1。
  4. 点主按钮"更新"。大约 2 秒后，点主按钮"暂停"。
  5. 列出 `game\.dnfupdate\staging\`，记下每个 `.part` 的长度。等 3 秒，再列一次。
  6. 点"继续"。大约 2 秒后执行 `Stop-E2eLauncher`，模拟断电或崩溃。
  7. 再列出 staging，记下 `.part` 的长度。
  8. `Start-E2eLauncher`，等界面稳定，点"更新"。
  9. 等到进度区不再是"正在下载""正在安装更新"。然后把限速改回"不限"。
- **预期**：
  - 第 3 步：
    - 进度区标题为"发现新版本 1.0.1"，附加信息为"当前 1.0.0"，说明为"需下载 14.7 MB · 3 个文件"；
    - 主按钮为"更新"，处于可用状态：维护中照样可以更新；
    - 胶囊为"维护中"。
  - 第 4 步：
    - 下载中标题为"正在下载 1.0.1"，速度不超过约 2.0 MB/s；
    - 暂停后标题为"已暂停 1.0.1"，附加信息为"x / 14.7 MB"，主按钮为"继续"。
  - 第 5 步：至少有一个 `.part`，两次列出的长度相同，说明暂停期间没有继续写入。
  - 第 6 步：继续之后，`Get-E2eCdnRequests` 中出现 `range` 为 `bytes=<第 5 步的长度>-`、状态码 206 的请求，路径为对应对象。
  - 第 7 步：`.part` 仍在，长度不小于第 5 步。
  - 第 8 步：
    - 标题仍为"发现新版本 1.0.1"；
    - 更新后，CDN 请求中再次出现 `bytes=<第 7 步的长度>-` 的 206 请求，即从磁盘上的 `.part` 接着下；
    - 已经下完的对象不再请求。
  - 第 9 步：
    - 进度区回到服务器状态"服务器维护中"；
    - `Get-E2eGameState`：`InstalledVersion` 为 1.0.1，`PendingRecords`、`StagingFiles` 都为空；
    - `Compare-E2eGameFiles -Version 1.0.1 -ExtraPaths 'ImagePacks2/sprite_c.NPK'` 为空，即与 1.0.1 一致，且 `sprite_c` 已删除；
    - `installed.json` 与 `cdn\manifests\content-1.0.1.json` 的字节完全相同。
- **取证**：`A-04-update-available.png`、`A-04-downloading.png`、`A-04-paused.png`，两次 staging 的列表，`Get-E2eCdnRequests` 中 N1 之后的部分（`A-04-cdn-requests.json`），`Compare-E2eGameFiles` 的输出。

### A-05 PVF 在服务端不一致时拒绝登录

- **前置**：A-04。有效版本为 1.0.1，mock 服务端报告的仍是 v1 的 PVF，仍在维护中。
- **操作**：
  1. `Set-E2eMaintenance -Enabled $false`，然后 `Invoke-E2eServerRefresh`。
  2. 等启动器刷新（最多 60 秒；PVF 不一致时没有"重试"），或者重启启动器。
  3. `Invoke-E2eGatewayLogin -LoginId e2e01 -Password Passw0rd-e2e`。
  4. 恢复：`Set-E2eMockPvf -ContentVersion 1.0.1`，然后 `Invoke-E2eServerRefresh`，再等启动器刷新。
- **预期**：
  - 第 1 步：`Get-E2eGatewayStatus` 为 `{"status":"unavailable","reason":"pvf"}`；`(Get-E2eServer).pvf.pvfMatch` 为 false。
  - 第 2 步：
    - 胶囊为"服务器不可用"；
    - 进度区为"服务器数据与客户端版本不一致，暂时无法登录"，没有"重试"；
    - "开始游戏"处于禁用状态。
  - 第 3 步：返回 503，`code` 为 `pvf_mismatch`，mock 没有收到登录请求。
  - 第 4 步：status 回到 `ready`；胶囊为"服务器正常"；进度区为"游戏已是最新 1.0.1"。
- **取证**：`A-05-pvf-mismatch.png`，status 与登录的响应，`Get-E2eServer` 的 `pvf` 字段。

### A-06 PVF 在本地不一致时重新下载

- **前置**：A-05，状态为 ready，已安装 1.0.1。
- **操作**：
  1. `Stop-E2eLauncher`。
  2. 改掉本地 `Script.pvf` 的前 16 个字节，长度不变：

         $f = [IO.File]::Open("$($e.dirs.game)\Script.pvf", 'Open', 'ReadWrite'); $f.Write((New-Object byte[] 16), 0, 16); $f.Dispose()

  3. 记下 CDN 请求条数，然后 `Start-E2eLauncher`。
  4. 点"更新"，等完成。
- **预期**：
  - 第 3 步：
    - 标题为"发现新版本 1.0.1"，附加信息为"当前 1.0.1"，说明为"需下载 4.2 MB · 1 个文件"；
    - 主按钮为"更新"，此时不能开始游戏。
  - 第 4 步：
    - CDN 只新增 1 个对象的 GET，即 1.0.1 的 `Script.pvf` 对象（`objects/29/2994d1fb…`）；
    - `Get-FileHash Script.pvf` 等于 `$e.content[1].pvfSha256`；
    - 进度区为"游戏已是最新 1.0.1"。
- **取证**：`A-06-pvf-local.png`、CDN 新增的请求、改动前后的哈希。

### A-07 检查并修复：缺失文件和被改动的文件

- **前置**：A-06。
- **操作**：
  1. `Stop-E2eLauncher`。
  2. 删除 `data\sub\flags.dat`。
  3. 改掉 `ImagePacks2\sprite_a.NPK` 的前 16 个字节，做法同 A-06。
  4. 新建一个不受管理的文件 `ImagePacks2\user_extra.NPK`，内容为任意 1 KiB，记下它的哈希。
  5. 记下 `installed.json` 的修改时间与 CDN 请求条数。
  6. `Start-E2eLauncher`，等界面稳定。
  7. 点齿轮 ⚙，选"检查并修复游戏文件"，等完成。
- **预期**：
  - 第 6 步：进度区为"游戏已是最新 1.0.1"。版本号相同时信任本地文件，不逐个校验（用户的决定）。
  - 第 7 步：
    - 扫描时标题为"正在检查文件"，附加信息为"x / 10 个文件"；
    - 完成后 CDN 新增的请求恰好是 `flags.dat` 与 `sprite_a.NPK` 两个对象；
    - `Compare-E2eGameFiles -Version 1.0.1` 为空；
    - `user_extra.NPK` 仍在，哈希不变；
    - `installed.json` 的修改时间变新，内容与 `content-1.0.1.json` 的字节相同。
- **取证**：`A-07-scanning.png`、CDN 新增的请求、三个文件修复前后的哈希、`installed.json` 的修改时间。10 个文件约 18 MB，本机扫描只要十几毫秒，截图和 0.1 秒采样都取不到"正在检查文件"，要用 `observe`、`log` 记录（1.8 节）。

### A-08 没有 `installed.json` 时的提示

- **前置**：A-07。
- **操作**：
  1. `Stop-E2eLauncher`，然后删除 `game\.dnfupdate\installed.json`。
  2. `Start-E2eLauncher`。
  3. 点主按钮"检查并修复"，等完成。
- **预期**：
  - 第 2 步：
    - 进度区标题为"没有本地版本记录，请执行检查并修复。"；
    - 主按钮为"检查并修复"，处于可用状态；
    - 不能开始游戏。
  - 第 3 步：
    - 扫描完，CDN 没有新增对象请求，因为文件都完好；
    - `installed.json` 重新出现，字节与 `content-1.0.1.json` 相同；
    - 进度区为"游戏已是最新 1.0.1"。
- **取证**：`A-08-needs-repair.png`、修复后 `installed.json` 的哈希。

### A-09 服务端失联、无效

- **前置**：A-08，状态为 ready，启动器已运行。
- **操作**：依次执行以下子步骤，每个子步骤结束前都先恢复到 ready。

  | 子步骤 | 操作 | 预期 |
  |---|---|---|
  | 9.1 失联 | `Set-E2eMockServer -Mode down`，然后 `Invoke-E2eServerRefresh`；等启动器定时刷新（最多 60 秒）。服务器正常时进度区没有"重试"，进入"服务器暂不可用"之后才有 | `Get-E2eServer`：`health` 为 `unreachable`，`healthDetail` 为中文分类（如"网络错误"）。status 为 `{"status":"unavailable","reason":"server"}`。启动器胶囊为"服务器不可用"，进度区为"服务器暂不可用"并带"重试"，"开始游戏"处于禁用状态。`Invoke-E2eGatewayLogin` 返回 503 `server_unavailable` |
  | 9.2 无效（内容） | `Set-E2eMockServer -Mode invalid`，然后刷新 | `health` 为 `invalid`，status 与启动器表现同 9.1 |
  | 9.3 无效（token） | `Set-E2eMockServer -Mode unauthorized`，然后刷新 | `health` 为 `invalid`，`healthDetail` 为"token 被拒（401）"（TASK-14 修正前是英文 `token`）；status 与启动器表现同 9.1 |
  | 9.4 网关不可达 | `Stop-E2eLauncher`；`Set-E2eLauncherBaseUrl -Url 'http://127.0.0.1:1/'`；`Start-E2eLauncher` | 胶囊为"无法连接"，进度区为"无法连接服务器"并带"重试"；资讯区显示"加载失败"。然后 `Set-E2eLauncherBaseUrl`（恢复），点"重试"，胶囊变为"服务器正常" |

  每个子步骤后恢复：`Set-E2eMockServer -Mode healthy`，`Invoke-E2eServerRefresh`，然后在启动器里点"重试"。
  - 9.4 恢复后点进度区"重试"只恢复胶囊与进度区，资讯区仍显示"加载失败"，要点资讯区自己的"重试"（TASK-14 记为已知问题）。
- **取证**：每个子步骤的截图（`A-09-1-down.png` 等）、`Get-E2eServer` 的输出、登录的响应。mock 服务端的 `/mock/requests` 中，失联和无效期间没有新的登录请求。

### A-10 对象返回 404 后重新检查

- **前置**：A-09，状态为 ready，已安装 1.0.1。
- **操作**：
  1. `Add-E2eContentVersion -Version 1.0.2`，预期 201。网关抽查 CDN 对象时对象都在。
  2. `Set-E2eMockPvf -ContentVersion 1.0.2`，然后 `Invoke-E2eServerRefresh`。
  3. 挪走一个对象：`$sha = (Get-E2eManifestFile -Version 1.0.2 -Path 'ImagePacks2/sprite_b.NPK').sha256; Hide-E2eCdnObject $sha`。
  4. 重启启动器，点"更新"。
  5. `Restore-E2eCdnObject $sha`，在进度区点"重试"。如果回到"发现新版本 1.0.2"，再点一次"更新"。
- **预期**：
  - 第 4 步：
    - 进度区为"更新失败"，说明为"更新文件已变化，请重新检查更新"，并带"重试"；
    - CDN 请求中这个对象只有 1 次 GET，状态码 404，不做重试，因为 `object_missing` 会立即停止；
    - `installed.json` 仍为 1.0.1。
  - 第 5 步：
    - 重新检查后更新完成；
    - `Compare-E2eGameFiles -Version 1.0.2` 为空；
    - `InstalledVersion` 为 1.0.2。
- **取证**：`A-10-object-missing.png`、CDN 中 404 那一条及之后的请求、`Compare-E2eGameFiles` 的输出。

### A-11 路径越界的版本文件被拒绝

#### 11.1 网关预检拒绝

- **前置**：A-10，有效版本为 1.0.2。
- **操作**：为下表每个路径各造一份版本文件，先预检，再尝试添加：

      $forged = New-E2eForgedContent -BaseVersion 1.0.2 -Version 9.0.0 -Path '../evil.txt'
      Test-E2eContentVersion -ManifestPath $forged
      Add-E2eContentVersion -ManifestPath $forged -Notes '越界测试'

  | 版本号 | `-Path` |
  |---|---|
  | 9.0.0 | `../evil.txt` |
  | 9.0.1 | `/abs.txt` |
  | 9.0.2 | `C:/evil.txt` |
  | 9.0.3 | `Launcher.ini` |
  | 9.0.4 | `launcher/app-9.0.0/x.dll` |
  | 9.0.5 | `CON.txt` |

- **预期**：
  - 每份预检都返回 200，`valid` 为 false，`errors[0].code` 为 `invalid_manifest`，`message` 中含有对应的路径；
  - 每次添加都返回 400，`code` 为 `invalid_manifest`；
  - `(Get-E2eGatewayContent).Version` 仍为 1.0.2；
  - 这些预检不访问 CDN：结构不合法时网关在抽查之前就停下。
- **取证**：每份的预检响应（`A-11-1-preview-*.json`）、添加的响应。

#### 11.2 直接构造给启动器的版本文件同样被拒

网关不接受这样的版本文件，所以用"冒牌网关"直接交给启动器。冒牌网关是另起的一个 mock CDN：静态提供当前网关的 `status`、`notices`、`events`、`changelog`、`launcher` 快照，只把 `content` 换成越界的签名版本文件。

- **操作**：
  1. `Stop-E2eLauncher`。
  2. `$rogue = Start-E2eRogueGateway -ContentManifest (Join-Path $e.root 'forged\content-9.0.0.json')`。
  3. `Set-E2eLauncherBaseUrl -Url $rogue`，记下 CDN 请求条数，然后 `Start-E2eLauncher`。
  4. 恢复：`Stop-E2eLauncher`，`Set-E2eLauncherBaseUrl`，`Stop-E2eRogueGateway`。
- **预期**：
  - 第 3 步：
    - 进度区为"无法检查更新"，说明为"更新文件无效。"（详细原因只在内部字段，不显示；remediation 1 起），并带"重试"；
    - 胶囊为"服务器正常"，因为冒牌网关返回的 status 是 ready；
    - "开始游戏"处于禁用状态；
    - mock CDN 没有新增对象请求；
    - `Test-Path (Join-Path $e.root 'evil.txt')` 为 false；
    - `Compare-E2eGameFiles -Version 1.0.2` 为空，游戏目录没有任何改动。
- **取证**：`A-11-2-rejected.png`、CDN 请求条数、`evil.txt` 不存在、`Compare-E2eGameFiles` 的输出。

### A-12 启动器强制自更新并重启（引导器随包更新）

- **前置**：A-11 已恢复；启动器 1.0.0 正在运行，并已登录。
- **操作**：
  1. `Add-E2eLauncherVersion -Version 1.0.1`。网关会下载安装包并校验，预期 201。
  2. 等启动器刷新（最多 70 秒），或者重启启动器。观察横幅。
  3. 横幅显示期间，检查主按钮、齿轮菜单与账号卡：先读主按钮和菜单项的状态；再点账号卡的"切换账号"，回到登录表单后读"登录"按钮的状态。
  4. 点"立即重启"，等新窗口出现，重新连接 CDP。
  5. 记录 `Get-E2eGameState` 和 `Get-E2eGameProcesses`。
  6. 关闭启动器（`Stop-E2eLauncher`），再 `Start-E2eLauncher`。这次由新的引导器启动。
- **预期**：
  - 第 2 步：
    - 横幅先显示"正在下载启动器 1.0.1 x / 14.8 MB"，然后显示"启动器 1.0.1 已就绪"和"立即重启"；
    - 横幅没有关闭按钮；
    - CDN 有 `GET /launcher/Dfo.Launcher-1.0.1-win-x64.zip`，状态码 200。
  - 第 3 步：横幅显示期间，主按钮处于禁用状态；齿轮菜单的"检查并修复游戏文件"处于禁用状态；登录表单的"登录"按钮处于禁用状态，说明更新期间不能登录。"切换账号"本身是否可点，以实际为准如实记录。A-12、A-13 之后的步骤不需要登录。
  - 第 4 步：
    - 旧进程退出；
    - `Get-E2eGameProcesses` 中运行的是 `launcher\app-1.0.1\Dfo.Launcher.exe`；
    - 设置 → 关于显示"启动器 1.0.1"；
    - 没有横幅。
  - 第 5 步：
    - `Current` 为 `{1.0.1, 1.0.0, true, 0}`：新版本完成了确认；
    - `AppDirectories` 为 `app-1.0.0`、`app-1.0.1`（以及 `staging`）；
    - `BootstrapperSha256` 等于 `$e.launcher[1].bootstrapperSha256`，即引导器 1.0.1：引导器随包一起更新了。
  - 第 6 步：启动的仍是 `app-1.0.1`；`current.json` 的字节不变（已确认的版本不再写指针）。
- **取证**：`A-12-downloading.png`、`A-12-ready.png`、`A-12-after-restart.png`、第 5、6 步的 `Get-E2eGameState` 与 `current.json` 原文、引导器哈希。

### A-13 自更新失败后回退

- **前置**：A-12，启动器 1.0.1 正在运行。
- **操作**：
  1. `Add-E2eLauncherVersion -Version 1.0.2`，即损坏版本。
  2. 等横幅出现"启动器 1.0.2 已就绪"，点"立即重启"。
  3. 等 3 秒。读取 `Get-E2eFakeGameLaunch`、`Get-E2eGameState`，然后 `Stop-E2eLauncher`。此时游戏目录下运行的是假程序。
  4. `Start-E2eLauncher`（第 2 次启动），等 3 秒，读取同样的两项，然后 `Stop-E2eLauncher`。
  5. 运营发布修复版 1.0.3，以结束 K3 的循环：

         dotnet publish Launcher\Dfo.Launcher -c Release -r win-x64 --self-contained false -p:Version=1.0.3 `
           "-p:LauncherSigningPublicKey=$($e.gateway.signingPublicKey)" -o "$($e.dirs.bin)\launcher-1.0.3"
         Copy-Item $e.tools.bootstrappers.'1.0.1'.path "$($e.dirs.bin)\launcher-1.0.3\"
         Publish-E2eLauncher -Source "$($e.dirs.bin)\launcher-1.0.3" -Version 1.0.3
         Add-E2eLauncherVersion -Version 1.0.3 -Notes '修复 1.0.2'

  6. `Start-E2eLauncher`（第 3 次启动），等窗口出现，重新连接 CDP，立即读取 `Get-E2eGameProcesses`。
  7. 等横幅出现"启动器 1.0.3 已就绪"，点"立即重启"，再读取 `Get-E2eGameState`。
- **预期**：
  - 第 3 步：
    - `fake-dnf-launch.json` 的 `args` 为 `["--game-dir", <游戏目录>, "--from-update"]`，`workingDirectory` 为游戏目录；
    - `Current` 为 `{1.0.2, 1.0.1, false, 1}`，没有窗口。
  - 第 4 步：`args` 为 `["--game-dir", <游戏目录>]`，`startedAt` 比第 3 步晚；`Current` 为 `{1.0.2, 1.0.1, false, 2}`。
  - 第 6 步：
    - 引导器回退：运行的是 `launcher\app-1.0.1\Dfo.Launcher.exe`，窗口正常显示；
    - `fake-dnf-launch.json` 没有更新，`startedAt` 同第 4 步；
    - 启动器 1.0.1 确认后清理掉 `app-1.0.0`、`app-1.0.2`；
    - 随后它查到 1.0.3，横幅显示"正在下载启动器 1.0.3"。本机下载安装包不到 1 秒，常在 CDP 连上之前就已是"已就绪"，这时以 CDN 中启动器发出的那次 `GET /launcher/Dfo.Launcher-1.0.3-win-x64.zip` 为证。
  - 第 7 步：
    - 运行的是 `app-1.0.3`；
    - `Current` 为 `{1.0.3, 1.0.1, true, 0}`；
    - `AppDirectories` 只有 `app-1.0.1`、`app-1.0.3`（以及 `staging`），即版本目录只剩当前与上一版；
    - 关于页显示"启动器 1.0.3"。
  - 不做第 5 步时的已知行为（K3）：第 6 步回退到 1.0.1 后，启动器会再次强制更新到 1.0.2，`current.json` 又变成 `{1.0.2, 1.0.1, false, 0}`。可以作为补充观察记录下来，不算不通过。
- **取证**：每次读取的 `fake-dnf-launch.json`、`current.json` 原文与 `AppDirectories`，以及 `A-13-rollback.png`、`A-13-fixed.png`。

## 4. 轮次 B：应用中断后有效版本发生变化

### B-00 起环境

- **操作**：`Stop-LocalEnvironment.ps1`，然后 `Start-LocalEnvironment.ps1 -Clean -ReuseBuild`（加上与 A-00 相同的端口参数）。重新执行 `Use-E2eEnvironment`。
- **预期**：同 A-00。

### B-01 准备：下载 1.0.1

- **操作**：
  1. `Add-E2eContentVersion -Version 1.0.1`。
  2. `Set-E2eMockPvf -ContentVersion 1.0.1`，然后 `Invoke-E2eServerRefresh`。
  3. `Start-E2eLauncher`，等界面稳定。
- **预期**：标题为"发现新版本 1.0.1"，说明为"需下载 14.7 MB · 3 个文件"。

### B-02 应用到一半时失败

- **操作**：
  1. `Start-E2eFileLock -Path (Join-Path $e.dirs.game 'ImagePacks2\sprite_c.NPK')`。1.0.1 要删除这个文件，独占它之后，删除一步会失败。
  2. 点"更新"，等结束。
  3. 读取 `Get-E2eGameState`，以及 `Script.pvf`、`ImagePacks2\sprite_b.NPK`、`ImagePacks2\sprite_d.NPK` 的哈希。
- **预期**：
  - 进度区为"更新失败"，说明为"无法删除文件：ImagePacks2/sprite_c.NPK"，并带"重试"；
  - `InstalledVersion` 仍为 1.0.0，`PendingRecords` 有一项，`Version` 为 1.0.1；
  - 三个文件已经是 1.0.1 的内容：下载的文件已移动到位，删除没完成。

### B-03 有效版本变为 1.0.2

- **操作**：
  1. `Stop-E2eLauncher`，`Stop-E2eFileLock`。
  2. `Add-E2eContentVersion -Version 1.0.2`。
  3. `Set-E2eMockPvf -ContentVersion 1.0.2`，然后 `Invoke-E2eServerRefresh`。
- **预期**：`(Get-E2eGatewayContent).Version` 为 1.0.2，status 为 ready。

### B-04 重新检查与更新

- **操作**：`Start-E2eLauncher`，点"更新"，等完成。
- **预期**：
  - 标题为"发现新版本 1.0.2"，附加信息为"当前 1.0.0"。
  - 更新完成后：
    - `Compare-E2eGameFiles -Version 1.0.2 -ExtraPaths 'ImagePacks2/sprite_c.NPK'` 为空；
    - `InstalledVersion` 为 1.0.2；`PendingRecords`、`StagingFiles` 都为空。
  - 关键证据是 `sprite_b.NPK`：
    - 它在 installed（1.0.0）与目标（1.0.2）中的 sha256 相同，单比版本号不会下载它；
    - 中断时它已被写成 1.0.1 的内容；
    - 现在它回到了 1.0.0 的内容，说明差异计算并入了未提交记录（设计稿第 6.6 节）；
    - CDN 有它的 v1 对象（`objects/01/0127c342…`）的 GET。
  - `Script.pvf` 同理，回到 v1 的内容。
- **取证**：B-02 与 B-04 的 `Get-E2eGameState`、三个文件在三个时点的哈希、CDN 请求、两张截图。

## 5. 轮次 C：运营后台各页面

### C-00 起环境

同 B-00。在内置浏览器中打开 `$e.urls.admin`。

| 步骤 | 操作 | 预期 | 取证 |
|---|---|---|---|
| C-01 登录 | 先输入错误密码，再输入 `secrets.json` 中的密码 | 错误时显示"密码错误"；正确时进入概览 | `C-01-*.png` |
| C-02 概览 | 查看 | 服务端"本地测试"状态健康；游戏 1.0.0、启动器 1.0.0；公告 1；进行中活动 1；最近操作记录含绑定、添加版本、公告、活动 | `C-02-overview.png` |
| C-03 公告 | 添加 5 条公告，共 6 条；第 6 条及以后的行变暗；删除一条，先取消确认，再确认 | 列表按新到旧排列；`GET api/launcher/v2/notices` 只返回最新 5 条；操作记录中有添加与删除 | 截图，以及公开 API 的响应 |
| C-04 活动 | 新建一个进行中、开启轮播的活动；编辑名称；删除，先确认 | 看板三列按时间归类；公开 API `events` 随之变化 | 截图 |
| C-05 游戏版本 | 选择 `cdn\manifests\content-1.0.1.json`（1.9 节）→ 预检 → 填写更新内容 → 勾选三项 → 添加 | 预检显示签名 ✓、结构 ✓、版本号 ✓、CDN ✓；新增或变更 3 个、需下载 14.7 MB、不再使用的对象 3 个；不在维护中时显示提醒；添加后弹出旧对象清单（完整地址） | 每一步的截图 |
| C-06 启动器版本 | 选择 `launcher-1.0.1.json` → 预检 → 添加 | 预检显示签名、版本号、安装包校验通过；列表新增 1.0.1 | 截图 |
| C-07 服务端 | ① 维护开关：先取消二次确认，开关不变；再确认，变为维护 → 再切回开放。② PVF 横幅：此时有效版本是 1.0.1，而服务端报告的是 v1 的 PVF，所以 PVF 一行带警告图标，悬停显示三行（服务端 sha256、客户端版本号与 sha256、"PVF 不一致，请检查"），概览显示 PVF 横幅；执行 `Set-E2eMockPvf -ContentVersion 1.0.1` 并点"刷新"后，图标与横幅消失。③ 更换绑定：点"更换绑定"，回到预填了名称与地址的表单；先填错误的 token 并提交，弹出确认框，标题为"更换绑定为 本地测试（<表单里的地址>）？"，点取消则什么也不变；再提交并点"确定更换"，表单内显示 token 被拒（`token_rejected`），原绑定不变；最后填 `secrets.json` 中的 token，提交并确认，绑定成功，弹出"已绑定 本地测试"。④ `Set-E2eMockServer -Mode down` 后点刷新，显示失联，其余各项弱化；恢复 healthy | 如左 | 每个子项的截图 |
| C-08 操作记录 | 翻页。一页 20 条，做完 C-07 只有 19 条左右，不够时先用 `Set-E2eMaintenance` 开、关各一次补足 | 倒序；C-03 至 C-07 的操作都在其中 | 截图 |
| C-09 深浅色 | 切换外观 | 两种外观都可读，控制台没有错误 | 截图，以及控制台读数 |

## 6. 收尾

### Z-01 停止与残留检查

- **操作**：`powershell -ExecutionPolicy Bypass -File Tool\e2e\Stop-LocalEnvironment.ps1`，执行两次，然后做 1.5 节的残留检查，并检查各端口是否已关闭。
- **预期**：
  - 第一次输出"已结束 N 个进程"，退出码 0；第二次输出"没有正在运行的环境进程"，退出码 0；
  - 没有可执行文件位于 Root 之下的进程；
  - 四个端口都已关闭；
  - `pids.json` 已被删除。
- **取证**：两次的输出、残留检查的输出。
