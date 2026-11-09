---
kind: rks-spec-result
outcome: completed
terminal_stage: verification
---

# Spec Result：共享启动库与单机启动器（spec-003）

## 已交付

启动器仓 `task/gate-api-and-standalone-launcher` 分支，提交 `d666ebf`、`a5bf5cd`、`f79c331`、`c6417c8`、`7829c69`、`06e56c2`、`8d14404`：

- **共享启动库** `Launcher/Dfo.Launcher.Launching`（只引用 Contracts）及其测试。联网版改为引用它，行为不变。
- **单机启动器** `Launcher/Dfo.Launcher.Standalone`，exe 为 `DfoLauncherLocal.exe`：
  - 从 `Launcher.ini` 读取 `BaseUrl` 与 `Token`。https 地址不限，http 只允许 loopback，地址不带路径；token 至少 32 个字符。
  - 直连 gate API：带 Bearer，不走代理，不跟随跳转。
  - 服务器状态共 8 种，胶囊文字与提示各不相同。
  - 注册、登录、记住账号；token 错误与账号或密码错误分开提示。
  - 开始游戏由共享库拼参数启动同目录的 `DNF.exe`，启动成功后关窗。
  - 单实例；预览场景 `ready`、`token`、`offline`、`config`。
  - 不含更新、自更新、资讯、更新日志、修复、设置。
  - 与联网版隔离：互斥体前缀 `DfoLauncherLocal-`，WebView2 目录 `%LOCALAPPDATA%\DfoLauncherLocal\WebView2`，偏好文件 `Launcher.local.preferences.json`。
- **测试** `Launcher/Dfo.Launcher.Standalone.Tests`，共 229 个。
- `.gitignore` 忽略 `*.preferences.json`。
- **文档** `Document/StandaloneLauncher.md`，内容包括：构建与自包含发布、部署边界、ini 规则、token 说明、覆盖旧版的步骤（移入备份）、一键包启动脚本需改用新 exe、状态对照表。README 项目表同步更新。

## 验证

- 完成验证：`verification/completion-evidence.md`
- 漂移评审：`reviews/drift-review.md`
- 终审：`reviews/change-review.md`（第 2 轮）

## 需要联调时处理或告知用户的事项

- **两步登录流程**：先在本地登录，点"开始游戏"时才联网登录。这与旧版"一键登录并启动"不同，契约要求联调时请用户确认。
- **旧版记住的账号不迁移**：偏好文件改了名，升级后需要重新输入账号和密码。
- **一键包启动脚本需要改动**：`Server\Start-OneKey.ps1` 中有两处 `Dfo.Launcher.exe`，要改为 `DfoLauncherLocal.exe`，并把一键包的 `Launcher.ini` 改成带 Token 的新格式。一键包不在仓库内，这里没有改。

## 残余风险

- **token 回显**：如果服务端在错误消息里回显 token，界面会原样显示。gate 约定的消息都是固定文字，这种情况不会发生。
- **ticket 未核对值**：AC-007 只核对了 ticket 的格式，没有与 mock 签发的值比对。
- **WebView2 数据目录**：在 `MainWindow` 中的赋值没有测试，也没有"不设环境变量"条件下的运行证据；`WEBVIEW2_USER_DATA_FOLDER` 会覆盖程序设置的目录。
- **检查锁的竞态分支**：执行权交出后再争取的那条分支，没有确定性的测试用例。
- **自包含发布的副作用**：运行时文件会放进游戏目录，同目录中依赖框架的 .NET 程序会受影响。
- **偶发失败的旧测试**：Updates 项目有两条，即 `MockCdnTests.DeletedFileReturnsNotFound` 和 `ContentApplierTests.DefaultProbeRecognizesGameRunningFromThisDirectory`。与本 Spec 无关，建议单独登记为技术债。

## 仓库结果

- 改动路径：
  - `Launcher/Dfo.Launcher.Launching(.Tests)`、`Launcher/Dfo.Launcher.Standalone(.Tests)`
  - `Launcher/Dfo.Launcher/Dfo.Launcher.csproj`，以及从联网版迁出的 `GameLauncher.cs` 和对应测试
  - `DNF-JP-86-Launcher.slnx`、`.gitignore`、`README.md`、`Document/StandaloneLauncher.md`
- Spec 基线：`32e6865`
- 回滚：不适用（completed）
