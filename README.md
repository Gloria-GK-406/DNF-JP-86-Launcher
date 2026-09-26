# DNF-JP-86-Launcher

独立Windows WPF登录器，private。当前与ClientHack保持独立；未来合并属于后续任务。

## 构建、测试、发布

需要global.json指定的.NET 10 SDK和Windows Desktop Runtime。

    dotnet build DNF-JP-86-Launcher.slnx -c Release
    dotnet test Launcher/Dfo.Launcher.Tests -c Release
    dotnet publish Launcher/Dfo.Launcher -c Release -r win-x64 --self-contained false -o artifacts/publish

Launcher/为登录器与测试；Tool/PvfProxy是历史TCP中转/启动工具，不是正式登录器。
[配置与认证联调说明](Document/LauncherAuthRunbook.md)保留历史流程；服务端发布命令须在独立服务端仓库执行。

## 通信边界

通过HTTP认证API和A21启动参数与外部程序交互，不引用服务端程序集或ClientHack源码。
认证API、凭证管理和游戏握手属于[服务端](https://github.com/Gloria-GK-406/DNF-JP-86-Server)，补丁属于[ClientHack](https://github.com/Gloria-GK-406/DNF-JP-86-ClientHack)。
本次不修改已部署客户端、账号或数据库。

[迁移来源与历史映射](Document/repository-split-origin.md)。
