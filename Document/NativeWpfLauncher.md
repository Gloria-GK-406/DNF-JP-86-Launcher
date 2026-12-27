# 纯 WPF 联网登录器 1.0.0

## 安装与运行

关闭同一游戏目录的登录器和游戏，把 ZIP 解压到含 `DNF.exe` 和联网版 `Launcher.ini` 的游戏目录。打开 `launcher/wpf-compat/DfoLauncherWpf.exe`。程序会从这个目录结构识别游戏根目录，也可用 `--game-dir "游戏目录"` 显式指定。

兼容包为 Windows x64，内含 .NET 8.0.34 Desktop Runtime。登录、资讯、内容更新、修复和 A21 启动使用原联网版接口与配置。兼容版自身由新版 ZIP 手动替换，同一游戏目录可通过原来的 `DfoLauncher.exe` 切回常规入口。

## 构建

使用仓库指定的 .NET SDK，在 PowerShell 中发布。变量 `$launcherSigningPublicKey` 应传入目标网关内容发布使用的 Ed25519 公钥的 Base64 值。

```powershell
dotnet publish Launcher/Dfo.Launcher.Wpf -c Release -r win-x64 --self-contained true -p:Version=1.0.0 -p:RuntimeFrameworkVersion=8.0.34 "-p:LauncherSigningPublicKey=$launcherSigningPublicKey" -o artifacts/wpf-release/launcher/wpf-compat
```

ZIP 内保留 `launcher/wpf-compat/` 层级。预览可直接使用 `--preview=ready`、`--preview=update`、`--preview=maintenance`、`--preview=pvf`、`--preview=repair` 或 `--preview=largeupdate`。
