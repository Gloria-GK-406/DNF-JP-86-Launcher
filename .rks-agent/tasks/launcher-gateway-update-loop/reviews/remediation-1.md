---
kind: rks-remediation
review: reviews/change-review.md
round: 1
branch: task/launcher-gateway-update-loop
base: e60d76096694ce848d9cea2d7656edb3284d70a5；修复已提交为 52e6f99
date: 2026-11-09
scope: B-1、N-2、N-3、N-4、N-5、N-6（N-1、N-7 由主代理处理）
---

# 修复记录（第 1 轮）：完整结果评审的修复项

## 结果

| 项 | 状态 |
|---|---|
| B-1 安装包地址规则三处不一致（阻塞） | 已修 |
| N-2 mock 票据与口令 | 已处理 |
| N-3 TASK-14 Remaining 中的 E3 | 已追加更正 |
| N-4 残留风险补记 | 已补 |
| N-5 约定文档 401 歧义 | 已改，并补测试核对 mock、网关、启动器 |
| N-6 玩家可见错误消息带规则说明 | 已修 |

- `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
- `dotnet test DNF-JP-86-Launcher.slnx`：Dfo.Launcher.Tests 163、Dfo.Launcher.Gateway.Tests 328、Dfo.Launcher.Updates.Tests 688，全部通过，0 失败，0 跳过（修复前 162 + 321 + 657；新增 1 + 7 + 31）。
- 未运行 `Tool/e2e` 的启动/停止脚本，未结束任何进程，未 commit。

## B-1 启动器安装包地址的校验规则

**改动**

- `Launcher/Dfo.Launcher.Contracts/Manifests/ContentManifestRules.cs`：新增 `IsAllowedPackageUrl(string?)`，直接复用 `IsAllowedObjectBase`（https；http 只限 `localhost` 与回环 IP；不带用户信息、查询串、片段；有主机名）。单独起名是为了让三处调用点写明校验的是安装包地址。
- 网关 `Launcher/Dfo.Launcher.Gateway/Releases/ManifestRules.cs`：`ValidateLauncher` 改为调用 `ContentManifestRules.IsAllowedPackageUrl`，删除只查 http/https 的私有 `IsHttpUrl`。不合格时仍是 `invalid_manifest`（沿用 `ManifestRules.Invalid`），消息与 `objectBase` 的同一格式。结构校验在下载安装包之前，所以被拒时不访问 CDN。
- 发布工具：
  - `Launcher/Dfo.ReleaseTool/ReleaseOutput.cs`：`ParseBaseUrl` 增加参数 `Func<string?, bool> isAllowed`，按调用方传入的共享规则校验，不合格报用法错误（退出码 2）。
  - `LauncherPublisher.cs`：`--url-base` 按 `IsAllowedPackageUrl` 校验；拼好的安装包地址在读私钥、写任何产物之前再按同一规则查一次。
  - `ContentPublisher.cs`：`--object-base` 按 `IsAllowedObjectBase` 校验（此前要到扫描源目录后的 `EnsureValid` 才拒绝，退出码 1；现在在读源目录前就拒绝，退出码 2）。
- 启动器 `Launcher/Dfo.Launcher.Updates/SelfUpdate/LauncherSelfUpdater.cs`：`Verify` 改为调用 `IsAllowedPackageUrl`（规则不变）；注释改为如实描述：验签后校验版本号、安装包地址（与网关、发布工具 `--url-base` 同一条规则）、sha256、大小。原注释"按网关同样的规则校验内容"已删除。

**测试**

- 网关 `AdminVersionApiTests.LauncherUrlRejectedBySharedRuleIsInvalidManifest`（6 例：非本机 http 两种、带查询串、带片段、带用户信息、ftp）：用测试密钥重新签名后，预检 `valid=false` 且首个错误码为 `invalid_manifest`、`packageVerified=false`；添加返回 400 `invalid_manifest`；版本数不变、无有效版本；CDN 请求为 0（没有下载安装包）。本机 http 的启动器地址被接受由已有的 `LauncherVersionIsVerifiedAgainstPackage` 覆盖（mock CDN 在 127.0.0.1）。
- 发布工具 `LauncherPublisherTests`：
  - `UrlBaseRejectedBySharedRuleWritesNothing`（7 例：`http://cdn.example.com`、`http://10.0.0.12:8080/cdn`、查询串、片段、用户信息、ftp、无 scheme）：退出码 2，stderr 含"错误：--url-base 必须是"，输出目录不存在。
  - `LoopbackHttpUrlBaseIsAccepted`（3 例：127.0.0.1、localhost、[::1]）：成功，配置中的 `url` 符合 `IsAllowedPackageUrl`。
  - `ContentPublisherTests.PlainHttpObjectBaseOutsideLoopbackIsRejectedWithoutWritingAnything` 按新的拒绝时机调整：退出码 2、stderr 含"错误：--object-base 必须是"，输出目录不存在。
- 启动器 `LauncherSelfUpdaterTests`：
  - `SignedButInvalidContentIsInvalidManifest` 增加 3 例（`http://10.0.0.12/…`、带片段、相对地址），并断言没有请求安装包。
  - 新增 `AllowedPackageUrlPassesVerification`（4 例：https、127.0.0.1、localhost、[::1]）：检查结果为 `UpdateRequired`，无错误码。
- 共享规则 `ContentManifestRulesTests.PackageUrlRule`（13 例）：断言期望值，并断言与 `IsAllowedObjectBase` 对同一输入结果相同。

**变异检查**：把 `IsAllowedPackageUrl` 临时改回旧网关的宽松规则（任意 http/https、无片段），Updates.Tests 12 个失败（规则 4、发布工具 4、自更新 4），Gateway.Tests 4 个失败（非本机 http 两种、查询串、用户信息）。已恢复，恢复后全量构建与测试通过。

**设计稿**：第 14.2 节"本地测试环境使用 HTTP"一行改为写明两个共享规则；新增"安装包地址的校验位置"一行（三处调用点与 B-1 的原因）；第 14.6 节"发布前校验"补上 `--url-base`。

## N-6 玩家可见的错误消息

**改动**

- `Launcher/Dfo.Launcher.Updates/Content/ContentUpdateModels.cs`：`ContentCheckResult` 新增常量 `InvalidSignatureMessage = "更新文件的签名无效。"`、`InvalidManifestMessage = "更新文件无效。"`；`Message` 注明是给界面的短消息，`Errors` 注明是具体原因、只供排查、不显示给玩家。
- `ContentUpdateChecker.cs`：版本文件被拒时 `Message` 取上述常量，不再取 `Errors` 的第一条；逐条原因（含路径规则说明）只留在 `ContentCheckResult.Errors`。界面（`ActionBar.razor` 的"无法检查更新"）显示的就是 `Message`，所以 A-11.2 的情形现在只显示"更新文件无效。"。
- 启动器的事件日志（`ILauncherEventLog`）只记录事件码、不带详情，本次没有扩展它；详细原因的去处是内部字段 `Errors`。

**测试**

- `PathGuardTests.InvalidManifestIsRejectedWithoutTouchingGameDirectory`（17 例）：增加断言 `Message == InvalidManifestMessage`，且 `Message` 不是任何一条 `Errors`。
- 新增 `PathGuardTests.OutOfBoundsPathShowsShortMessageAndKeepsDetailInErrors`：复现 A-11.2（`../evil.txt`），`Message` 为"更新文件无效。"、不含路径；`Errors` 只有一条，含路径与规则说明。
- `ContentUpdateCheckerTests.UntrustedSignatureIsInvalidManifest`、`ContentUpdaterTests.CheckFailuresMapToStates`：断言签名无效时的消息为 `InvalidSignatureMessage`（后者核对消息经 `ContentUpdater` 快照原样到界面层）。

**变异检查**：把 `Message` 改回 `verification.Errors.FirstOrDefault()`，Updates.Tests 20 个失败。已恢复。

**未做**：e2e 证据 `evidence/e2e/A-11-2-rejected-state.json` 记录的是修复前的界面文字，属于历史证据，没有改，也没有重跑 e2e（本轮不允许运行 e2e 脚本）。设计稿第 14.5 节新增"版本文件被拒时的提示"一行。

## N-5 约定文档中 401 的含义

**核对的实际行为**

- mock 服务端（`Launcher/Dfo.Launcher.Mocks/MockGameServer.cs`）：状态接口 token 错误返回 401；注册、登录的 token 错误返回 401 `unauthorized`（"token 缺失或不匹配。"），账号或密码错误返回 401 `invalid_credentials`。
- 网关：轮询只看状态码，401 判"无效"（`GameServerClient`）；注册、登录在 `ready` 时原样转发，不区分 401 的原因。
- 启动器（`LauncherShell`）：登录失败时只有 `invalid_credentials`、`invalid_request` 或带 `fieldErrors` 才清空密码、退回登录表单；`unauthorized` 走"启动失败"分支，显示服务端给出的消息，保持登录状态。

**文档改动**（`Document/GameServer-Interface.md`）：第 2 节把 401 拆为两种情况（状态接口 401 只表示 token 错误；注册、登录的 401 按 `code` 区分，`unauthorized` 为 token 错误，`invalid_credentials` 为账号或密码错误）；第 3.3 节 401 一行注明状态接口只有这一种含义；第 4 节错误表新增 401 `unauthorized`；第 4 节转发规则改写原来"401 只代表账号或密码错误"一句；第 6 节第 2 条要求服务端 token 错误时返回 401 `unauthorized`，不能用 `invalid_credentials`。

**测试**

- 网关 `ForwardingTests.TokenRejectedBeforeNextPollIsForwardedAsUnauthorized`：ready 之后把 mock 切到 `Unauthorized`、不刷新轮询，经网关登录得到 401、`code` 为 `unauthorized`，mock 记录 1 次 401 请求。
- 启动器 `LauncherShellTests.Token_rejection_from_the_server_is_not_treated_as_wrong_credentials`：登录得到 401 `unauthorized` 时仍为已登录、`AccountError` 为空、`LaunchError` 为服务端消息、没有启动游戏。
- 这两条固定的是现有行为（文档改成与它一致），不是行为变更，所以没有做变异检查。

## N-2 mock 票据与口令

- `evidence/e2e/A-02-fake-dnf-launch.json`（2 处）与 `evidence/e2e/run.md`（1 处）中 mock 签发的票据替换为 `<ticket>`；`run.md` 该句补注"提交前票据已打码"，保留"票据 32 位大写十六进制"这一可核对的事实。
- 检查：在 `evidence/e2e/` 下按 `\b[0-9A-F]{32}\b` 搜索，0 处；原票据字面值 0 处。
- 口令 `Passw0rd-e2e` 保留；`Document/LauncherV2-E2E.md` A-02 第 2 步注明账号 `e2e01` 与该口令仅用于 mock 环境，A-03、A-05 的 `Invoke-E2eGatewayLogin` 用的也是它。
- 另外发现（未改，超出"evidence/e2e/"的范围，交主代理决定）：`tasks/TASK-13.md` 第 282 行还有一张 mock 票据 `2A74…6612`（TASK-13 的 Result 原文）。

## N-3 TASK-14 中的 E3

- 在 `tasks/TASK-14.md` 末尾追加"更正（2026-11-09，完整结果评审 N-3）"一节：E3 已撤销，未修的已知问题只有 E2、E4；上文原文不改。
- 检查：`git diff` 中该文件只有 5 行新增，没有删除；`run.md` 第 392 行 E3 已标"评审更正，撤销"，与更正一致。

## N-4 残留风险补记（`Document/LauncherV2-Design.md`）

| 来源 | 写入位置 | 内容 |
|---|---|---|
| TASK-01 | 14.2"签名输入的转义规则" | 签名输入依赖 .NET 默认 `JavaScriptEncoder` 的转义集合；.NET 日后若改变规则，含需转义字符的旧签名可能失效。已核对 `ManifestCanonicalizer` 的 `CompactOptions` 没有设置 `Encoder` |
| TASK-05 | 14.1"已知限制：重置后台密码的命令行输出" | `reset-admin-password` 在 GBK 控制台经管道读取时中文乱码，只影响显示 |
| TASK-06 | 14.1"已知限制：后台页面的验证范围" | 系统文件对话框与拖放未实际操作；`admin.js` 没有自动化测试 |
| TASK-12 | 14.4"测试缺口：解压超出声明大小" | 解压时实际写出超过条目声明大小的防线没有专门测试 |

## 行尾

- 新文件（本记录）用 LF。
- 改动的已有文件保持各自原来的行尾，没有混用：代码与测试文件原为 LF 的仍为 LF；`Document/*.md`、`run.md`、`A-02-fake-dnf-launch.json`、`TASK-14.md`、`ContentPublisher.cs`、`ContentPublisherTests.cs` 在仓库中原为 CRLF，保持 CRLF。整份转成 LF 会让这些文件整篇出现在 diff 中，是否统一转换交主代理决定。
- 检查：对 `git diff --name-only` 的每个文件比较 CR 数与行数，CRLF 文件两者相等，LF 文件 CR 为 0。

## 改动文件

- 产品代码：`Launcher/Dfo.Launcher.Contracts/Manifests/ContentManifestRules.cs`、`Launcher/Dfo.Launcher.Gateway/Releases/ManifestRules.cs`、`Launcher/Dfo.ReleaseTool/ReleaseOutput.cs`、`Launcher/Dfo.ReleaseTool/LauncherPublisher.cs`、`Launcher/Dfo.ReleaseTool/ContentPublisher.cs`、`Launcher/Dfo.Launcher.Updates/SelfUpdate/LauncherSelfUpdater.cs`、`Launcher/Dfo.Launcher.Updates/Content/ContentUpdateChecker.cs`、`Launcher/Dfo.Launcher.Updates/Content/ContentUpdateModels.cs`
- 测试：`Launcher/Dfo.Launcher.Gateway.Tests/AdminVersionApiTests.cs`、`Launcher/Dfo.Launcher.Gateway.Tests/ForwardingTests.cs`、`Launcher/Dfo.Launcher.Tests/Shell/LauncherShellTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/Contracts/ContentManifestRulesTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/ReleaseTool/LauncherPublisherTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/ReleaseTool/ContentPublisherTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/SelfUpdate/LauncherSelfUpdaterTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/Updates/PathGuardTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/Updates/ContentUpdateCheckerTests.cs`、`Launcher/Dfo.Launcher.Updates.Tests/Updates/ContentUpdaterTests.cs`
- 文档：`Document/GameServer-Interface.md`、`Document/LauncherV2-Design.md`、`Document/LauncherV2-E2E.md`
- 任务目录：`tasks/TASK-14.md`、`evidence/e2e/A-02-fake-dnf-launch.json`、`evidence/e2e/run.md`、`reviews/remediation-1.md`（新）
