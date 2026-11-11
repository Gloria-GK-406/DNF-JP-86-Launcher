# TASK-13 — 本地测试环境一键脚本、e2e 验收流程文档、发布工具接入共享规则

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 用一个脚本在干净目录下准备并启动完整的本地环境：测试密钥、各组件构建与发布、多版本的内容与启动器产物、mock CDN、mock 游戏服务端、网关初始化、已安装旧版本的游戏目录。另配一个停止脚本。
  - 编写书面 e2e 验收流程。
  - 发布工具在生成版本文件时调用共享规则，并自动跳过启动器保留路径。
  - 覆盖 RQ-053、RQ-054，以及 AC-050 中的环境与文档部分；对应 Plan T-009。实际执行放在 TASK-14。
- Owned boundary：
  - `Tool/e2e/**`（新建）
  - `Document/LauncherV2-E2E.md`（新建）
  - `Launcher/Dfo.ReleaseTool/**`
  - `Launcher/Dfo.Launcher.Updates.Tests/ReleaseTool/**`
  - `Launcher/Dfo.Launcher.Mocks/MockCdn.cs` 及其测试：只用于下文"MockCdn 记录时机"一节
  - `README.md`（只加一小节，指向环境脚本）
- Required checks：
  - 解决方案构建通过，全部测试通过。
  - 在干净的 `artifacts/e2e/` 下执行一次启动脚本：成功结束，并输出 `env.json`。随后用 HTTP 抽查网关 `status` 为 `ready`、`content` 返回 v1 版本；执行停止脚本后，所有进程都已退出。
- Dependencies：TASK-10、TASK-12
- Result review：not-required。这里是测试设施与文档，错误会在 TASK-14 实际执行 e2e 时立刻暴露；TASK-14 本身要做 result review，并且之后还有完整结果评审。

## Detailed Plan

### 发布工具

- `content` 命令扫描时，自动排除 `ContentManifestRules.IsLauncherReserved` 命中的路径，与 protect 叠加生效。TASK-12 之后，保留区包括 `.dnfupdate/`、`launcher/`、`DfoLauncher.exe`、`Launcher.ini`、`Launcher.settings.json` 和 `Launcher.preferences.json`。
- 签名之前用 `ContentManifestRules.Validate` 校验版本文件，不合格就报错退出，不写出任何产物。
- 补充测试：源目录中带有 `launcher/`、`DfoLauncher.exe`、`.dnfupdate/` 时，这些路径不会进入版本文件；源目录中有违规文件名（如 `CON.txt`）时，报错退出。

### MockCdn 记录时机（来自 TASK-12）

目前 `MockCdn` 在请求处理完成后才写记录，所以记录的顺序是完成顺序，不是请求到达的顺序。改为请求到达时就写一条记录（包含路径和 Range），状态码在处理完成后补到同一条记录上。这样 e2e 用它断言请求顺序或条数时不会出现竞态。为此补一条测试。

### 环境脚本 `Tool/e2e/Start-LocalEnvironment.ps1`（PowerShell 5.1 兼容）

参数：

| 参数 | 默认值 |
|---|---|
| `-Root` | `artifacts/e2e`，已被 git 忽略 |
| `-GatewayPort` | 18080 |
| `-CdnPort` | 18081 |
| `-GameServerPort` | 18082 |
| `-Clean` | 先清空 Root |

步骤如下。

1. **PATH 处理**：把 `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer` 加进本进程的 PATH，供 NativeAOT 链接使用（见 TASK-09 的 Result）。
2. **生成测试密钥**：用发布工具 `keygen` 写到 `Root/keys/`。生成随机的后台密码和服务端 token，写入 `Root/secrets.json`。这两个值都只存在于 Root 中，不进入仓库。
3. **构建与发布**：
   - 网关、mocks（含 FakeGame）、发布工具：`dotnet build` 或 `dotnet publish` 到 `Root/bin/...`。
   - 引导器：AOT 发布。
   - 启动器：发布三个版本，都是 framework-dependent、win-x64，并带上 `-p:LauncherSigningPublicKey=<测试公钥>`。每个发布目录里都放一份 AOT 版的 `DfoLauncher.exe`，这样引导器可以随启动器包一起更新。

     | 版本 | 说明 |
     |---|---|
     | 1.0.0 | 正常版本，`-p:Version=1.0.0` |
     | 1.0.1 | 正常版本，`-p:Version=1.0.1` |
     | 1.0.2 | 损坏版本：包内的 `Dfo.Launcher.exe` 换成 FakeGame 的 exe 改名而来（配上它的 dll 等文件），启动后不会确认，用来测试回退 |

4. **生成假客户端**：内容固定，伪随机数据用固定种子生成。共三个版本：

   | 版本 | 文件 |
   |---|---|
   | v1 | FakeGame 的全部输出（`DNF.exe` 及其依赖）；4 MiB 的 `Script.pvf`；`ImagePacks2/` 下 3 个 NPK（各 1–3 MiB，不可压缩）；一个可压缩的大文本文件；一个子目录 |
   | v2 | 改 `Script.pvf`；改 1 个 NPK；删 1 个 NPK；新增 1 个文件 |
   | v3 | 用于"中断后版本变化"的场景：部分文件回到 v1 的内容 |

5. **发布产物**：用发布工具把 v1、v2、v3 的内容（content 1.0.0、1.0.1、1.0.2，后两者带 `--base`）以及启动器 1.0.0、1.0.1、1.0.2 输出到 `Root/cdn/`，`objectBase` 和 `url-base` 都指向 mock CDN。
6. **启动后台进程**：mock CDN、mock 游戏服务端（`--pvf` 取 v1 的 `Script.pvf` 哈希）、网关。
   - 网关通过环境变量配置数据库路径、`SigningPublicKey`、`Admin__InitialPassword`、URLS。
   - 各进程的日志写到 `Root/logs/`，PID 写到 `Root/pids.json`。
   - 等每个端口都能访问后再继续。
7. **初始化网关**：通过管理 API 完成。登录；绑定服务端（名称"本地测试"）；添加 content 1.0.0（附更新内容）；添加启动器 1.0.0；添加一条公告和一个进行中、开启轮播的活动。
8. **准备游戏目录** `Root/game/`：
   - 放入 `DfoLauncher.exe`、`launcher/app-1.0.0/`（启动器 1.0.0）和 v1 客户端文件；
   - `.dnfupdate/installed.json` 写入 content 1.0.0 的签名版本文件原文；
   - `Launcher.ini` 写入 `BaseUrl=http://127.0.0.1:<GatewayPort>/`。
9. **输出 `Root/env.json`**：包含各个 URL、端口、目录、产物路径，以及 secrets 文件的位置（不写明文）。

### 停止脚本 `Tool/e2e/Stop-LocalEnvironment.ps1`

按 `pids.json` 结束进程，并顺带结束 `Root/game` 下由启动器或假游戏启动的进程。脚本可以重复执行。

### 辅助脚本 `Tool/e2e/lib/*.ps1`

供 TASK-14 使用：管理 API 调用（登录、添加版本、切换维护、设置 mock 模式、设置 PVF），以及发布新版本。

### e2e 验收流程 `Document/LauncherV2-E2E.md`

用中文写。每一步写明：编号、前置条件、操作（脚本命令或界面操作）、预期结果、取证方式。至少覆盖 Spec RQ-054 列出的全部场景：

1. 首次检查版本；
2. 内容更新（含暂停、继续、断点续传）；
3. PVF 在本地不一致时重新下载；
4. PVF 在服务端不一致时拒绝登录；
5. 维护中拒绝登录，但可以更新；
6. 服务端失联、无效；
7. 经网关登录并启动游戏，假 `DNF.exe` 记录参数；
8. 启动器强制自更新并重启（引导器随包一起更新）；
9. 自更新失败后回退；
10. 检查并修复：缺失文件和被改动的文件；
11. 没有 `installed.json` 时的提示；
12. 对象返回 404 后重新检查；
13. 路径越界的版本文件被拒绝：由网关预检拒绝，并且直接构造给启动器的情况也被拒绝；
14. 应用中断后、有效版本发生变化（用 v3）；
15. 后台各页面的主要操作，包括 TASK-06 返工后的更换绑定确认和 PVF 横幅。

文档开头写清楚如何启动和停止环境；界面驱动方式写清楚是 CDP（WebView2 远程调试端口）还是手动。

## Result

- **Outcome**：done。发布工具接入共享规则，MockCdn 改为请求到达时记录；环境脚本、停止脚本、辅助函数与 e2e 验收流程文档已完成。启动脚本在干净的 `artifacts/e2e` 下实测成功，停止脚本实测干净。

- **Changed**（均在 Owned boundary 内）：
  - 发布工具：
    - `Launcher/Dfo.ReleaseTool/SourceScanner.cs`：新增参数 `skipLauncherReserved`。为 true 时，`ContentManifestRules.IsLauncherReserved` 命中的文件跳过，命中的目录整体不遍历，与 protect 叠加生效。打包启动器目录时不用这个参数。
    - `Launcher/Dfo.ReleaseTool/ContentPublisher.cs`：
      - 扫描时跳过保留区；
      - 读文件、写对象之前，用占位哈希构造版本文件，先做一次 `ContentManifestRules.Validate`；
      - 签名之前再校验一次；
      - 不合格时报错，退出码 1，不写出任何产物。
  - 测试 `Launcher/Dfo.Launcher.Updates.Tests/ReleaseTool/ContentPublisherTests.cs`，新增 8 个用例：
    - 显式 protect 不覆盖保留区时也跳过 8 个大小写各异的保留路径，而子目录里的同名文件照常发布；
    - 默认 protect 下同样跳过；
    - `launcher/` 下的联接点不遍历；
    - `CON.txt`、`ImagePacks2/nul.NPK`、`data/LAUNCH~1.INI` 被拒，且 CDN 目录不存在，即什么都没写；
    - 非本机的 http `objectBase` 被拒、什么都没写；本机的 http `objectBase` 照常接受。
  - MockCdn：
    - `Launcher/Dfo.Launcher.Mocks/MockCdn.cs`：请求一到达就记一条，状态码在响应开始时（`OnStarting`）补到同一条上。`MockCdnRequest.StatusCode` 改为 `int?`，null 表示还没开始响应；`ReceivedAt` 现在是到达时间。
    - `Launcher/Dfo.Launcher.Updates.Tests/Mocks/MockCdnTests.cs`：新增 `RequestsAreRecordedInArrivalOrderWhileStillInProgress`。32 MiB 的 Range 请求只读响应头、不读响应体，这时它已有记录且状态码为 206；后到、先完成的请求排在它后面。原有一处断言改用 `int?[]`。
  - 新建 `Tool/e2e/`：
    - `Start-LocalEnvironment.ps1`：参数为 `-Root`、`-GatewayPort`、`-CdnPort`、`-GameServerPort`、`-RoguePort`、`-Clean`、`-ReuseBuild`；按任务文件的 9 步执行。
    - `Stop-LocalEnvironment.ps1`。
    - `lib/E2eCommon.ps1`：路径、JSON、进程、端口、HTTP。
    - `lib/E2eApi.ps1`：后台登录与管理 API、公开 API、mock 控制、CDN 请求与对象 404、发布新版本、伪造违规版本文件、冒牌网关、启动器启动与结束、游戏目录状态与逐文件比对、文件独占。
    - `E2eSigner/`：一个不在解决方案里的小控制台程序，用测试私钥给任意 JSON 签名。
    - 脚本都是 UTF-8 带 BOM、CRLF：PowerShell 5.1 按 ANSI 读取不带 BOM 的中文脚本。
  - 新建 `Document/LauncherV2-E2E.md`。
  - `README.md`：只加了"本地e2e环境"一小节。

- **Why**（实质性的本地选择）：
  - **发布工具校验两次**：
    - 第一次在读任何源文件之前，只检查路径、`objectBase`、protect 与重复。这样违规时连对象都不写；设备名之类的路径在旧版 Windows 上用普通路径会打开设备，也不去打开它们。
    - 第二次在签名之前，对最终的版本文件完整校验。
    - 副作用：`objectBase` 现在必须是 https，http 只限本机，与网关和启动器的规则一致。以前非本机的 http 会产出一份两端都拒绝的版本文件。
  - **MockCdn 在 `OnStarting` 补状态码**：任务文件写的是"处理完成后补"。在 `OnStarting` 补更早：调用方收到响应头时，记录里已经有状态码，响应体是否写完无关紧要。没开始响应就断开的请求，状态码保持 null。
  - **测试数据**：
    - v2 新增的 `sprite_d.NPK` 取 8 MiB，使 v1→v2 需下载 14 MiB；限速 2 MB/s 时下载持续约 7 秒，界面上来得及暂停与继续。
    - 文本文件约 2 MiB，可压缩。
    - v3 让 `Script.pvf` 与 `sprite_b.NPK` 回到 v1 的内容。`sprite_b` 是"应用中断后有效版本变化"场景的关键证据：installed 与目标的哈希相同，只有并入未提交记录才会重新下载它。
  - **两版引导器**：用 `-p:Version=1.0.0`、`-p:Version=1.0.1` 各做一次 AOT 发布，哈希不同。这样 A-12 能用哈希观察到"引导器随包更新"。损坏版 1.0.2 包内带引导器 1.0.1。
  - **游戏目录**：直接写好 `launcher/current.json` 为 `{1.0.0, null, true, 0}`。自更新只在 `current.json` 存在时启用，不依赖首次启动时由引导器恢复。
  - **网关轮询间隔设为 2 秒**（`Gateway__PollIntervalSeconds=2`），mock 模式切换后状态变化更快。`env.json` 的 `gateway.pollIntervalSeconds` 记录了这个值。
  - **后台进程经 `cmd.exe /c` 以 ShellExecute 启动**，由 cmd 重定向日志：
    - 实测：用 `Start-Process -RedirectStandardOutput` 时，`powershell -File Start-LocalEnvironment.ps1 > log` 会一直挂住，直到环境停止，因为常驻进程继承了调用方的管道句柄。
    - 只清掉本进程标准句柄的继承标志也无效（用 ping 做了隔离验证）。
    - 改用 ShellExecute 后不继承任何句柄，同样的调用 35.5 秒返回。
    - `pids.json` 记录外层 cmd 的 PID，停止时按进程树结束。
  - **停止脚本**：
    - 结束 `pids.json` 记录的进程（按 PID 与启动时间核对），以及可执行文件位于 Root 之下的一切进程，连同子进程；
    - 子进程只认创建时间不早于父进程的，起因见 Checks 中的误杀记录。
  - **违规版本文件交给启动器的方式**：第二个 mock CDN 静态托管当前网关各接口的快照，只把 `content` 换成伪造的版本文件，称为冒牌网关，不另写服务端代码。
    - 用一个临时程序验证过：启动器的 `GatewayClient` 能从它读出 status、notices、changelog、content。程序在 scratchpad，没有进仓库。
  - **签名小工具 `E2eSigner`**：发布工具只产出合规的版本文件，构造越界路径需要能签任意 JSON 的工具。放在 `Tool/e2e/`，不进解决方案，由启动脚本构建到 `artifacts/e2e/bin`。
  - **`-ReuseBuild`**：保留 `bin/` 与 `keys/`。e2e 按三轮执行，每轮都要从全新的网关状态开始（版本只增），重置一次约 8 秒。
  - **e2e 文档分三轮**：A 是启动器主流程，B 是应用中断后版本变化，C 是后台页面。分轮是为了避免版本只增造成的相互干扰。
    - A-13 在第 3 次启动前先发布修复版 1.0.3，回退后的状态才稳定可取证。
    - 不发布修复版时的"回退后再次强制更新"按已知行为记录（TASK-09 待裁定）。

- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx` 连跑两次，结果相同：Dfo.Launcher.Tests 162、Gateway.Tests 321、Updates.Tests 655（原 646，新增 9），全部通过。
  - 变异检查：去掉保留区跳过和首次校验后，`ContentPublisherTests` 有 8 个失败；已还原，重新构建并通过。
  - 启动脚本实测：
    - **首次（干净目录）**：`artifacts/e2e` 原本不存在。执行后打印"本地环境已就绪"，退出码 0，用时 35.1 秒。
      - 构建、密钥、三个内容版本与三个启动器版本都已发布；
      - mock CDN、mock 服务端、网关已启动，网关已初始化；
      - 游戏目录已准备好；
      - `env.json` 中 `ready` 为 true。
    - **最终版脚本完整重建**：`-Clean`，删掉 `bin/` 后重建，且输出用管道接收。用时 35.2 秒，调用方 35.5 秒返回，退出码 0。
    - **`-Clean -ReuseBuild`**：7.9–8.0 秒。
    - **失败路径**：故意让 mock 服务端与 CDN 抢同一个端口。打印"启动失败：绑定服务端……not_a_server"，自动停止已启动的进程，退出码 1，无残留。
    - **Root 不为空且未加 `-Clean`**：报"Root 不为空……"，什么都不动。
  - HTTP 抽查：首次运行与最终运行各做一次，结果相同。
    - `GET status`：200，`{"status":"ready","server":{"launch":"a21","channel":{"host":"127.0.0.1","port":7001},"registration":true}}`。
    - `GET content`：200，`version` 为 1.0.0，与 `cdn/manifests/content-1.0.0.json`、游戏目录的 `installed.json` 字节完全相同。
    - `GET launcher`：1.0.0。
    - 后台：
      - 未登录访问 `overview` 返回 401；
      - 错误密码返回 401；
      - 用 `secrets.json` 的密码登录返回 200 `{"authenticated":true,"initialized":true}`；
      - `overview`：维护关闭，服务端"本地测试" healthy，游戏 1.0.0，启动器 1.0.0，公告 1，进行中活动 1；
      - `/admin/` 页面返回 200。
  - 辅助函数实测，都返回了预期结果：
    - 1.0.1 预检：有效，变更 3 个文件，需下载 14 680 064 字节，不再使用的对象 3 个。
    - 伪造的 `../evil.txt` 与 `CON.txt` 版本文件：预检都是 `invalid_manifest`。
    - mock 服务端 down：`unreachable`（"网络错误"），status 为 unavailable/server；恢复后为 ready。
    - PVF 改成 1.0.1 的：unavailable/pvf；改回后为 ready。
    - 维护开：maintenance；维护关：ready。
    - 经网关注册返回 201，登录返回 200；mock 记录的 `X-Forwarded-For` 为 127.0.0.1，token 正确。
    - 对象挪开后返回 404，挪回后返回 200；CDN 请求按到达顺序记录。
    - 冒牌网关：status 返回 200，content 是伪造的 9.0.0。
    - 文件独占期间，删除该文件抛 IOException；解除后文件仍在。
    - `Compare-E2eGameFiles`：对 1.0.0 为 0 处不一致，对 1.0.1 为 3 处。
    - 损坏版 1.0.2 的 `Dfo.Launcher.exe` 与假游戏 `DNF.exe` 哈希相同；在临时目录运行时写出 `fake-dnf-launch.json`，收到 stop 文件后退出 0。
    - 两版启动器的 `Dfo.Launcher.dll` 都含测试公钥，版本分别为 1.0.0、1.0.1；包内引导器与对应的 AOT 产物哈希相同；两版引导器哈希不同。
  - 停止脚本实测：
    - 最终一次停止时，冒牌网关与文件独占进程都在运行。结束了 14 个进程：4 个 cmd、4 个 conhost、3 个 mocks、1 个网关、1 个占用文件的 powershell，用时 1.4 秒，退出码 0。
    - 之后 Root 之下没有任何进程，cmd 外壳为 0，独占文件的进程已结束，18180–18183 四个端口都已关闭，`pids.json` 已删除。
    - 再执行一次：输出"没有正在运行的环境进程"，退出码 0。
  - 仓库中没有密钥和密码：
    - 对已跟踪与未跟踪的 538 个文件，全文搜索本次的后台密码、服务端 token 与私钥，0 处命中；
    - `artifacts/e2e/secrets.json` 被 `.gitignore` 的 `artifacts/` 忽略。
  - **验证中的误杀，需要告知用户**：第一版停止逻辑按 `ParentProcessId` 递归找子进程，没有考虑 PID 复用。在一次失败路径测试中，它把 11 个 `msedge.exe` 当成环境进程的子进程结束了：这些进程的父进程早已退出，它的 PID 恰好被新起的 mocks 进程复用。
    - 修正：子进程必须创建时间不早于父进程。
    - 修正后用合成进程表验证过：先于父进程创建的"子进程"不会被选中。之后三次停止都只结束了环境自己的进程。
    - 被结束的 Edge 进程无法恢复，用户可能需要重新打开浏览器。

- **Remaining**：
  - **K1，会阻塞 e2e 第 7 步**：mock 服务端签发的票据是小写十六进制（`MockGameServer` 用 `Convert.ToHexStringLower`），启动器拼 A21 参数时要求 `^[0-9A-F]{32}$`；真实服务端用 `Convert.ToHexString`，签发的是大写。按现状，"开始游戏"会失败，显示"无法启动游戏，请检查文件和权限后重试。"。`MockGameServer.cs` 不在本单元边界内，已写进 e2e 文档第 0 节，由 TASK-14 修复。
  - **默认端口冲突**：本机 18080、18081 被 `E:\Project\DNF\.task-evidence\party-290-20261108\server\Dfo.Server.Host.exe` 占用，那不是本单元的进程，所以没有动它。本单元的实测改用 18180–18183。脚本默认值仍按任务文件为 18080–18082，文档第 0 节写明了换端口的方法。
  - **e2e 文档未经执行**：其中的界面文字与预期状态，是读组件与 shell 代码得出的，例如"需下载 14.7 MB · 3 个文件"、横幅文字、回退时的指针形状。TASK-14 执行时以实际为准，并按其边界修正文档。
  - **过时的注释**：`Updates.Tests/Updates/ContentScenario.cs` 的注释仍说 MockCdn 在响应结束后才记录。现在已改为到达即记，但那个文件不在本单元边界内，没有改。它用客户端侧记录的做法仍然成立。
  - **日志编码**：网关与 mock 的日志按系统代码页写出（中文 Windows 为 GBK），文档注明用 `Get-Content -Encoding Default` 读。
  - **README 的旧描述**："界面结构"一节仍是占位实现的旧描述，按计划由 TASK-14 更新。
  - **`artifacts/e2e` 的现状**：保留最终一次运行的产物，进程已全部停止。TASK-14 用 `-Clean` 或 `-Clean -ReuseBuild` 起环境即可。

### 第 2 轮（评审 changes_required 后返工）

- **改了什么**：
  - **B1 结束进程不再误杀**（`Tool/e2e/lib/E2eCommon.ps1`）：
    - 删除 `Stop-E2eProcessTree` 与按创建时间推断父子关系的做法。
    - `Select-E2eStopTargets` 只负责选，不结束任何进程。起点有两类：`pids.json` 记录中 PID、启动时间（误差小于 1 毫秒）、可执行文件三者都与快照一致的进程；可执行文件在指定目录之下的进程。沿 ParentPid 向下展开时只收两类后代：可执行文件在 Root 之下的，以及 `conhost.exe`、`msedgewebview2.exe`。其他后代连同它们的后代都不收。本进程永远不收。
    - `Stop-E2eProcessRows`：对每一行先 `Get-Process -Id`、打开句柄，再用这个句柄核对启动时间（误差小于 1 毫秒）与可执行文件，可执行文件用 `QueryFullProcessImageName` 读取；全部核对完，再按先子后父的顺序对 Process 对象调用 `Kill()`。不再使用 `Stop-Process -Id`；核对不通过或已退出的跳过；带 `-DryRun` 时只核对、不结束。
    - `Get-E2eRecordedProcess` 同时核对 PID、启动时间与可执行文件，返回已打开句柄的 Process。`pids.json` 的每条记录增加 `path` 字段。时间比较改为 DateTime 比较，不再比较字符串。脚本开头注明"只支持 Windows PowerShell 5.1"。
    - `Get-E2eProcessTable` 去掉了 `CommandLine`。
    - `E2eApi.ps1`：`Stop-E2eFileLock` 直接对 `Get-E2eRecordedProcess` 返回的对象调用 `Kill()`；`Stop-E2eLauncher`、`Stop-E2eRogueGateway` 改用上面两个函数。
  - **B2 停止脚本校验 Root**：新增 `Assert-E2eRoot`，启动脚本与停止脚本共用。检查内容：不能是仓库目录、仓库的上级或盘符根；指定 `-RequireMarker` 时还必须有 `.dfo-e2e-root` 标记文件。停止脚本先做路径检查，Root 存在时再检查标记；不通过时退出码 2，不结束任何进程。停止脚本另加了 `-DryRun`。
  - **自检脚本**：新增 `Tool/e2e/Test-E2eLib.ps1`。它用合成进程表检查选择规则，用自己启动的 ping 检查"先打开句柄、核对、再结束"，并检查 Root 校验。
  - **token 不再经命令行传入**：`Dfo.Launcher.Mocks` 的 `gameserver` 没给 `--token` 时，从环境变量 `DFO_MOCK_SERVER_TOKEN` 读取（`MockCli.TokenEnvironmentVariable`；`RunAsync` 可以注入环境变量读取函数）。启动脚本改用这个环境变量。`MockCliTests` 新增 2 个用例：token 从环境变量读取；两者都没有时报用法错误。
  - **WebView2 用户数据隔离**：`Start-E2eLauncher` 设置 `WEBVIEW2_USER_DATA_FOLDER=<Root>\webview2`。`env.json` 增加 `dirs.webView2`。
  - **默认端口**改为 18180、18181、18182、18183。
  - **K1**：`MockGameServer` 的票据改为 `Convert.ToHexString`，即 32 位大写十六进制，与真实服务端一致。`MockGameServerTests` 改为断言 `^[0-9A-F]{32}$`。
  - **文档** `Document/LauncherV2-E2E.md`：
    - 1.5 节按新规则重写；
    - 端口表、1.1、1.2、1.3、1.6、1.8 同步更新；
    - K1 标为已修复，K2 改为说明默认端口为何定为 18180 起；
    - A-02 去掉了"K1 未修复时"的前置条件。
- **改动文件**：`Tool/e2e/lib/E2eCommon.ps1`、`Tool/e2e/lib/E2eApi.ps1`、`Tool/e2e/Start-LocalEnvironment.ps1`、`Tool/e2e/Stop-LocalEnvironment.ps1`、`Tool/e2e/Test-E2eLib.ps1`（新）、`Launcher/Dfo.Launcher.Mocks/MockCli.cs`、`Launcher/Dfo.Launcher.Mocks/MockGameServer.cs`、`Launcher/Dfo.Launcher.Updates.Tests/Mocks/MockCliTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/Mocks/MockGameServerTests.cs`、`Document/LauncherV2-E2E.md`。
- **为什么这样取舍**：
  - **核对可执行文件用 `QueryFullProcessImageName`，不用 `Process.Path`**：第一次真实启动时，网关外层 cmd 刚创建，读 `Process.Path` 就失败了。`Process.Path` 要枚举模块，进程刚创建时会暂时失败，核对因此失败，脚本误判网关已退出（详见 Checks）。改为用已打开的句柄读完整路径后，连续 25 个进程、每个启动后立即核对 10 次，250 次全部成功。
  - **白名单的残留风险**：白名单只对"已确认属于环境的进程"的后代生效。如果一个 conhost 或 msedgewebview2 的父进程已退出，而那个 PID 恰好被环境进程复用，它仍会被选中。conhost 与 WebView2 进程会随宿主进程结束而退出，这种情况在实际中几乎不会出现，但不能完全排除。
  - **WebView2 用户数据目录**：启动器代码在 `BlazorWebViewInitializing` 中显式指定了 `UserDataFolder`。实测 `WEBVIEW2_USER_DATA_FOLDER` 仍然生效：浏览器进程的 `--user-data-dir` 为 `artifacts\e2e\webview2\EBWebView`，6 个 msedgewebview2 进程都用这个目录，`%LOCALAPPDATA%\DfoLauncher\WebView2` 的修改时间不变。启动器代码未改。
- **Checks**：
  - `Test-E2eLib.ps1`：32 项全部通过，退出码 0。在启动真实环境之前先跑过一次；改用 `QueryFullProcessImageName` 后又跑了一次。以下合成情形都没有被选中：
    - PID 被复用且创建时间与父进程相等的 chrome.exe；
    - 时间回拨（比父进程早一小时）的 notepad.exe；
    - 作为后代的 explorer.exe，以及它下面的 notepad.exe 与 conhost.exe；
    - 不在 Root 下的 msedge.exe；
    - 启动时间不符的记录及其子进程；
    - 可执行文件不符的记录；
    - 没有 `path` 的旧记录；
    - 无关的 msedgewebview2.exe；
    - 本进程。

    其他检查项：
    - 应选中的 6 个进程恰好被选中，顺序为先子后父；
    - ping 的启动时间差 5 毫秒、或可执行文件不符时，都被跳过，进程仍在；
    - DryRun 只列出不结束；
    - 核对通过时用句柄结束；
    - Root 为仓库目录、仓库上级或盘符根时都被拒；没有标记文件时，停止脚本退出码为 2。
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。`dotnet test`：162、321、657 全部通过；Updates.Tests 原 655，新增 2 个。
  - **真实运行**：
    - **第一次启动失败**：`-Clean`，默认端口。网关已经在启动（日志里已写出账号初始化），但等待端口时 `Process.Path` 暂时读不出，核对失败，脚本误判网关已退出，打印"启动失败"，并自动执行停止。这次停止结束了 7 个进程：2 个 mocks、1 个网关、2 个 cmd、2 个 conhost，全部是本环境的进程。修正核对方式后再启动了一次，下面是那一次完整的启动与停止。
    - **启动**：`powershell -File Start-LocalEnvironment.ps1 -Clean`，输出用管道接收，默认端口 18180–18183。打印"本地环境已就绪"，退出码 0，用时 34.7 秒，调用方 35.2 秒返回。
    - 运行中的抽查：
      - `status` 为 ready；`content` 为 1.0.0；后台登录 200；
      - 两个 gameserver 相关进程（cmd 与 mocks）的命令行里都没有 token；
      - 经网关注册返回 201、登录返回 200，票据为 `2A74B0627D7F461E80FC857557986612`，即 32 位大写；
      - `pids.json` 中的三条记录都带 `path`（`C:\Windows\System32\cmd.exe`）；
      - 用 `Start-E2eLauncher -CdpPort 0` 启动启动器，用于验证 WebView2 用户数据隔离（结果见上文）。
    - **DryRun**：`Stop-LocalEnvironment.ps1 -DryRun` 列出 16 个进程，先子后父：
      - conhost.exe (45952)、Dfo.Launcher.Mocks.exe (43320)、cmd.exe (9092)
      - conhost.exe (49304)、Dfo.Launcher.Mocks.exe (54032)、cmd.exe (53828)
      - conhost.exe (36740)、Dfo.Launcher.Gateway.exe (33308)、cmd.exe (44324)
      - msedgewebview2.exe：35372、57740、37984、54160、30668、39044，可执行文件都在 `C:\Program Files (x86)\Microsoft\EdgeWebView\Application\157.0.4341.42\`，是启动器的子孙进程
      - Dfo.Launcher.exe (49748)，位于 `artifacts\e2e\game\launcher\app-1.0.0\`

      逐一核对：全部属于本环境，即 mocks、网关及其 cmd 外壳与 conhost，以及启动器和它的 WebView2。
    - **停止**：结束的 16 个进程与 DryRun 列表完全相同，用时 1.6 秒，退出码 0。
    - **停止前后的进程表对比**：用 PID 加创建时间作为键，停止前后两次快照之间消失的进程有 16 个，全部在停止列表中；不在列表中而消失的进程有 0 个，即本会话之外没有任何进程被结束。快照存在 scratchpad 的 `round2-before.csv`、`round2-after.csv`。
    - 停止之后：Root 之下没有任何进程；18180–18183 都已关闭；`pids.json` 已删除；用户的 `Dfo.Server.Host.exe` 仍在运行。
- **Remaining**：
  - 白名单后代的残留风险，见上文"为什么这样取舍"。
  - 第 1 轮 Remaining 中的 K1 与"默认端口冲突"两项已在本轮处理；其余各项不变。

### 评审记录

- **评审级别**：执行中误结束了用户的 11 个 `msedge.exe`，主代理因此把 result review 从 not-required 提为 required，并已告知用户。
- **第 1 轮**：changes_required。
  - B1：按 PID 结束进程，PID 可能已被复用；创建时间启发式也有漏洞。
  - B2：停止脚本不校验 Root。
- **第 2 轮**：changes_required。
  - B1 中的 PID 复用和 B2 已彻底解决。
  - 剩下 R2-1：白名单中的后代没有核对创建时间，父 PID 被复用后挂到环境进程下的孤儿会被误选。
  - 另外发现 RoguePort 默认值没有改。
- **第 3 轮**：主代理直接修复，改动如下。
  - `E2eCommon.ps1`：不在 Root 下、只凭白名单名字收入的子进程，必须满足 `Created >= 父进程 Created`。
  - `Start-LocalEnvironment.ps1`：RoguePort 默认改为 18183，并纳入端口占用检查。
  - `Test-E2eLib.ps1`：补"孤儿 msedgewebview2 及其子进程不被选中"的合成用例。
  - 文档 1.5 节同步更新。
  - 检查：PowerShell 5.1 解析 0 错误；`Test-E2eLib.ps1` 全部通过，两条孤儿用例都通过。只结束了自测自己启动的 ping 进程。
  - 评审给出的放行条件是"改完 R2-1 即 approved"，已满足。
- **契约修正**：K1（mock 票据改成大写）这次在 `Launcher/Dfo.Launcher.Mocks/MockGameServer.cs`、`MockCli.cs` 及其测试里修。这两处超出了本单元原本的 Owned boundary，但在主代理第 2 轮返工清单中已获准，事后补记在此；原计划由 TASK-14 修的这项因此提前完成。
