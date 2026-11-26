# DNF-JP-86-Launcher

独立Windows登录器（WPF宿主 + Blazor Hybrid界面）及其网关、更新子系统与发布工具，private。当前与ClientHack保持独立；未来合并属于后续任务。

## 构建、测试、发布

需要global.json指定的.NET 10 SDK和Windows Desktop Runtime；运行还需要Microsoft Edge WebView2运行时（Windows 10 1809+，Win10/11一般已自带，缺失时启动器会提示）。引导器是NativeAOT，发布它还需要Visual Studio的C++桌面开发工作负载，并把`%ProgramFiles(x86)%\Microsoft Visual Studio\Installer`加进PATH（`vcvarsall`按名字调用`vswhere.exe`）。

    dotnet build DNF-JP-86-Launcher.slnx -c Release
    dotnet test DNF-JP-86-Launcher.slnx -c Release
    dotnet publish Launcher/Dfo.Launcher -c Release -r win-x64 --self-contained false -p:LauncherSigningPublicKey=<base64公钥> -o artifacts/publish

`LauncherSigningPublicKey`是启动器的签名信任根，在构建时写进程序集；不传时启动器拒绝一切更新，也不能开始游戏。本地环境用的是测试公钥，发布构建必须换成生产公钥。

## 项目

| 项目 | 内容 |
|---|---|
| `Launcher/Dfo.Launcher` | 启动器：WPF宿主 + BlazorWebView界面；经网关登录、内容更新、自更新 |
| `Launcher/Dfo.Launcher.Wpf` | 纯 WPF 兼容版，经同一网关登录并更新游戏内容，关闭启动器自更新。见 [安装与发布](Document/NativeWpfLauncher.md) |
| `Launcher/Dfo.Launcher.Presentation` | 两个联网入口共用的界面状态、网关装配、配置、设置与资讯 |
| `Launcher/Dfo.Launcher.Bootstrapper` | NativeAOT引导器`DfoLauncher.exe`：游戏目录中的固定入口，按`launcher/current.json`启动对应版本，负责确认与回退 |
| `Launcher/Dfo.Launcher.Updates` | 更新子系统（无UI）：版本检查、列表差异、下载、应用、检查并修复、自更新 |
| `Launcher/Dfo.Launcher.Standalone` | 单机启动器`DfoLauncherLocal.exe`：直连服务端gate接口注册、登录并启动游戏，不经网关与CDN，自包含发布到游戏目录，见[单机启动器](Document/StandaloneLauncher.md) |
| `Launcher/Dfo.Launcher.Launching` | 共享启动库：A21启动参数拼装与启动`DNF.exe`，联网版与单机版共用 |
| `Launcher/Dfo.Launcher.Contracts` | 网关公开API模型、版本文件与启动器配置模型、Ed25519签名与校验、版本文件路径规则，启动器、网关、发布工具共用 |
| `Launcher/Dfo.Launcher.Gateway` | 启动器网关（ASP.NET Core + SQLite）：公开API`/api/launcher/v2/`、运营后台`/admin/`、维护开关、版本记录、服务端绑定与轮询、登录转发 |
| `Launcher/Dfo.ReleaseTool` | 发布工具：`keygen`生成密钥对，`content`发布游戏内容（内容寻址对象 + 签名版本文件 + 不再使用的对象清单），`launcher`打包启动器并生成签名配置 |
| `Launcher/Dfo.Launcher.Mocks`、`Dfo.Launcher.FakeGame` | 测试与本地环境用：mock CDN、mock游戏服务端、假`DNF.exe` |
| `Launcher/*.Tests` | 启动器（含bUnit组件测试）、单机启动器、共享启动库、网关、更新子系统与发布工具的测试 |
| `Tool/e2e` | 本地e2e环境脚本、操作函数与启动器界面CDP驱动 |
| `Tool/PvfProxy` | 历史TCP中转/启动工具，不是正式登录器 |

网关配置见`Launcher/Dfo.Launcher.Gateway/appsettings.json`的`Gateway`节（数据库路径、签名公钥、轮询间隔等）；后台初始密码经`Gateway__Admin__InitialPassword`传入，不进仓库。与游戏服务端的接口见[游戏服务端接口约定](Document/GameServer-Interface.md)。

## 本地e2e环境

Windows PowerShell 5.1下一条命令准备并启动网关、mock CDN、mock游戏服务端与装好旧版本的游戏目录（产物、测试密钥和密码只在`artifacts/e2e/`）：

    powershell -ExecutionPolicy Bypass -File Tool/e2e/Start-LocalEnvironment.ps1 -Clean
    powershell -ExecutionPolicy Bypass -File Tool/e2e/Stop-LocalEnvironment.ps1

- 默认端口18180–18183，地址以`artifacts/e2e/env.json`为准；`-Clean -ReuseBuild`复用上次构建快速重置。
- 操作函数：`. .\Tool\e2e\lib\E2eApi.ps1`后`Use-E2eEnvironment`；结束进程只用停止脚本、`Stop-E2eLauncher`等函数，先加`-DryRun`看列表。
- 启动器界面驱动：`Tool/e2e/launcher_cdp.py`（Python 3 + websocket-client，经WebView2远程调试端口）。

参数、端口、操作函数与逐步验收见[e2e验收流程](Document/LauncherV2-E2E.md)。

## 界面结构

设计见[启动器V2设计稿](Document/LauncherV2-Design.md)（实现与设计稿的差异在第14节）与[交互原型](Document/prototype/launcher-v2.html)。

- 游戏目录是引导器所在目录；引导器从`launcher/app-<版本>/`启动启动器，并用`--game-dir`告知游戏目录。`Launcher.ini`、`Launcher.settings.json`、`Launcher.preferences.json`都在游戏目录。
- `MainWindow`只做宿主：无边框窗口、圆角、`BlazorWebView`、小屏按比例缩放；WebView2用户数据放在`%LOCALAPPDATA%\DfoLauncher\WebView2`，不写进游戏目录。
- `Shell/LauncherShell`是与UI技术无关的界面状态（服务器状态、账号卡、主按钮、游戏运行状态、内容更新与自更新），单测覆盖；`Components/*.razor`只负责渲染与转发操作，样式在`wwwroot/css/launcher.css`。
- 网关：`Gateway/GatewayConnection`按`Launcher.ini`的`BaseUrl`访问网关；资讯区与更新日志来自`Content/LauncherContentFeed.cs`（`GatewayContentFeed`）。
- 更新：`Updates/ContentUpdates`（内容更新，基于`Dfo.Launcher.Updates`）与`Updates/SelfUpdates`（启动器自更新）。
- 账号卡"登录"只在本地保存凭据，点"开始游戏"时先重查更新，再经网关登录并启动`DNF.exe`（票据180秒且只能兑换一次）。
- `--preview[=ready|update|downloading|offline|banner|maintenance|pvf|repair]`：用内存假服务和示例内容运行真实界面，不读写磁盘、不启动游戏，用于评审布局。

[配置与认证联调说明](Document/LauncherAuthRunbook.md)保留历史流程；服务端发布命令须在独立服务端仓库执行。

## 通信边界

启动器只与网关和CDN通过HTTP交互；网关通过HTTP调用游戏服务端的状态接口与登录接口；启动器用A21启动参数拉起`DNF.exe`。不引用服务端程序集或ClientHack源码。
认证API、凭证管理和游戏握手属于[服务端](https://github.com/Gloria-GK-406/DNF-JP-86-Server)，补丁属于[ClientHack](https://github.com/Gloria-GK-406/DNF-JP-86-ClientHack)。
本次不修改已部署客户端、账号或数据库。

[迁移来源与历史映射](Document/repository-split-origin.md)。
