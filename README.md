# DNF-JP-86-Launcher

独立Windows登录器（WPF宿主 + Blazor Hybrid界面），private。当前与ClientHack保持独立；未来合并属于后续任务。

## 构建、测试、发布

需要global.json指定的.NET 10 SDK和Windows Desktop Runtime；运行还需要Microsoft Edge WebView2运行时（Windows 10 1809+，Win10/11一般已自带，缺失时启动器会提示）。

    dotnet build DNF-JP-86-Launcher.slnx -c Release
    dotnet test Launcher/Dfo.Launcher.Tests -c Release
    dotnet publish Launcher/Dfo.Launcher -c Release -r win-x64 --self-contained false -o artifacts/publish

Launcher/为登录器与测试；Tool/PvfProxy是历史TCP中转/启动工具，不是正式登录器。

## 本地e2e环境

Windows PowerShell 5.1下一条命令准备并启动网关、mock CDN、mock游戏服务端与装好旧版本的游戏目录（产物、测试密钥和密码只在`artifacts/e2e/`）：

    powershell -ExecutionPolicy Bypass -File Tool/e2e/Start-LocalEnvironment.ps1 -Clean
    powershell -ExecutionPolicy Bypass -File Tool/e2e/Stop-LocalEnvironment.ps1

参数、端口与操作函数（`Tool/e2e/lib/E2eApi.ps1`）见[e2e验收流程](Document/LauncherV2-E2E.md)。

## 界面结构

设计见[启动器V2设计稿](Document/LauncherV2-Design.md)与[交互原型](Document/prototype/launcher-v2.html)。

- `MainWindow`只做宿主：无边框窗口、圆角、`BlazorWebView`、小屏按比例缩放；WebView2用户数据放在`%LOCALAPPDATA%\DfoLauncher\WebView2`，不写进游戏目录。
- `Shell/LauncherShell`是与UI技术无关的界面状态（服务器状态、账号卡、主按钮、游戏运行状态），单测覆盖；`Components/*.razor`只负责渲染与转发操作，样式在`wwwroot/css/launcher.css`。
- 账号卡"登录"只在本地保存凭据，点"开始游戏"时才发起HTTP登录并启动`DNF.exe`（票据180秒且只能兑换一次）。
- 占位：热更新（`Updates/IUpdateService`，当前`NotConfiguredUpdateService`）、公告与更新日志（`Content/ILauncherContentFeed`，当前`EmptyLauncherContentFeed`）、检查并修复、下载限速、启动器自更新横幅、诊断日志。接入网关和更新子系统时替换对应实现即可。
- `--preview[=ready|update|downloading|offline|banner]`：用内存假服务和示例内容运行真实界面，不读写磁盘、不启动游戏，用于评审布局。
[配置与认证联调说明](Document/LauncherAuthRunbook.md)保留历史流程；服务端发布命令须在独立服务端仓库执行。

## 通信边界

通过HTTP认证API和A21启动参数与外部程序交互，不引用服务端程序集或ClientHack源码。
认证API、凭证管理和游戏握手属于[服务端](https://github.com/Gloria-GK-406/DNF-JP-86-Server)，补丁属于[ClientHack](https://github.com/Gloria-GK-406/DNF-JP-86-ClientHack)。
本次不修改已部署客户端、账号或数据库。

[迁移来源与历史映射](Document/repository-split-origin.md)。
