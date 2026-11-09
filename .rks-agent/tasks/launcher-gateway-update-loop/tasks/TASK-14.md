# TASK-14 — 执行 e2e 验收、记录结果、更新设计稿与 README

## Task Unit Contract

- Revision: 1
- Outcome and references:
  - 按 `Document/LauncherV2-E2E.md` 在本地环境实际驱动全部步骤，逐步记录实际结果与证据。
  - 执行中发现的缺陷就地修复后重跑，或者列为已知问题。
  - 设计稿补进度、补偏差；README 更新。
  - 覆盖 RQ-055、RQ-056，以及 AC-050（执行部分）、AC-056、AC-038（真实进程部分）、AC-030（e2e 部分）。
  - 对应 Plan T-009。
- Owned boundary:
  - 任务目录 `evidence/e2e/**`
  - `Tool/e2e/**`
  - `Document/LauncherV2-E2E.md`（只修正执行中发现的流程错误）
  - `Document/LauncherV2-Design.md`
  - `README.md`
  - 执行中发现的产品缺陷，按最小修改修在所属项目里，涉及 `Launcher/**`。每处都写进 Result，并补回归测试。
- Required checks:
  - e2e 记录覆盖 `LauncherV2-E2E.md` 的每一步，每步都有实际结果与证据。证据可以是截图、日志摘录、文件哈希、HTTP 响应。
  - 修了产品代码时，解决方案构建 0 警告、全部测试通过。
- Dependencies: TASK-13
- Result review: required。这是整个任务的验收证据，记录是否真实、完整，直接决定 SC-11 能否成立；设计稿的偏差记录也需要有人核对。

## Detailed Plan

### 执行

1. 用 `Tool/e2e/Start-LocalEnvironment.ps1 -Clean` 起环境。
2. 界面驱动方式：
   - 设置环境变量 `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=<端口>` 后，从游戏目录启动 `DfoLauncher.exe`；
   - 用 Python websocket-client 走 CDP：读 DOM 断言文字与按钮状态、点击、截图；
   - 网关与 mock 用 `Tool/e2e/lib` 的 PowerShell 函数操作；
   - 文件系统的断言用哈希比对；
   - 驱动脚本放在 `Tool/e2e/`，以便重跑。
3. 后台页面那一步用内置浏览器（`mcp__Claude_Browser__*`）。
4. 每步做完就写入 `evidence/e2e/run.md`，内容包括：编号、操作、预期、实际、证据链接、结论（通过／不通过）。截图与日志放在同一目录。
5. 不通过时：
   - 能定位到产品缺陷的，修复、补测试、重跑该步以及受影响的步骤；
   - 不能在本单元修的，列为已知问题，写明影响与原因。

### 设计稿与 README

**设计稿**：
- 第 12.1 节补本次进度。
- 新增"实现偏差与说明"一节，汇总以下各项：
  - 网关只用一个监听端口，按路径区分公开 API 与后台；
  - 发布工具位于 `Launcher/Dfo.ReleaseTool`；
  - 启动器配置文件多一个 `size` 字段；
  - 本地测试环境使用 HTTP；
  - 测试信任根：发布前必须换成生产公钥（RQ-040）；
  - 每次检查都会取版本文件（Spec A-1）；
  - 启动器保留区：`.dnfupdate/`、`launcher/`、`DfoLauncher.exe` 和 `Launcher.*` 本地文件；
  - 第 6.6 节的应用记录 `applying*.json` 与差异并集（取代原先"不需要 apply journal"的说法）；
  - staging 在提交后清空；
  - 第 5 节的 `attempts`、previous 的含义、运行版本以目录名为准、`Failed` 状态阻止登录、指针损坏后的恢复规则、引导器随包更新及其残留风险；
  - ILCompiler 版本覆盖；
  - 设置文件放在游戏目录、单实例规则、确认启动不依赖网关；
  - 开始游戏前重查更新；
  - 网关侧：快照新鲜度、状态接口只认 200、失败原因的中文分类、登录限流、会话密钥目录；
  - 链接与 reparse point 按"信任本地"处理；
  - 已知限制：文件与目录互转。
- 新增"部署事项"：反向代理需要配置 ForwardedHeaders 与 Secure Cookie、会话密钥目录的权限、启动器安装包预检耗时、NativeAOT 构建需要把 vswhere 加进 PATH。
- 第 13 节的未决项按实际情况更新。

**README**：
- 把占位实现的描述改成实际的实现；
- 补上项目清单与本地环境脚本的入口。

内容只写事实与原因，不写解释性废话。

## Result

- **Outcome**：done_with_known_issues。三轮 e2e（A、B、C）与收尾 Z-01 在本机实际执行，31 步全部有实际结果与证据；15 个 RQ-054 场景 14 个通过，1 个不通过（场景 15 的 C-05，大小单位，待用户裁定）。执行中修复 1 个产品缺陷并复验。设计稿补了进度、实现偏差（第 14 节）与部署事项（第 15 节），第 13 节未决项按现状更新；README 改为实际实现。环境已用停止脚本停止，无残留进程。

- **Changed**：
  - 产品代码（缺陷修复）：
    - `Launcher/Dfo.Launcher.Gateway/Servers/ServerModels.cs`：token 被拒时的健康原因由英文 `"token"` 改为常量 `ServerProbeResult.TokenRejectedDetail = "token 被拒（401）"`。
    - `Launcher/Dfo.Launcher.Gateway.Tests/ServerBindingTests.cs`：`PollingFollowsMockMode` 断言新文字（回归测试）。
  - `Tool/e2e/launcher_cdp.py`（新）：启动器界面的 CDP 驱动，命令 `wait-page`、`state`、`wait-stable`、`wait-title`、`wait-js`、`watch`、`click`、`input`、`nav`、`shot`、`eval`、`observe`、`log`。页面地址按 `https://0.0.0.1/`（也认 `0.0.0.0`）匹配。
  - `Tool/e2e/lib/E2eApi.ps1`：
    - `Stop-E2eLauncher` 加 `-DryRun`；结束的正是选出并核对过的那一组；其中只要有一个既不在 Root 下、也不是 conhost，或者是用户数据目录不在 `<Root>\webview2` 的 msedgewebview2，就整组拒绝。
    - 新增 `Invoke-E2eUi`，在 PowerShell 中调用 `launcher_cdp.py`。
  - `Document/LauncherV2-E2E.md`（只修流程错误）：WebView2 页面地址；CDP 命令表与 `observe`；`Stop-E2eLauncher -DryRun`、`Invoke-E2eUi`；K5（单位不一致）；改过产品代码时 B 轮不用 `-ReuseBuild`；A-07 用 `observe` 取证；A-09 就绪时没有"重试"、9.3 的文字、9.4 资讯区的已知问题；A-13 第 6 步本机下载太快时的取证；C-01"密码错误"无句号；C-08 记录不足一页时先补两条；开头引用执行记录。
  - `Document/LauncherV2-Design.md`：第 12.1 节补 2026-11-09 进度；第 13 节未决项 1–3 按现状更新，新增 4（坏启动器版本的循环）、5（大小单位）、6（`NoRemoteVersion`/`TrustNotConfigured` 不能开始游戏）；新增第 14 节"实现偏差与说明"（网关、版本文件与启动器配置、内容更新、自更新与引导器、启动器界面与宿主、发布工具六个表）与第 15 节"部署事项"。
  - `README.md`：去掉占位实现的描述，改为实际实现；补项目清单、构建与信任根说明、本地环境脚本与 CDP 驱动入口。
  - 任务目录 `evidence/e2e/`：`run.md`（逐步记录与汇总）及 197 个截图、状态、日志、哈希文件。

- **Why**：
  - **9.3 判为缺陷并修复**：其他失败原因都是中文短句（TASK-11），唯独 token 被拒是英文 `token`，后台"状态"一行与概览横幅原样显示"服务端无效 token"，表达不出"被拒"。改动只换文字，不影响判定；常量便于测试引用。
  - **C-05 列为已知问题、不修**：后台 `fmtSize` 按 1024、启动器 `Format.Megabytes` 按 1000，都标"MB"。改哪一边都会改变已有界面与测试，属于口径取舍，需要用户裁定。
  - **资讯区不随"重试"重载（E2）不修**：Spec 与设计稿对资讯区的恢复时机没有要求，资讯区自己有"重试"。
  - **B 轮不用 `-ReuseBuild`**：A-09.3 改了网关代码，`bin\` 需要重新构建，复验才落在修复后的网关上。
  - **截图用 JPEG**：PNG 每张约 1.1 MB，JPEG 约 0.2 MB；DOM 状态另存 `*-state.json`，断言以它为准。
  - **`observe`**：本机数据量小，扫描（约 12 ms）和安装包下载（约 0.3 秒）都比采样间隔短，只有页面内同步记录能取到中间状态。
  - **`Stop-E2eLauncher` 加核对**：TASK-13 出过误杀 Edge 的事故。DryRun 之外再要求 WebView2 进程的用户数据目录在本环境下，选错时宁可整组不结束。
  - **设计稿只写有记录的原因**：偏差素材取自 TASK-01 至 TASK-13 的 Result 与评审；记录里没有理由的（单端口、`DfoLauncher.exe` 定名、启动器配置加 `size`）照实写"记录中没有写理由"或只写用途。

- **Checks**：
  - **逐场景（RQ-054，15 个）**：通过 14，不通过 1。
    - 通过：1 首次检查（A-01）、2 内容更新（A-04）、3 PVF 本地（A-06）、4 PVF 服务端（A-05）、5 维护（A-03、A-04）、6 失联/无效（A-09，9.3 修复后复验通过）、7 登录启动（A-02）、8 自更新（A-12）、9 回退（A-13）、10 修复（A-07）、11 无 installed（A-08）、12 对象 404（A-10）、13 路径越界（A-11）、14 中断后版本变化（B-01 至 B-04）。
    - 不通过：15 后台各页（C-05 大小数字；C-01 至 C-04、C-06 至 C-09 通过）。
  - **逐步骤（31 步）**：通过 30（A-00 至 A-13、A-09.3 复验、B-00 至 B-04、C-00 至 C-04、C-06 至 C-09、Z-01），不通过 1（C-05），未执行 0。A-09 的子步骤 9.3 首次不通过，修复后在新构建上复验通过（API 与后台横幅两处）。
  - **构建与测试**（修改产品代码后）：`dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。`dotnet test DNF-JP-86-Launcher.slnx`：162 + 321 + 657 全部通过。变异检查：把常量改回 `"token"`，`PollingFollowsMockMode` 失败；已恢复。
  - **脚本**：`Test-E2eLib.ps1` 全部通过；`E2eApi.ps1`、`E2eCommon.ps1` PowerShell 5.1 解析 0 错误；`launcher_cdp.py` 编译通过。
  - **进程安全**：
    - 每次结束进程前都先 DryRun（停止脚本 `-DryRun`；`Stop-E2eLauncher -DryRun`；冒牌网关用 `Select-E2eStopTargets` + `Stop-E2eProcessRows -DryRun`；文件占用进程先用 `Get-E2eRecordedProcess` 核对记录），列表全是本环境进程：`pids.json` 记录的 cmd 与其 conhost、`bin\` 下的 mocks 与网关、游戏目录下的启动器与假程序，以及父进程链通到启动器、`--user-data-dir` 在 `artifacts\e2e\webview2` 的 msedgewebview2。实际结束的集合每次都与 DryRun 相同。
    - 没有用 `Stop-Process`、`taskkill` 或按名字结束任何进程；没有碰 18080/18081。
    - 收尾：停止脚本两次（9 个 → "没有正在运行的环境进程"），Root 下进程 0、本环境 WebView2 进程 0、18180–18183 关闭、`pids.json` 已删除；本单元起的 `launcher_cdp.py watch` 进程 0。
  - **秘密**：后台密码与服务端 token 只在 `artifacts/e2e/secrets.json`；对 evidence、Document、README、Tool 全文搜索 0 处命中。

- **Remaining**：
  - **待用户裁定**：
    - E1 / 设计稿第 13 节待定项 5：后台与启动器的大小单位（C-05 因此不通过）。
    - 设计稿第 13 节待定项 4（坏启动器版本的循环，K3）、6（`NoRemoteVersion`、`TrustNotConfigured` 不能开始游戏）。本次 e2e 未单独观察 K3 循环（A-13 按流程先发布了 1.0.3）。
  - **已知问题（未修）**：
    - E2：网关不可达恢复后，点进度区"重试"不重载资讯区，要点资讯区自己的"重试"。
    - E3：对象 404 中止更新时，并行中的其他对象在重试时整份重新下载。
    - E4：启动器的"需下载 … · N 个文件"按待处理文件计，会比实际下载数大（B-04：3 个文件、实际 2 个）。
  - **流程中没覆盖到的**：A-12、A-13 横幅的下载进度只在 `observe` 记录或 CDN 记录里，没有截到下载中的截图（本机太快）；A-13 回退后由 1.0.1 写的确认指针被随后的 1.0.3 指针覆盖，以目录清理与 `previous` 为间接证据。
  - `artifacts/e2e` 保留 C 轮的产物（含 `bin\` 新构建），进程已全部停止，下次可以 `-Clean -ReuseBuild`。
  - 本单元未提交（按指示不 commit）。


### 快速评审

- 第 1 轮结论：changes_required。
  - 抽查 15 项执行记录，全部与证据一致，没有"声称通过但证据不支持"的步骤。
  - C-05 判为不通过、列入待裁定，处理恰当。
  - 网关缺陷的修复正确，回归测试有效。
  - 进程安全没有问题。
  - 阻塞项只有一条：设计稿漏写了前序评审交给本单元的几项残留风险。
- 主代理直接返工（只改文档）：
  - 设计稿 14.3 节：在应用记录的"原因"一栏写明"残留判定依赖网关版本只增"；新增"断线续传节奏"一行；staging 成品按 sha256 命名。
  - 设计稿 14.4 节：引导器残留风险补上三项：安装包下载器没有续传节奏、解压上限与同名归类、清理 `*.tmp`。
  - 设计稿 14.5 节：单实例按进程名激活窗口的限制。
  - README 中更新日志来源的路径写法。
  - `run.md`：A-13 回退指针的描述；E3 经评审更正后撤销（不存在多下载一份数据的问题）。
- 返工只改了文字，不涉及代码与测试，满足评审给出的最小修改，不再复审。
- 留作观察的非阻塞项：
  - 少数计数类断言没有存成证据文件（建议 3）；
  - 测试夹具中仍有旧的 `"token"` 字面值（建议 5）。

### 更正（2026-11-09，完整结果评审 N-3）

- 上文 Result 的 Remaining →"已知问题（未修）"中列出的 E3（"对象 404 中止更新时，并行中的其他对象在重试时整份重新下载"）已撤销，不是已知问题：快速评审时更正，`evidence/e2e/run.md` 已同步撤销，不存在多下载一份数据的问题。
- 本单元仍未修的已知问题只有 E2、E4。上文原文保留不改。
