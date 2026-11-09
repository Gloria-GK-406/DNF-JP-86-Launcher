# TASK-05 实际运行记录（AC-007）

- 运行时间（UTC）：2026-11-09T08:00:57.1789146Z — 2026-11-09T08:01:27.5085652Z
- 脚本：`Run-StandaloneAcceptance.ps1`（Windows PowerShell 5.1）
- 结论：**全部通过**
- token、密码在本目录所有文件中替换为 `***`；ticket 已隐去。

## 检查

| ID | 检查 | 结果 | 细节 |
|---|---|---|---|
| P-1 | 单机版自包含发布产物齐全 | 通过 | 450 个文件 |
| P-2 | 假游戏发布为单文件 DNF.exe | 通过 |  |
| D-1 | 游戏目录预置旧版单机启动器文件 | 通过 | 400/400 个 |
| D-2 | 执行文档第 6 节脚本删除旧版启动器文件 | 通过 | 删除 400 个，残留 0 个，语言目录残留 0 个；DNF.exe、Launcher.ini 保留 |
| D-3 | 覆盖部署后只剩新产物 | 通过 | 新产物 450 个；旧版独有文件 5 个，残留 0 个 |
| R-1 | 服务器状态正常 | 通过 | 胶囊 服务器正常，标题 服务器正常 |
| R-2 | WebView2 用户数据在临时目录 | 通过 | E:\Project\DNF\DNF-JP-86-Launcher\artifacts\standalone-e2e\run\webview2 |
| R-3 | 注册成功提示 | 通过 | 提示 账号注册成功，请登录。，表单 账号登录 |
| R-4 | 本地登录（记住账号和密码） | 通过 | 账号卡 e2e6fea32（已记住账号和密码），开始游戏可用 True |
| R-5 | 假游戏写出 fake-dnf-launch.json | 通过 | 点击后 836 ms |
| R-6 | 单机版在 10 秒内关窗退出 | 通过 | 点击后 845 ms 退出，退出码 0 |
| R-7 | 启动参数为 A21 格式且来自本次登录 | 通过 | 35 个槽位；第 2、3 槽 127.0.0.1:17001；mId 100001；ticket 32 位十六进制；mock 记录注册 201 1 次、登录 200 1 次；假游戏身份核对 True |
| R-8 | Launcher.local.preferences.json 含该账号 | 通过 | 存在 True；未写旧文件名 Launcher.preferences.json |
| R-9 | 第 1 次运行的 WebView2 进程随单机版退出 | 通过 |  |
| R-10 | 假游戏按 fake-dnf.stop 自行退出并已不在 | 通过 | 退出码 0 |
| T-1 | 显示 token 错误 | 通过 | 胶囊 token 错误，提示 Launcher.ini 中的 Token 与服务端不一致，开始游戏禁用 True |
| T-2 | 点关闭按钮后单机版退出 | 通过 | launcher_cdp 退出码 0，退出码 0 |
| T-3 | 第 2 次运行的 WebView2 进程随单机版退出 | 通过 |  |
| C-1 | 自有进程全部已不在（PID、创建时间、可执行文件核对） | 通过 | mock 服务端:killed-after-verify；单机版（第 1 次）:exited-after-game-start；假游戏 DNF.exe:exited-via-stop-file；单机版（第 2 次，token 错误）:exited-via-close-button |
| C-2 | 临时目录下没有残留进程（含 WebView2） | 通过 | WebView2 0 个，可执行文件在临时目录下 0 个 |
| C-3 | 没有写入真实的 %LOCALAPPDATA%\DfoLauncherLocal | 通过 |  |

## 过程

- 临时根目录 E:\Project\DNF\DNF-JP-86-Launcher\artifacts\standalone-e2e\run；账号 e2e6fea32；token 长度 44；运行开始 2026-11-09T08:00:57.1789146Z
- 启动 mock 服务端：PID 26152，创建时间 2026-11-09T08:01:13.3440127Z，E:\Project\DNF\DNF-JP-86-Launcher\artifacts\standalone-e2e\run\mocks\Dfo.Launcher.Mocks.exe
- mock 服务端地址 http://127.0.0.1:3557
- 启动 单机版（第 1 次）：PID 50680，创建时间 2026-11-09T08:01:15.1183990Z，E:\Project\DNF\DNF-JP-86-Launcher\artifacts\standalone-e2e\run\game\DfoLauncherLocal.exe
- 截图 01-ready.jpg
- 截图 02-registered.jpg
- 截图 03-signed-in.jpg
- 点击开始游戏：launcher_cdp 退出码 0，输出 clicked
- 登记 假游戏 DNF.exe：PID 50972，创建时间 2026-11-09T08:01:23.4221934Z，E:\Project\DNF\DNF-JP-86-Launcher\artifacts\standalone-e2e\run\game\DNF.exe
- 启动 单机版（第 2 次，token 错误）：PID 24024，创建时间 2026-11-09T08:01:24.3041599Z，E:\Project\DNF\DNF-JP-86-Launcher\artifacts\standalone-e2e\run\game\DfoLauncherLocal.exe
- 截图 04-token-error.jpg
- 已结束 mock 服务端（PID 26152，核对 PID、创建时间、可执行文件后 Kill）。
- %LOCALAPPDATA%\DfoLauncherLocal 运行前存在 False，运行后存在 False

## 文件

- DOM 状态：`dom-01-ready.json`、`dom-02-registered.json`、`dom-03-signed-in.json`、`dom-04-token-error.json`
- 截图：`01-ready.jpg`、`02-registered.jpg`、`03-signed-in.jpg`、`04-token-error.jpg`
- 假游戏记录的参数：`fake-dnf-launch.redacted.json`；mock 请求记录：`mock-requests.json`
- 偏好文件：`preferences.redacted.json`；Launcher.ini：`launcher-ini.redacted.txt`
- 覆盖部署：`deploy.json`；自有进程：`processes.json`

## token 搜索

- 证据搜索：在 16 个文件中按字节搜索本次的 token、错误 token 与密码，命中 0 处。
