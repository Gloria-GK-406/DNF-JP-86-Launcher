# 启动器 V2 e2e 执行记录（TASK-14）

- 流程：`Document/LauncherV2-E2E.md`。执行日期 2026-11-09，分支 `task/launcher-gateway-update-loop`。
- 环境：`Tool/e2e/Start-LocalEnvironment.ps1`，默认端口 18180–18183，Root `artifacts/e2e`。
- 启动器界面：`Tool/e2e/launcher_cdp.py`（CDP，端口 9333），在 PowerShell 中经 `Invoke-E2eUi` 调用（`Tool/e2e/lib/E2eApi.ps1`）。
- 运营后台：内置浏览器（`mcp__Claude_Browser__*`）。
- 截图为 JPEG（质量 85），文件名 `<步骤>-<说明>.jpg`；`*-state.json` 是同一时刻 `launcher_cdp.py state` 读出的 DOM 状态。
- 结束进程只用 `Stop-LocalEnvironment.ps1`、`Stop-E2eLauncher`、`Stop-E2eRogueGateway`、`Stop-E2eFileLock`；每次停止前先 `-DryRun`（`Stop-E2eLauncher` 在本单元加了 `-DryRun`，并拒绝结束不属于环境的进程）。

结论栏：通过 / 不通过 / 未执行。

## 轮次 A

### A-00 起环境

| 项 | 内容 |
|---|---|
| 操作 | 先 `Stop-LocalEnvironment.ps1 -DryRun`：将结束 0 个进程。然后 `Start-LocalEnvironment.ps1 -Clean`（完整构建），默认端口 |
| 预期 | "本地环境已就绪"、退出码 0；`env.json` ready；status 为 ready + a21 + 7001 + registration；content 1.0.0 |
| 实际 | 打印"本地环境已就绪"，退出码 0，用时 37.2 秒（调用方 37.7 秒返回）。`env.json` 的 `ready` 为 True。`Get-E2eGatewayStatus` = `{"status":"ready","server":{"launch":"a21","channel":{"host":"127.0.0.1","port":7001},"registration":true}}`；`(Get-E2eGatewayContent).Version` = 1.0.0，launcher 1.0.0 |
| 证据 | `A-00-start.txt` |
| 结论 | 通过 |

### A-01 首次检查版本

| 项 | 内容 |
|---|---|
| 操作 | N0 = `(Get-E2eCdnRequests).Count` = 4；`Start-E2eLauncher`，`wait-stable`；切到"更新日志"（两条都点开看）和"设置 → 关于" |
| 预期 | 见流程 A-01 |
| 实际 | 胶囊"服务器正常"、`data-s=ok`；标题"游戏已是最新"，附加信息 `1.0.0`，说明"启动器 1.0.0"；主按钮"开始游戏" disabled；提示"请先在右侧登录"；无横幅。资讯区：轮播 1 张"本地测试活动"，标签只有"公告""活动"，公告"本地测试服开放"。更新日志两条："1.0.0 启动器"（备注"首个启动器版本"）、"1.0.0 游戏"（备注 `首个版本\n- 初始客户端文件`，`.notes` 的 `white-space` 为 `pre-wrap`，截图中两行显示）。关于："启动器 1.0.0 · 游戏内容 1.0.0"。CDN 请求数仍为 4。`Get-E2eGameState`：Current `{1.0.0, null, true, 0}`，AppDirectories 仅 `app-1.0.0`，引导器 sha256 `630d93f8…` 等于 `bootstrappers.'1.0.0'.sha256` |
| 证据 | `A-01-home.jpg`、`A-01-home-state.json`、`A-01-changelog.jpg`、`A-01-changelog-game.jpg`、`A-01-changelog-state.json`、`A-01-changelog-game-state.json`、`A-01-about.jpg`、`A-01-game-state.json` |
| 结论 | 通过 |
| 备注 | 流程 1.8 节写的页面地址前缀 `https://0.0.0.0/` 与实际不符：WebView2 页面为 `https://0.0.0.1/`。`launcher_cdp.py` 两者都认，流程文档已修正 |

### A-02 经网关注册、登录并启动游戏

| 项 | 内容 |
|---|---|
| 操作 | 设置 → 游戏 → "保持打开"；"注册账号"填 `e2e01` / `Passw0rd-e2e` ×2 → 注册；登录表单填写、勾选"记住账号和密码" → 登录；点"开始游戏"（同时 `watch` 以 0.2 秒采样）；`Stop-E2eFakeGame` |
| 预期 | 见流程 A-02 |
| 实际 | "游戏启动后"按下的是"保持打开"。注册后 `.acct .notice` = "账号注册成功，请登录。"。登录后账号卡显示 `e2e01`、"已记住账号和密码"，主按钮"开始游戏"可用。点击后采样序列：0.89 秒"正在登录并启动游戏"（主按钮"启动中…" disabled）→ 1.13 秒"游戏运行中"（主按钮"游戏运行中" disabled）。`fake-dnf-launch.json`：`workingDirectory` = 游戏目录；`args` 1 个元素 `9?127.0.0.1?7001?100001?<ticket>?1?0?6?0?2?1???0?0?0?9n2b1c8r3w7y?0?0?0?0?0?2?0?0?0?0?0?0?0?0?0?0?0?4D87`，与流程给出的格式正则全匹配（mId 6 位、票据 32 位大写十六进制；提交前票据已打码为 `<ticket>`，这里与 `A-02-fake-dnf-launch.json` 相同）。mock 服务端请求：`/api/launcher/v1/register` 201 `e2e01`、`/api/launcher/v1/login` 200，两条 `authorizationValid` true、`forwardedFor` 127.0.0.1。`Stop-E2eFakeGame` 后 372 ms 假 `DNF.exe` 退出，607 ms 时读到主按钮已回到"开始游戏"（可用），标题"游戏已是最新" |
| 证据 | `A-02-registered.jpg`、`A-02-signed-in.jpg`、`A-02-signed-in-state.json`、`A-02-watch.jsonl`、`A-02-running.jpg`、`A-02-fake-dnf-launch.json`、`A-02-mock-server-requests.json`、`A-02-after-exit.jpg` |
| 结论 | 通过 |
| 备注 | 第 4 步中间态的主按钮文字是"启动中…"（流程只写了进度区标题），如实记录 |

### A-03 维护中拒绝登录

| 项 | 内容 |
|---|---|
| 操作 | `Set-E2eMaintenance -Enabled $true`；不重启，等启动器定时刷新；`Invoke-E2eGatewayLogin -LoginId e2e01 -Password Passw0rd-e2e` |
| 预期 | 见流程 A-03 |
| 实际 | status = `{"status":"maintenance"}`。启动器在 49 秒后自行刷新：胶囊"维护中"、`data-s=warn`（`title`"服务器维护中"）；标题"服务器维护中"，无说明、无"重试"；主按钮"开始游戏" disabled；`.bar .hint` 为空；账号卡仍为 `e2e01`。登录返回 503 `{"code":"maintenance","message":"服务器维护中。"}`；mock 服务端请求数前后都是 2，没有转发 |
| 证据 | `A-03-maintenance.jpg`、`A-03-maintenance-state.json`、`A-03-login-response.txt` |
| 结论 | 通过 |

### A-04 维护中可以更新：暂停、继续、断点续传

| 项 | 内容 |
|---|---|
| 操作 | 设置 → 下载与更新 → "2 MB/s"；`Add-E2eContentVersion -Version 1.0.1`；重启启动器（`Stop-E2eLauncher -DryRun` 列出 6 个 msedgewebview2 + 1 个 Dfo.Launcher.exe，WebView2 的父进程链与 `--user-data-dir` 都在本环境，随后实际结束同样 7 个）；N1 = 7；点"更新"，2 秒后点"暂停"；列 staging，3 秒后再列；点"继续"，2 秒后 `Stop-E2eLauncher`（之前 DryRun 列表相同）；再列 staging；`Start-E2eLauncher`，点"更新"等完成；限速改回"不限" |
| 预期 | 见流程 A-04 |
| 实际 | 添加返回 201，响应里没有 `warning` 字段（维护中），预检 `changedFiles` 3、`downloadBytes` 14680064、`removedFiles` 1、`unusedObjects` 3 个。第 3 步：标题"发现新版本 1.0.1"，附加信息"当前 1.0.0"，说明"需下载 14.7 MB · 3 个文件"，主按钮"更新"可用，胶囊"维护中"。第 4 步：下载中标题"正在下载 1.0.1"，附加信息"5.0 MB / 14.7 MB · 2.1 MB/s · 剩余 5 秒"，主按钮"暂停"；暂停后"已暂停 1.0.1"，附加信息"5.5 MB / 14.7 MB"，主按钮"继续"。第 5 步：3 个 `.part`（Script.pvf 1838873、sprite_d 1904409、sprite_b 1773337 字节），3 秒后长度完全相同。第 6 步：继续后 CDN 出现 3 条 206：`5b29…` `bytes=1904409-`、`d598…` `bytes=1773337-`、`2994…` `bytes=1838873-`，与第 5 步长度一致。第 7 步：Script.pvf、sprite_b 已下完（去掉了 `.part`），`5b29…​.part` 为 4001561 字节，不小于 1904409。第 8 步：标题仍是"发现新版本 1.0.1"（说明仍是 14.7 MB · 3 个文件）；更新后 CDN 只新增 1 条 `GET 5b29… bytes=4001561-` 206，已下完的两个对象没有再请求。第 9 步：进度区回到"服务器维护中"；`InstalledVersion` 1.0.1，`PendingRecords`、`StagingFiles` 为空；`Compare-E2eGameFiles -Version 1.0.1 -ExtraPaths sprite_c` 0 处；`installed.json` 与 `content-1.0.1.json` sha256 相同（`681a606a…`）。限速改回"不限" |
| 证据 | `A-04-add-content-1.0.1.txt`、`A-04-update-available.jpg`/`-state.json`、`A-04-watch-download.jsonl`（0.25 秒采样）、`A-04-downloading.jpg`/`-state.json`、`A-04-paused.jpg`/`-state.json`、`A-04-staging-paused.txt`、`A-04-staging-after-kill.txt`、`A-04-restart.jpg`/`-state.json`、`A-04-cdn-requests.json`（N1 之后全部）、`A-04-done.jpg`/`-state.json`、`A-04-game-state.json`、`A-04-compare.txt` |
| 结论 | 通过 |
| 备注 | 速度：界面显示值在 2.1–2.5 MB/s 之间（刚开始或刚继续时偏高）；按采样算，t=1.12 s 的 1.3 MB 到 t=3.02 s 的 5.0 MB，平均 1.95 MB/s，与 2 000 000 B/s 的限速一致。三个对象是并行下载的，所以第 5 步有 3 个 `.part` |

### A-05 PVF 在服务端不一致时拒绝登录

| 项 | 内容 |
|---|---|
| 操作 | `Set-E2eMaintenance -Enabled $false`、`Invoke-E2eServerRefresh`；不重启，等启动器刷新；`Invoke-E2eGatewayLogin`；恢复：`Set-E2eMockPvf -ContentVersion 1.0.1`、`Invoke-E2eServerRefresh`，等启动器刷新 |
| 预期 | 见流程 A-05 |
| 实际 | status = `{"status":"unavailable","reason":"pvf"}`；`Get-E2eServer).pvf` = `{serverPvf: 9b2a…, clientVersion: 1.0.1, clientPvf: 2994…, pvfMatch: false}`。启动器 20 秒后刷新：胶囊"服务器不可用"（`data-s=warn`）；标题"服务器数据与客户端版本不一致，暂时无法登录"，无"重试"；"开始游戏" disabled。登录 503 `{"code":"pvf_mismatch",…}`，mock 请求数前后都是 2。恢复后 status 回到 ready，启动器 53 秒后刷新为"服务器正常"，进度区"游戏已是最新"、附加信息 `1.0.1`，"开始游戏"可用（已登录） |
| 证据 | `A-05-status-server.json`、`A-05-pvf-mismatch.jpg`/`-state.json`、`A-05-login-response.txt`、`A-05-restored.jpg`/`-state.json` |
| 结论 | 通过 |

### A-06 PVF 在本地不一致时重新下载

| 项 | 内容 |
|---|---|
| 操作 | `Stop-E2eLauncher`（DryRun 与实际均为 6 个 msedgewebview2 + Dfo.Launcher.exe 41228）；`Script.pvf` 前 16 字节写 0（长度 4194304 不变）；N = 14；`Start-E2eLauncher`；点"更新"等完成 |
| 预期 | 见流程 A-06 |
| 实际 | 第 3 步：标题"发现新版本 1.0.1"，附加信息"当前 1.0.1"，说明"需下载 4.2 MB · 1 个文件"，主按钮"更新"（不能开始游戏）。第 4 步：CDN 只新增 1 条 `GET /objects/29/2994d1fb…` 200；`Script.pvf` 哈希从 `a0d5f5c4…`（改动后）回到 `2994d1fb…` = `content[1].pvfSha256`；进度区"游戏已是最新"、附加信息 1.0.1 |
| 证据 | `A-06-pvf-local.jpg`/`-state.json`、`A-06-done.jpg`、`A-06-cdn-requests.json`、`A-06-hashes.txt` |
| 结论 | 通过 |

### A-07 检查并修复：缺失文件和被改动的文件

| 项 | 内容 |
|---|---|
| 操作 | `Stop-E2eLauncher`（DryRun 与实际相同，7 个）；删除 `data\sub\flags.dat`；`sprite_a.NPK` 前 16 字节写 0；新建 1 KiB 的 `ImagePacks2\user_extra.NPK`；记 `installed.json` 修改时间与 CDN 条数（15）；`Start-E2eLauncher`；齿轮 → "检查并修复游戏文件"。之后为取"扫描中"的界面，又在不改文件的情况下用 `observe`（页面内 MutationObserver）再跑一次修复 |
| 预期 | 见流程 A-07 |
| 实际 | 第 6 步：进度区"游戏已是最新"、附加信息 1.0.1（版本号相同不逐个校验）。齿轮菜单四项："检查并修复游戏文件"（可用）、"打开游戏目录"、"查看更新日志"、"导出诊断日志 未启用"（禁用）。第 7 步：CDN 新增恰好 2 条：`GET /objects/b2/b2936074…`（flags.dat）、`GET /objects/53/53e1cea4…`（sprite_a），都是 200；`Compare-E2eGameFiles -Version 1.0.1` 0 处；flags.dat、sprite_a 哈希回到版本文件中的值；`user_extra.NPK` 仍在，哈希 `e47b3d2c…` 不变；`installed.json` 修改时间由 21:43:44.776Z 变为 21:44:15.272Z，sha256 与 `content-1.0.1.json` 相同。扫描中的界面：第一次修复用 0.1 秒采样没有采到"正在检查文件"（整次修复约 130 ms）；第二次用 `observe` 记到 753 ms "正在检查文件"、附加信息"0 / 10 个文件"，主按钮"检查中…"，随后"正在安装更新"→"游戏已是最新"，CDN 无新增 |
| 证据 | `A-07-before.txt`、`A-07-before-repair.jpg`/`-state.json`、`A-07-watch.jsonl`、`A-07-scanning.jpg`（截到的已是结束后的界面）、`A-07-cdn-requests.json`、`A-07-after.txt`、`A-07-repair2-observe.json` |
| 结论 | 通过 |
| 备注 | 10 个文件共约 18 MB，扫描在十几毫秒内完成，所以没有"扫描中"的截图，以 `observe` 记录代替 |

### A-08 没有 `installed.json` 时的提示

| 项 | 内容 |
|---|---|
| 操作 | `Stop-E2eLauncher`（DryRun 与实际相同，7 个）；删除 `installed.json`；`Start-E2eLauncher`；点主按钮"检查并修复"（`observe` 记录过程） |
| 预期 | 见流程 A-08 |
| 实际 | 第 2 步：标题"没有本地版本记录，请执行检查并修复。"，主按钮"检查并修复"可用（没有"开始游戏"）。第 3 步：过程"正在检查更新"→"正在检查文件 0 / 10 个文件"→"10 / 10 个文件"→"正在安装更新"→"游戏已是最新 1.0.1"；CDN 新增 0 条；`installed.json` 重新出现，sha256 `681a606a…` 与 `content-1.0.1.json` 相同 |
| 证据 | `A-08-needs-repair.jpg`/`-state.json`、`A-08-observe.json`、`A-08-done.jpg`、`A-08-installed-hash.txt` |
| 结论 | 通过 |

### A-09 服务端失联、无效

每个子步骤：切 mock 模式 → `Invoke-E2eServerRefresh` → 等启动器自行刷新（就绪状态下进度区没有"重试"，只能等定时刷新）→ 截图、读状态 → `Invoke-E2eGatewayLogin` → 恢复 healthy、刷新 → 点进度区"重试"，等胶囊回到"服务器正常"。

| 子步骤 | 实际 | 证据 | 结论 |
|---|---|---|---|
| 9.1 失联 | `health` = `unreachable`，`healthDetail` = "网络错误"；status = `{"status":"unavailable","reason":"server"}`。启动器 26 秒后刷新：胶囊"服务器不可用"（warn），进度区"服务器暂不可用"并带"重试"，"开始游戏" disabled。登录 503 `server_unavailable`；mock 请求数 2→2。恢复后点"重试"，胶囊回到"服务器正常"、"游戏已是最新" | `A-09-1-down.jpg`/`-state.json`/`-api.json` | 通过 |
| 9.2 无效（内容） | `health` = `invalid`，`healthDetail` = "缺少 pvfSha256。"；status、启动器表现、登录 503 同 9.1（启动器 49 秒后刷新）；mock 请求数 2→2；恢复后"重试"成功 | `A-09-2-invalid.jpg`/`-state.json`/`-api.json` | 通过 |
| 9.3 无效（token） | `health` = `invalid`，但 `healthDetail` = `"token"`：只有一个英文词，不是其他失败原因那样的中文短句，后台"状态"一行与概览横幅会原样显示"token"。status、启动器表现、登录 503 同 9.1（59 秒后刷新）；mock 请求数 2→2；恢复后"重试"成功 | `A-09-3-unauthorized.jpg`/`-state.json`/`-api.json` | 不通过 → 已修复，复验见下 |
| 9.4 网关不可达 | `Stop-E2eLauncher`（DryRun 与实际相同，7 个）；`BaseUrl=http://127.0.0.1:1/` 后启动：胶囊"无法连接"（`data-s=warn`，`title`"无法连接服务器，请检查网络后重试。"），进度区"无法连接服务器"、说明同 title、带"重试"；资讯区"加载失败 重试"；"开始游戏" disabled。恢复 `Launcher.ini` 后点进度区"重试"：胶囊"服务器正常"，进度区"游戏已是最新 1.0.1" | `A-09-4-offline.jpg`/`-state.json`、`A-09-4-restored.jpg`/`-state.json` | 通过 |

- 9.3 的缺陷与修复：`Launcher/Dfo.Launcher.Gateway/Servers/ServerModels.cs` 中 `ServerProbeResult.TokenRejected()` 的 `Detail` 由 `"token"` 改为常量 `TokenRejectedDetail = "token 被拒（401）"`；回归测试 `ServerBindingTests.PollingFollowsMockMode` 改为断言新文字。复验在轮次 B 的全新构建上做（见 B-00 之后的"A-09.3 复验"）。
- 补充观察（不在流程预期内）：9.4 恢复后点进度区"重试"，资讯区仍是"加载失败"，要点资讯区自己的"重试"才重新加载（点后公告、轮播恢复，`A-09-4-news-retry.jpg`）。列入已知问题。

### A-10 对象返回 404 后重新检查

| 项 | 内容 |
|---|---|
| 操作 | `Add-E2eContentVersion -Version 1.0.2`；`Set-E2eMockPvf -ContentVersion 1.0.2`、刷新；`Hide-E2eCdnObject` 1.0.2 的 `sprite_b.NPK`（`0127c342…`）；重启启动器（DryRun 与实际相同，7 个），N = 20，点"更新"；`Restore-E2eCdnObject`，点进度区"重试"，回到"发现新版本 1.0.2"后再点"更新" |
| 预期 | 见流程 A-10 |
| 实际 | 添加返回 201（`warning` = `not_in_maintenance`，不在维护中；抽查时对象都在）；status ready。重启后"发现新版本 1.0.2"、"当前 1.0.1"、"需下载 6.3 MB · 2 个文件"。第 4 步：进度区"更新失败"，说明"更新文件已变化，请重新检查更新"（class `bad`），带"重试"；CDN 中 `0127c342…` 只有 1 次 GET、404，没有重试；`InstalledVersion` 仍为 1.0.1。第 5 步：点"重试"后"正在检查更新"→"发现新版本 1.0.2"；再点"更新"→"正在下载 1.0.2"→"正在安装更新"→"游戏已是最新 1.0.2"；`Compare-E2eGameFiles -Version 1.0.2` 0 处，`InstalledVersion` 1.0.2 |
| 证据 | `A-10-add-content-1.0.2.txt`、`A-10-object-missing.jpg`/`-state.json`、`A-10-after-retry.jpg`、`A-10-observe.json`、`A-10-done.jpg`、`A-10-cdn-requests.json`、`A-10-compare.txt` |
| 结论 | 通过 |
| 备注 | 第一次更新时并行的 `Script.pvf` 对象（`9b2a…`）也 GET 了一次 200，重试后又完整 GET 了一次（不带 Range）。流程没有对此作要求，记为观察 |

### A-11 路径越界的版本文件被拒绝

#### 11.1 网关预检拒绝

| 项 | 内容 |
|---|---|
| 操作 | 6 个路径各 `New-E2eForgedContent -BaseVersion 1.0.2`，`Test-E2eContentVersion -ManifestPath`，`Add-E2eContentVersion -ManifestPath -Notes '越界测试'` |
| 预期 | 预检 200、`valid` false、`errors[0].code` = `invalid_manifest`、message 含路径；添加 400 `invalid_manifest`；有效版本仍 1.0.2；不访问 CDN |
| 实际 | 9.0.0 `../evil.txt`、9.0.1 `/abs.txt`、9.0.2 `C:/evil.txt`、9.0.5 `CON.txt`：预检 200、valid false、`invalid_manifest`，message"files[10] 的路径“…”越界或不合法（…）"。9.0.3 `Launcher.ini`、9.0.4 `launcher/app-9.0.0/x.dll`：同样 `invalid_manifest`，message"files[10] 的路径“…”属于启动器自己的区域（.dnfupdate/、launcher/、DfoLauncher.exe、Launcher.ini、Launcher.settings.json、Launcher.preferences.json），版本文件不能列出。"。6 次添加都返回 400 `invalid_manifest`。`(Get-E2eGatewayContent).Version` = 1.0.2；这 12 次调用期间 CDN 新增 0 条请求 |
| 证据 | `A-11-1-preview-9.0.0.json` … `A-11-1-preview-9.0.5.json`、`A-11-1-add-9.0.0.txt` … `A-11-1-add-9.0.5.txt`、`A-11-1-summary.txt` |
| 结论 | 通过 |

#### 11.2 直接构造给启动器的版本文件同样被拒

| 项 | 内容 |
|---|---|
| 操作 | `Stop-E2eLauncher`（DryRun 与实际相同，7 个）；`Start-E2eRogueGateway -ContentManifest forged\content-9.0.0.json`（`http://127.0.0.1:18183/`）；`Set-E2eLauncherBaseUrl -Url $rogue`；N = 24；`Start-E2eLauncher`。恢复：`Stop-E2eLauncher`（7 个）、`Set-E2eLauncherBaseUrl`；冒牌网关先用 `Select-E2eStopTargets` + `Stop-E2eProcessRows -DryRun` 预览（conhost 12676、`bin\mocks\Dfo.Launcher.Mocks.exe` 53404、cmd 26368），再 `Stop-E2eRogueGateway` 结束同样 3 个，18183 关闭 |
| 预期 | 见流程 A-11 11.2 |
| 实际 | 进度区"无法检查更新"，说明"files[10] 的路径“../evil.txt”越界或不合法（必须是以 / 分隔的相对路径，不能含 \、:、非法文件名字符、空段、. 或 ..）。"（class `bad`），带"重试"；胶囊"服务器正常"（ok）；"开始游戏" disabled；mock CDN 新增 0 条；`<Root>\evil.txt` 不存在；`Compare-E2eGameFiles -Version 1.0.2` 0 处 |
| 证据 | `A-11-2-rejected.jpg`/`-state.json`、`A-11-2-checks.txt`（截图与状态早于 remediation 1：当时界面显示的是长消息，修复后改为"更新文件无效。"，由单元测试覆盖） |
| 结论 | 通过 |

### A-12 启动器强制自更新并重启（引导器随包更新）

| 项 | 内容 |
|---|---|
| 操作 | `Start-E2eLauncher`（1.0.0，已记住登录 `e2e01`）；`observe` + 0.3 秒 `watch`；`Add-E2eLauncherVersion -Version 1.0.1`；等横幅；读主按钮、齿轮菜单，点"切换账号"后读登录表单；点"立即重启"；读 `Get-E2eGameState`、`Get-E2eGameProcesses`；`Stop-E2eLauncher`（DryRun 与实际相同，7 个）后再 `Start-E2eLauncher` |
| 预期 | 见流程 A-12 |
| 实际 | 添加返回 201，预检 `packageVerified` true、`size` 14787787。第 2 步：添加后约 60 秒横幅出现，依次为"正在下载启动器 1.0.1"→"正在下载启动器 1.0.1 0.0 MB / 14.8 MB"→"… 14.8 MB / 14.8 MB"→"启动器 1.0.1 已就绪"+"立即重启"；横幅没有关闭按钮；CDN 有 2 条 `GET /launcher/Dfo.Launcher-1.0.1-win-x64.zip` 200（第一条是网关添加版本时下载校验，第二条是启动器）。第 3 步：主按钮"开始游戏" disabled；齿轮菜单"检查并修复游戏文件" disabled；"切换账号"可点（`disabled` false），点后回到登录表单，"登录"按钮 disabled，"注册账号"也 disabled。第 4 步：点"立即重启"后 4 秒内，旧进程 40016（`app-1.0.0\Dfo.Launcher.exe`）已退出，运行的是 `launcher\app-1.0.1\Dfo.Launcher.exe`（36688）；关于"启动器 1.0.1 · 游戏内容 1.0.2"；无横幅。第 5 步：`Current` = `{1.0.1, 1.0.0, true, 0}`；`AppDirectories` = `app-1.0.0`、`app-1.0.1`、`staging`；`BootstrapperSha256` = `23a475be…` = `launcher[1].bootstrapperSha256`（引导器 1.0.1）。第 6 步：重新启动后运行的仍是 `app-1.0.1`（37272）；`current.json` sha256 `7b92c3b2…` 与修改时间都没变 |
| 证据 | `A-12-add-launcher-1.0.1.txt`、`A-12-observe.json`、`A-12-watch.jsonl`、`A-12-downloading.jpg`（截到时已是 14.8/14.8）、`A-12-ready.jpg`/`-state.json`、`A-12-menu.jpg`、`A-12-switch-account.jpg`、`A-12-blocked-state.json`、`A-12-after-restart.jpg`、`A-12-about.jpg`、`A-12-step5-game-state.json`、`A-12-step5-processes.json`、`A-12-step5-current.json`、`A-12-step6-game-state.json`、`A-12-step6-current.txt`、`A-12-step6.jpg` |
| 结论 | 通过 |
| 备注 | 安装包在本机下载只用了约 0.3 秒，"x / 14.8 MB"的中间值只在 `observe` 记录里（0.0 MB / 14.8 MB）。"切换账号"在横幅期间可点，点后账号退出，登录与注册都被禁用，如实记录 |

### A-13 自更新失败后回退

| 项 | 内容 |
|---|---|
| 操作 | `Add-E2eLauncherVersion -Version 1.0.2`（损坏版）；等横幅"启动器 1.0.2 已就绪"，点"立即重启"；3 秒后读 `Get-E2eFakeGameLaunch`、`Get-E2eGameState`，`Stop-E2eLauncher`（DryRun 与实际相同：conhost 52432 + `app-1.0.2\Dfo.Launcher.exe` 55828）；第 2 次 `Start-E2eLauncher`，3 秒后读同样两项，`Stop-E2eLauncher`（conhost 46372 + 43436）；按流程第 5 步发布 1.0.3（`dotnet publish` 到 `bin\launcher-1.0.3`、放入引导器 1.0.1、`Publish-E2eLauncher`、`Add-E2eLauncherVersion -Version 1.0.3 -Notes '修复 1.0.2'`）；第 3 次 `Start-E2eLauncher`，连上 CDP 立即读进程；等横幅"启动器 1.0.3 已就绪"，点"立即重启"，再读状态 |
| 预期 | 见流程 A-13 |
| 实际 | 添加 1.0.2 返回 201（`packageVerified` true），33 秒后横幅"启动器 1.0.2 已就绪"。第 3 步：`args` = `["--game-dir", "<游戏目录>", "--from-update"]`，`workingDirectory` = 游戏目录；`Current` = `{1.0.2, 1.0.1, false, 1}`；运行的是 `app-1.0.2\Dfo.Launcher.exe`（即假程序），CDP 端口无响应（没有窗口）。第 4 步：`args` = `["--game-dir", "<游戏目录>"]`，`startedAt` 21:55:12.656 晚于第 3 步的 21:54:56.606；`Current` = `{1.0.2, 1.0.1, false, 2}`。第 5 步：发布成功，添加 1.0.3 返回 201，网关 launcher 有效版本 1.0.3。第 6 步：运行的是 `launcher\app-1.0.1\Dfo.Launcher.exe`（39548），窗口正常；`fake-dnf-launch.json` 的 `startedAt` 仍是第 4 步的值；`AppDirectories` = `app-1.0.1`、`app-1.0.3`、`staging`（`app-1.0.0`、`app-1.0.2` 已清理）；CDN 在 21:55:43 有启动器发出的 `GET /launcher/Dfo.Launcher-1.0.3-win-x64.zip` 200。CDP 连上时横幅已经是"启动器 1.0.3 已就绪"，`current.json` 已是 `{1.0.3, 1.0.1, false, 0}`（等待重启进入 1.0.3）。第 7 步：运行的是 `app-1.0.3`（46132）；`Current` = `{1.0.3, 1.0.1, true, 0}`；`AppDirectories` = `app-1.0.1`、`app-1.0.3`、`staging`；关于"启动器 1.0.3 · 游戏内容 1.0.2" |
| 证据 | `A-13-add-launcher-1.0.2.txt`、`A-13-ready-1.0.2.jpg`、`A-13-step3-fake-dnf-launch.json`、`A-13-step3-current.json`、`A-13-step3-game-state.json`、`A-13-step4-*`（同上三项）、`A-13-add-launcher-1.0.3.txt`、`A-13-step6-processes.json`、`A-13-step6-observe.json`、`A-13-rollback.jpg`、`A-13-downloading-1.0.3.jpg`、`A-13-step6-current.json`、`A-13-step6-fake-dnf-launch.json`、`A-13-step6-game-state.json`、`A-13-step7-current.json`、`A-13-step7-game-state.json`、`A-13-step7-processes.json`、`A-13-fixed.jpg` |
| 结论 | 通过 |
| 备注 | "正在下载启动器 1.0.3"的横幅没有截到：安装包在本机 0.3 秒内下完，发生在 CDP 连上之前；以 CDN 记录（启动器的那次 GET）和连上时已是"已就绪"代替。回退时引导器 `RollBack` 写的指针（`{1.0.1, null, true, 0}`）同样没来得及读到，以 `app-1.0.0`、`app-1.0.2` 已被清理、随后的指针 `previous` 为 1.0.1 作为间接证据。不发布 1.0.3 时的 K3 循环没有另做观察 |

## 轮次 B

### B-00 起环境

| 项 | 内容 |
|---|---|
| 操作 | `Stop-LocalEnvironment.ps1 -DryRun`：列出 16 个进程（3 个 cmd 外壳与各自的 conhost、2 个 mocks、网关、6 个 msedgewebview2、`app-1.0.3\Dfo.Launcher.exe`），逐个核对：cmd 是 `pids.json` 记录的三条，WebView2 的父进程链通到启动器且 `--user-data-dir` 在 `artifacts\e2e\webview2`。然后 `Start-LocalEnvironment.ps1 -Clean`。**没有用 `-ReuseBuild`**：A-09.3 修改了网关代码，需要重新构建 |
| 预期 | 同 A-00 |
| 实际 | 内置的停止结束了与 DryRun 完全相同的 16 个进程；"本地环境已就绪"，退出码 0，用时 37.8 秒；status ready（a21、7001、registration true）；content 1.0.0；`ready` True |
| 证据 | `B-00-start.txt` |
| 结论 | 通过 |

### A-09.3 复验（在 B-00 的新构建上）

| 项 | 内容 |
|---|---|
| 操作 | `Set-E2eMockServer -Mode unauthorized`、`Invoke-E2eServerRefresh`、`Invoke-E2eGatewayLogin`；恢复 healthy、刷新 |
| 实际 | `health` = `invalid`，`healthDetail` = "token 被拒（401）"；status `{"status":"unavailable","reason":"server"}`；登录 503 `server_unavailable`。恢复后 healthy、ready。启动器侧的表现不依赖 `healthDetail`，已在 A-09.3 验证 |
| 证据 | `A-09-3-retest-api.json` |
| 结论 | 通过 |

### B-01 准备：下载 1.0.1

| 项 | 内容 |
|---|---|
| 操作 | `Add-E2eContentVersion -Version 1.0.1`（201）；`Set-E2eMockPvf -ContentVersion 1.0.1`、刷新（ready）；`Start-E2eLauncher` |
| 预期 | "发现新版本 1.0.1"，"需下载 14.7 MB · 3 个文件" |
| 实际 | 胶囊"服务器正常"；"发现新版本 1.0.1"、"当前 1.0.0"、"需下载 14.7 MB · 3 个文件"；主按钮"更新" |
| 证据 | `B-01-update-available.jpg`/`-state.json` |
| 结论 | 通过 |

### B-02 应用到一半时失败

| 项 | 内容 |
|---|---|
| 操作 | `Start-E2eFileLock -Path game\ImagePacks2\sprite_c.NPK`（powershell 30536）；点"更新"，等结束；读 `Get-E2eGameState` 与三个文件的哈希 |
| 预期 | 见流程 B-02 |
| 实际 | 进度区"更新失败"，说明"无法删除文件：ImagePacks2/sprite_c.NPK"（class `bad`），带"重试"。`InstalledVersion` 1.0.0；`PendingRecords` 一项 `applying.json`，`Version` 1.0.1。`Script.pvf` = `2994d1fb…`、`sprite_b` = `d598f2b0…`、`sprite_d` = `5b299789…`，都是 1.0.1 的内容；`sprite_c` 仍在（被占用，无法读哈希） |
| 证据 | `B-02-failed.jpg`/`-state.json`、`B-02-game-state.json`、`B-hashes.txt` |
| 结论 | 通过 |

### B-03 有效版本变为 1.0.2

| 项 | 内容 |
|---|---|
| 操作 | `Stop-E2eLauncher`（DryRun 与实际相同，7 个）；`Stop-E2eFileLock` 之前先读 `pids.json` 中的 `file-lock-30536` 记录并用 `Get-E2eRecordedProcess` 核对（PID、启动时间、`powershell.exe` 路径一致，命令行带 `-EncodedCommand`），之后该进程已退出；`Add-E2eContentVersion -Version 1.0.2`（201）；`Set-E2eMockPvf -ContentVersion 1.0.2`、刷新 |
| 预期 | content 1.0.2，status ready |
| 实际 | `(Get-E2eGatewayContent).Version` = 1.0.2，status ready |
| 证据 | 命令输出见上（本步没有单独文件） |
| 结论 | 通过 |

### B-04 重新检查与更新

| 项 | 内容 |
|---|---|
| 操作 | `Start-E2eLauncher`，点"更新"，等完成 |
| 预期 | 见流程 B-04 |
| 实际 | 标题"发现新版本 1.0.2"，附加信息"当前 1.0.0"，说明"需下载 14.7 MB · 3 个文件"。完成后"游戏已是最新 1.0.2"；`Compare-E2eGameFiles -Version 1.0.2 -ExtraPaths sprite_c` 0 处；`InstalledVersion` 1.0.2，`PendingRecords`、`StagingFiles` 为空。`sprite_b.NPK`：1.0.0 与 1.0.2 的条目都是 `0127c342…`，B-02 后是 1.0.1 的 `d598f2b0…`，现在回到 `0127c342…`；CDN 有 `GET /objects/01/0127c342…` 200。`Script.pvf` 同理：B-02 后 `2994d1fb…`，现在 `9b2abd5d…`，CDN 有 `GET /objects/9b/9b2abd5d…` 200 |
| 证据 | `B-04-update-available.jpg`/`-state.json`、`B-04-done.jpg`、`B-04-cdn-requests.json`、`B-04-game-state.json`、`B-hashes.txt`（三个时点） |
| 结论 | 通过 |
| 备注 | 界面说"3 个文件"（并入未提交记录后，`Script.pvf`、`sprite_b`、`sprite_d` 都算待处理），实际只 GET 了 2 个对象：`sprite_d` 在 B-02 已是 1.0.2 要的内容（`5b299789…`），没有再下载 |

## 轮次 C

后台用内置浏览器（`mcp__Claude_Browser__*`）打开 `http://127.0.0.1:18180/admin/`，视口 1280×860，截图由浏览器工具保存后复制到本目录。表单输入用工具的点击与键入；C-03 的第 3–6 条公告用页面内脚本按同样的按钮顺序（"添加新公告"→填写→"发布"→确认框"发布"）完成。

### C-00 起环境

| 项 | 内容 |
|---|---|
| 操作 | `Stop-LocalEnvironment.ps1 -DryRun`：16 个进程，与 B-00 同类；6 个 msedgewebview2 的 `--user-data-dir` 都在 `artifacts\e2e\webview2`。然后 `Start-LocalEnvironment.ps1 -Clean -ReuseBuild`（复用 B-00 的新构建） |
| 实际 | 内置停止结束了与 DryRun 相同的 16 个进程；"本地环境已就绪"，退出码 0，用时 9.5 秒；status ready，content 1.0.0 |
| 证据 | `C-00-start.txt` |
| 结论 | 通过 |

### C-01 登录

| 项 | 内容 |
|---|---|
| 操作 | 密码框输入错误密码回车；再输入 `secrets.json` 中的密码回车 |
| 预期 | 错误时"密码错误。"；正确时进入概览 |
| 实际 | 错误时表单下方显示"密码错误"（无句号，元素文本为 `"密码错误"`）；正确后进入 `#home` 概览 |
| 证据 | `C-01-wrong-password.jpg`、`C-01-overview.jpg` |
| 结论 | 通过（流程文档把文字写成了"密码错误。"，按实际修正文档） |

### C-02 概览

| 项 | 内容 |
|---|---|
| 实际 | 服务端"健康"（在线 0）、当前状态"开放"、游戏版本 1.0.0、启动器 1.0.0、公告 1、活动 1（进行中 · 共 1 个）；最近操作：创建活动「本地测试活动」、添加公告「本地测试服开放」、添加启动器版本 1.0.0、添加游戏版本 1.0.0、绑定服务端 本地测试 http://127.0.0.1:18182/ |
| 证据 | `C-02-overview.jpg` |
| 结论 | 通过 |
| 备注 | 概览的服务端卡片只写"健康"，服务端名称"本地测试"出现在最近操作里 |

### C-03 公告

| 项 | 内容 |
|---|---|
| 操作 | "添加新公告"填"e2e 公告 2"/内容 →"发布"→确认框"发布这条公告？「e2e 公告 2」"→"发布"；同样加 3–6；`GET api/launcher/v2/notices`；"e2e 公告 4"点"删除"→确认框"删除这条公告？「e2e 公告 4」"→"取消"（仍 6 行）→再点"删除"→确认"删除" |
| 实际 | 列表按新到旧：公告 6、5、4、3、2、本地测试服开放；第 6 行（本地测试服开放）带 class `dimrow`，截图中变暗。公开 API 返回 5 条：公告 6、5、4、3、2。取消后行数仍为 6；确认后出现"公告已删除"提示，剩 5 行，变暗行消失；公开 API 变为公告 6、5、3、2、本地测试服开放。操作记录：5 条 `notice.add`（#2–#6）、1 条 `notice.delete #4 e2e 公告 4`，取消的那次没有记录 |
| 证据 | `C-03-publish-confirm.jpg`、`C-03-notices-6-dimmed.jpg`、`C-03-public-notices.json`、`C-03-delete-confirm.jpg`、`C-03-after-delete.jpg`、`C-03-public-notices-after-delete.json`、`C-03-audit.json` |
| 结论 | 通过 |

### C-04 活动

| 项 | 内容 |
|---|---|
| 操作 | "创建新活动"：名称"e2e 活动 A"、简介、开始 = 现在 −1 小时、结束 = 现在 +7 天、勾"进入首页轮播"→"创建"；"编辑"：名称改为"e2e 活动 A（已改名）"，同时把开始改到 2 天后、结束 9 天后（检查看板按时间归类）→"保存"；"删除"→确认框"删除这个活动？「e2e 活动 A（已改名）」"→"删除"。每步后 `GET api/launcher/v2/events` |
| 实际 | 看板三列"即将开始 / 进行中 / 已结束"。创建后"进行中 2"，新卡片带"轮播"标签；公开 API 返回 2 个活动（含 `e2e 活动 A`，`carousel` true）。编辑后卡片移到"即将开始 1"，名称已改，"进行中 1"；公开 API 只剩"本地测试活动"（只返回进行中的活动）。删除后三列为 0 / 1 / 0，出现"活动已删除"提示；公开 API 仍为"本地测试活动"。操作记录依次有 `event.create #2`、`event.update #2`、`event.delete #2` |
| 证据 | `C-04-create-form.jpg`、`C-04-board-created.jpg`、`C-04-public-events-1-created.json`、`C-04-edit-dialog.jpg`、`C-04-board-after-edit.jpg`、`C-04-public-events-2-edited.json`、`C-04-delete-confirm.jpg`、`C-04-board-after-delete.jpg`、`C-04-public-events-3-deleted.json` |
| 结论 | 通过 |

### C-05 游戏版本

| 项 | 内容 |
|---|---|
| 操作 | 版本 → "添加游戏版本"；把 `cdn\manifests\content-1.0.1.json` 的原文构造成 `File` 放进 `#pickInput` 并触发 `change`（1.9 节）；"下一步"填更新内容（4 行）；"下一步"；勾三项；"添加 1.0.1"；记下旧对象清单后点"知道了" |
| 预期 | 签名 ✓、结构 ✓、版本号 ✓、CDN ✓；新增或变更 3 个、需下载 14.7 MB、不再使用 3 个；不在维护中有提醒；添加后弹出旧对象清单（完整地址） |
| 实际 | 第 1 步四项全 ✓："签名有效""版本文件格式正确：content-1.0.1.json""版本号 1.0.1 大于当前有效版本 1.0.0""抽查 CDN 上 3 个文件均可下载"；文件"10 个 · 17.2 MB"；"相对 1.0.0：新增或变更 3 个（玩家需下载 14.0 MB）；不再使用 3 个（9.00 MB）"。第 2 步：右侧启动器预览按行显示更新内容。第 3 步：黄色提示"当前不是维护状态"，三个勾选框未勾时"添加 1.0.1"禁用，勾完后可用，"玩家需下载 14.0 MB"。添加后弹窗"1.0.1 已成为有效版本 / 不再使用的对象 3 个（9.00 MB）"，列出 3 个完整地址（`http://127.0.0.1:18181/objects/01/0127c342…`、`…/41/41ef7f97…`、`…/9b/9b2abd5d…`），带"复制清单"。之后网关 content 为 1.0.1，侧栏"服务端"出现 PVF 标记 |
| 证据 | `C-05-step1-preview.jpg`、`C-05-step2-notes.jpg`、`C-05-step3-confirm.jpg`、`C-05-unused-objects.jpg`、`C-05-unused-objects.txt` |
| 结论 | 不通过（仅大小数字）：后台显示"需下载 14.0 MB"，流程预期 14.7 MB。字节数相同（14 680 064），后台按 1024 进制换算、标的是"MB"，启动器按 1000 进制（A-04 显示"14.7 MB"）。其余各项通过。列为已知问题，单位口径待用户裁定，本单元未改 |

### C-06 启动器版本

| 项 | 内容 |
|---|---|
| 操作 | 版本 → "启动器"标签 → "添加启动器版本"；构造 `launcher-1.0.1.json` 的 `File`；填更新内容；"添加 1.0.1"→确认框"添加启动器 1.0.1？ 当前有效 1.0.0 → 1.0.1"→"添加" |
| 预期 | 签名、版本号、安装包校验通过；列表新增 1.0.1 |
| 实际 | 四项 ✓："签名有效""配置文件格式正确""版本号 1.0.1 大于当前有效版本 1.0.0""CDN 上的安装包可以下载，sha256 与大小一致"；右侧"写入后的启动器配置"不含 `signature`。添加后提示"启动器 1.0.1 已成为有效版本"，列表为 1.0.1（当前有效）、1.0.0（历史） |
| 证据 | `C-06-preview.jpg`、`C-06-add-confirm.jpg`、`C-06-added.jpg` |
| 结论 | 通过 |
| 备注 | 安装包大小后台显示"14.1 MB"（1024 进制），启动器横幅显示"14.8 MB"（A-12），同 C-05 的单位问题 |

### C-07 服务端

| 子项 | 操作与实际 | 证据 | 结论 |
|---|---|---|---|
| ① 维护开关 | 服务端页开关（`role=switch`，"开放或维护"）点一下 → 确认框"切换为维护？"（"取消"/"确定切换为维护"）→"取消"：开关仍是开放，status 不变。再点 →"确定切换为维护"：页头"本地测试 ● 维护"，侧栏"维护中"，提示"已切换为维护"，公开 status `{"status":"maintenance"}`。再点 → 确认框"切换为开放？"→"确定切换为开放"：回到开放 | `C-07-server.jpg`、`C-07-1-maintenance-confirm.jpg`、`C-07-1-maintenance-on.jpg`、`C-07-1-open-confirm.jpg` | 通过 |
| ② PVF 横幅 | C-05 之后有效版本 1.0.1、服务端报告 v1 的 PVF：PVF 一行带警告图标，悬停显示三行"服务端 PVF sha256：9b2abd5d…""客户端 1.0.1 PVF sha256：2994d1fb…""PVF 不一致，请检查"；概览横幅"服务端 PVF 与当前版本 1.0.1 不一致"（带"查看服务端"），侧栏"服务端"带 PVF 标记。`Set-E2eMockPvf -ContentVersion 1.0.1` 后点"刷新"：图标与提示消失，PVF 显示 `2994d1fb…`，概览横幅消失，侧栏标记消失，status ready | `C-07-2-pvf-tooltip.jpg`、`C-07-overview-pvf-banner.jpg`、`C-07-2-overview-no-banner.jpg` | 通过 |
| ③ 更换绑定 | "更换绑定"→表单预填"本地测试"、`http://127.0.0.1:18182/`，token 为空；填错误 token →"绑定"→确认框"更换绑定为 本地测试（http://127.0.0.1:18182/）？"→"取消"：绑定不变（`boundAt` 22:00:22.558、mask `••••f3d1`）；再"绑定"→"确定更换"：表单内显示"✕ 服务端拒绝了这个 token（401）。"，绑定不变；填 `secrets.json` 中的 token →"绑定"→"确定更换"：提示"已绑定 本地测试"，回到详情，`boundAt` 变为 22:09:17.320，健康 | `C-07-3-rebind-form.jpg`、`C-07-3-rebind-confirm.jpg`、`C-07-3-token-rejected.jpg`、`C-07-3-rebound.jpg` | 通过 |
| ④ 失联 | `Set-E2eMockServer -Mode down` 后点"刷新"：提示"刷新失败：网络错误"；状态"● 失联 网络错误 · 最后成功 2026/11/09 06:09:32"，其余各行变灰；侧栏"失联"。另把 mock 切到 unauthorized 刷新，概览横幅为"服务端无效 token 被拒（401）"（A-09.3 修复后的文字）。恢复 healthy 并刷新后为健康 | `C-07-4-unreachable.jpg`、`A-09-3-retest-admin-banner.jpg` | 通过 |

### C-08 操作记录

| 项 | 内容 |
|---|---|
| 操作 | 打开"操作记录"。C-07 结束时只有 19 条（一页 20 条，不够翻页），于是用 `Set-E2eMaintenance` 开、关各一次补到 21 条，再点"下一页" |
| 实际 | 第 1 页"1 / 2"，按时间倒序 20 条，第 2 页 1 条（最早的"绑定服务端"），"上一页"/"下一页"在两端分别禁用。C-03 至 C-07 的操作都在：添加公告 ×5、删除公告「e2e 公告 4」、创建/编辑/删除活动、添加游戏版本 1.0.1、添加启动器版本 1.0.1、切换为维护/开放、绑定服务端（C-07③）。取消的操作（删除公告、切换维护、更换绑定）都没有记录 |
| 证据 | `C-08-audit-page1.jpg`、`C-08-audit-page2.jpg` |
| 结论 | 通过 |

### C-09 深浅色

| 项 | 内容 |
|---|---|
| 操作 | 顶栏"外观"切到深色，看操作记录、概览、版本；重新加载页面，挂上 `error`/`unhandledrejection` 监听，在深色、浅色下各把 6 个页面切一遍；读控制台；最后切回浅色 |
| 实际 | 深色：`data-theme="dark"`，背景 `rgb(15,12,9)`，正文 `rgb(236,228,218)`，截图中各页可读；浅色背景 `rgb(241,238,234)`。脚本错误 0 条。控制台只有两条网络状态：401（C-01 故意输错密码）、400（C-07③ 故意用错误 token），之后没有新增 |
| 证据 | `C-09-dark-audit.jpg`、`C-09-dark-overview.jpg`、`C-09-dark-versions.jpg`、`C-09-console.txt` |
| 结论 | 通过 |

## 收尾

### Z-01 停止与残留检查

| 项 | 内容 |
|---|---|
| 操作 | `Stop-LocalEnvironment.ps1 -DryRun`（9 个：3 个 cmd 外壳与各自的 conhost、2 个 mocks、网关；cmd 的 PID 与 `pids.json` 的三条记录一致；启动器在 C 轮没有启动）；然后执行两次停止脚本；残留检查；端口检查 |
| 预期 | 第一次"已结束 N 个进程"、退出码 0；第二次"没有正在运行的环境进程"、退出码 0；Root 下无进程；四个端口关闭；`pids.json` 已删除 |
| 实际 | 第一次结束了与 DryRun 相同的 9 个进程，退出码 0；第二次"没有正在运行的环境进程。"，退出码 0。可执行文件在 Root 下的进程 0 个；用户数据在 `artifacts\e2e\webview2` 的 msedgewebview2 0 个；18180–18183 全部关闭；`pids.json` 不存在。本单元起的 `launcher_cdp.py watch` 子进程 0 个（都按时长自行结束） |
| 证据 | `Z-01-stop.txt` |
| 结论 | 通过 |

## 汇总

### 按 RQ-054 场景

| # | 场景 | 步骤 | 结论 |
|---|---|---|---|
| 1 | 首次检查版本 | A-01 | 通过 |
| 2 | 内容更新（暂停、继续、断点续传） | A-04 | 通过 |
| 3 | PVF 本地不一致时重新下载 | A-06 | 通过 |
| 4 | PVF 服务端不一致时拒绝登录 | A-05 | 通过 |
| 5 | 维护中拒绝登录，但可以更新 | A-03、A-04 | 通过 |
| 6 | 服务端失联、无效 | A-09 | 通过（9.3 首次不通过：`healthDetail` 为英文 `token`；修复后在新构建上复验通过） |
| 7 | 经网关登录并启动游戏 | A-02 | 通过 |
| 8 | 启动器强制自更新并重启（引导器随包更新） | A-12 | 通过 |
| 9 | 自更新失败后回退 | A-13 | 通过 |
| 10 | 检查并修复 | A-07 | 通过 |
| 11 | 没有 `installed.json` | A-08 | 通过 |
| 12 | 对象 404 后重新检查 | A-10 | 通过 |
| 13 | 路径越界的版本文件被拒绝 | A-11 | 通过 |
| 14 | 应用中断后、有效版本发生变化 | B-01 至 B-04 | 通过 |
| 15 | 后台各页面的主要操作 | C-01 至 C-09 | 不通过：C-05 后台"需下载"显示 14.0 MB（1024 进制），流程预期 14.7 MB；其余 8 步通过 |

场景：14 通过，1 不通过。

### 按步骤

共 31 步（A-00 至 A-13、B-00 至 B-04、A-09.3 复验、C-00 至 C-09、Z-01），全部实际执行，没有"未执行"。

- 通过 30：其中 A-09 的 9.3 子步骤首次不通过，修复后复验通过。
- 不通过 1：C-05（大小单位，列为已知问题，待用户裁定口径）。

### 本次修复的产品缺陷

| 缺陷 | 位置 | 修复 | 回归测试 | 复验 |
|---|---|---|---|---|
| token 被拒时服务端健康原因为英文 `token`，后台"状态"一行与概览横幅原样显示 | `Launcher/Dfo.Launcher.Gateway/Servers/ServerModels.cs` | `ServerProbeResult.TokenRejectedDetail = "token 被拒（401）"` | `ServerBindingTests.PollingFollowsMockMode` 断言新文字 | A-09.3 复验（API）、C-07④ 补充（概览横幅"服务端无效 token 被拒（401）"） |

### 已知问题（本单元未修）

| 编号 | 问题 | 影响 | 原因 |
|---|---|---|---|
| E1 | 后台大小按 1024 进制、启动器按 1000 进制，都标"MB"（14 680 064 字节：后台 14.0 MB、启动器 14.7 MB） | 运营与玩家看到的同一下载量数字不同 | 单位口径是取舍问题，改任一边都会改变现有显示与测试，需用户裁定 |
| E2 | 网关不可达恢复后，点进度区"重试"不会重新加载资讯区，资讯区停在"加载失败" | 玩家需再点资讯区的"重试" | Spec 与设计稿对资讯区的恢复时机没有要求，不算违背需求 |
| E3 | （评审更正，撤销）A-10 重试时 `Script.pvf` 的 GET 不带 Range，是因为第一次请求被 404 中止时尚未写入任何字节；`.part` 长度大于 0 时下载器必带 Range，取消时也保留 `.part`。不存在多下一份数据 | — | — |
| E4 | 启动器的"需下载 … · N 个文件"按待处理文件计，下载时会跳过本地已是目标内容的文件（B-04 显示"14.7 MB · 3 个文件"，实际 GET 2 个对象） | 只影响显示，数字偏大 | 观察，流程未作要求 |

### 流程文档的修正（`Document/LauncherV2-E2E.md`）

- 1.8 节：WebView2 页面地址是 `https://0.0.0.1/`，不是 `0.0.0.0`；补上 `launcher_cdp.py` 的命令表与 `observe`。
- 1.6 节：`Stop-E2eLauncher -DryRun` 与 `Invoke-E2eUi`。
- 第 0 节新增 K5（单位不一致）。
- 第 2 节：A 轮改过产品代码时，B 轮不用 `-ReuseBuild`。
- A-07：扫描太快，用 `observe` 取证。
- A-09：服务器正常时进度区没有"重试"，第一次只能等定时刷新；9.3 的 `healthDetail` 文字；9.4 资讯区的已知问题。
- A-13 第 6 步：本机下载太快时以 CDN 记录为证。
- C-01："密码错误"没有句号。
- C-08：记录不足 20 条时先补两条再翻页。

