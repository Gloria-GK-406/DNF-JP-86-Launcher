---
kind: rks-review
review: complete-result
criteria: mixed（code + deliverable，含页面）
target:
  branch: task/launcher-gateway-update-loop
  baseline: 2ab06c0
  head: 52e6f991ef70b0c9c3cc81663a87b7bb98cffeed
  range: 2ab06c0..52e6f99（第 1 轮 2ab06c0..e60d760；第 2 轮复审 e60d760..52e6f99，remediation 1）
  rounds:
    - round: 1
      head: e60d76096694ce848d9cea2d7656edb3284d70a5
      verdict: changes_required
    - round: 2
      head: 52e6f991ef70b0c9c3cc81663a87b7bb98cffeed
      verdict: approved
governing:
  - TaskContract.md（revision 2，SC-1–SC-12）
  - spec.md（含 Amendments A-1）
  - plan.md
  - Document/LauncherV2-Design.md 第 13、14、15 节
verdict: approved
date: 2026-11-09
---

# 完整结果评审：launcher-gateway-update-loop

## 评审范围与做法

- 独立评审者，未参与任何单元的实现或评审。按 reviewing-work 的 complete-result 路线，应用 Code 与 Deliverable 两套准则（mixed），并检查两者之间的接口一致性。
- 读了：TaskContract、Spec（含 A-1）、Plan；`git log/diff 2ab06c0..HEAD`；TASK-01 至 TASK-14 的 Result 与评审记录；`evidence/e2e/run.md` 与抽查的证据文件；`evidence/admin-ui/checks.md`；设计稿第 12.1、13、14、15 节的 diff；`Document/GameServer-Interface.md`；网关、更新子系统、自更新、启动器外壳与发布工具中与集成相关的源码。
- 本评审亲自复现：
  - `dotnet build DNF-JP-86-Launcher.slnx`：0 警告，0 错误（增量构建，HEAD `e60d760`，工作区干净）。
  - `dotnet test DNF-JP-86-Launcher.slnx --no-build`：Dfo.Launcher.Tests 162、Dfo.Launcher.Gateway.Tests 321、Dfo.Launcher.Updates.Tests 657，全部通过，0 失败，0 跳过。
  - 全仓密钥/口令搜索（见第 3 节）。
- 未运行 `Tool/e2e` 的启动/停止脚本，未结束任何进程。e2e 结论以执行记录与证据文件为准，并抽查了证据与记录的一致性。

## 1. 逐条对照

### 1.1 Success Conditions

| SC | 结论 | 证据与说明 |
|---|---|---|
| SC-1 公开 API | 满足 | `GatewayStatusEvaluatorTests.DecisionTable`/`DecisionTableHasFortyCombinations`、`StatusEndpointTests`（维护只返回 status、判断顺序、无 Script.pvf 跳过比较）、`PublicContentTests`（最新 5 条、活动按时钟过滤、维护中照常返回、changelog 分页、无版本 404 `no_version`）、`ForwardingTests`（ready 原样转发、其余拒绝且不转发）；e2e A-03、A-05、A-09、C-03、C-04（`A-03-login-response.txt` 503 `maintenance`、`A-05-login-response.txt` 503 `pvf_mismatch`，mock 请求数不变） |
| SC-2 绑定与轮询 | 满足 | `ServerBindingTests`、`AdminServerApiTests`、`FreshnessAndProbeTests`（200/401/非法/连接失败、非 200 的 2xx 判无效、快照新鲜度）、`UnhealthyServerDoesNotTurnOnMaintenance`；e2e A-05、A-09（9.3 修复后复验 `A-09-3-retest-api.json`）、C-07 |
| SC-3 运营后台页面 | 满足 | `evidence/admin-ui/checks.md` + 33 张截图（TASK-06）；e2e C-01 至 C-09（取消二次确认后开关不变、PVF 图标与悬停、深浅色、操作记录翻页、控制台 0 脚本错误 `C-09-console.txt`）。C-05 的"不通过"只是大小单位口径（E1），SC-3 未对单位提要求，已列为待裁定 |
| SC-4 接口约定 | 满足 | `Document/GameServer-Interface.md`（路径、Bearer 认证、字段、错误语义、兼容规则、服务端仓需要的改动）；mock 按它实现，`ServerBindingTests.PollerCallsStatusEndpointWithBearerToken`、`ForwardingTests`；e2e `A-02-mock-server-requests.json`（`/api/launcher/v1/{register,login}`、`authorizationValid` true、`forwardedFor`）。一处措辞歧义见 N-5 |
| SC-5 发布工具与签名 | 满足（字面），但有集成缺陷 B-1 | `SigningTests`（篡改、换密钥、删签名均失败）、`ContentPublisherTests`、`LauncherPublisherTests`、`AdminVersionApiTests`（篡改/他钥/无签名被拒）；e2e 全程使用发布工具产物。B-1：启动器配置的安装包地址，网关与发布工具接受的范围比启动器宽 |
| SC-6 内容更新 | 满足 | `ObjectDownloaderTests`（并发 ≤4、暂停/重建下载器后 Range 续传、限速、重试、哈希不符丢弃）、`ContentApplierTests`、`ContentUpdaterTests`、`PathGuardTests`、`ContentManifestRulesTests`；e2e A-04（`A-04-cdn-requests.json` 中续传的 206 与 `.part` 长度一致）、A-06、A-10、A-11、B-01 至 B-04 |
| SC-7 检查并修复 | 满足 | `ContentRepairPlannerTests`、`RepairRestoresManagedFilesAndRewritesInstallState`；e2e A-07（缺失与改动恢复、不受管文件不动、installed.json 重写）、A-08 |
| SC-8 Script.pvf 启动校验 | 满足 | `ModifiedPvfWithSameVersionDownloadsOnlyPvf`、`ModifiedPvfBlocksGameUntilUpdated`；e2e A-06（版本号相同仍只下载 PVF，期间主按钮为"更新"） |
| SC-9 自更新（真实进程，含回退） | 满足 | e2e A-12（横幅期间不能登录，重启进入 `app-1.0.1`，`A-12-step5-game-state.json` 指针 `{1.0.1,1.0.0,true,0}`，只剩两个版本目录，引导器随包更新）；A-13（`A-13-step4-game-state.json` attempts=2；`A-13-step6-processes.json` 运行的是 `app-1.0.1`，旧目录已清理）。回退瞬间的指针未采到，以进程路径与目录清理为证，足够 |
| SC-10 通信闭环 | 满足 | `LauncherShellTests.Each_gateway_status_sets_the_capsule_the_prompt_and_whether_the_game_can_start`、`LauncherAppTests`（两个资讯标签、更新日志、不可达重试）、`GatewayContentFeedTests`；`LauncherApiClient`、`UpdateService` 已删除，`ILauncherContentFeed` 只剩 `GatewayContentFeed`；e2e A-01、A-02（`A-02-fake-dnf-launch.json` 参数中 channel 与 32 位大写票据、工作目录为游戏目录）、A-03、A-05、A-09 |
| SC-11 本地环境与 e2e | 满足 | `Tool/e2e/Start-LocalEnvironment.ps1`（`A-00-start.txt`：一次 `-Clean` 起全部服务、生成 3 个内容版本与 3 个启动器版本）、`Stop-LocalEnvironment.ps1`；`Document/LauncherV2-E2E.md` 覆盖 RQ-054 全部 14 项；`run.md` 31 步逐步实际结果与证据，1 步不通过（C-05）已如实列为待裁定 |
| SC-12 构建、测试、设计稿 | 满足 | 本评审复现构建 0 警告、1140 个测试全过；设计稿第 12.1 节进度、第 13 节未决项、第 14 节偏差、第 15 节部署事项。Spec EV-001 要求的 `verification/` 目录尚不存在，按 Plan 属于评审之后的完成验证，见 N-7 |

### 1.2 Requirements / Acceptance Criteria

| RQ（AC） | 结论 | 证据与说明 |
|---|---|---|
| RQ-001（AC-001） | 满足 | 约定文档；mock 与网关联调测试；N-5 |
| RQ-002（AC-002） | 满足 | `ManifestCanonicalizer` 去顶层 `signature` 后紧凑序列化；`SigningTests`；三方共用 Contracts |
| RQ-010（AC-010） | 满足 | 决策表 40 种组合；维护中 content/launcher/notices 照常；7 条公告返回 5 条 |
| RQ-011（AC-011） | 满足 | `ForwardingTests`（原样返回、错误体逐字节、不转发、错误码区分）；转发路径不记录请求体 |
| RQ-012（AC-012） | 满足 | 四种绑定结果、轮询随 mock 变化、`TokenNeverAppearsInAnyResponse`；后台只显示 `••••` 加末 4 位 |
| RQ-013 | 满足 | 维护切换不访问服务端、写记录；PVF 不一致不切维护；无 Script.pvf 条目跳过 |
| RQ-014（AC-014） | 满足（字面） | 版本不大于、签名无效、对象不可下载、安装包 sha256/大小不符均被拒；`VersionsCannotBeDeletedOrModified`。启动器配置的 url 校验与启动器不一致，见 B-1 |
| RQ-015（AC-015） | 满足 | 公告/活动/轮播上限/操作记录测试；`DatabaseHasNoPlaintextPassword`、`AllDataSurvivesRestart` |
| RQ-016 | 满足 | 单账号、PBKDF2、初始密码只经配置或环境变量；仓库无初始凭据 |
| RQ-017（AC-017） | 满足 | 见 SC-3 |
| RQ-018 | 满足 | SQLite；重启保留测试 |
| RQ-020 | 满足 | 内容寻址、只写不存在的对象、5% 压缩阈值、`--base` 差异与不再使用的对象；发布前按共享规则校验 |
| RQ-021 | 满足（字面） | 产出 zip 与签名配置；但 `--url-base` 接受非本机 http，见 B-1 |
| RQ-022 | 满足 | `keygen`，不覆盖已有私钥；仓库无私钥 |
| RQ-030（AC-030） | 满足 | 三种不可用提示文字与 e2e 截图一致，均禁止开始游戏；ready 时经网关登录并按 `server.launch` 启动 |
| RQ-031（AC-030） | 满足 | 两个标签、轮播、纯文本（`white-space: pre-wrap` 的文本节点）、不可达可重试（E2 为恢复时机的观察项，不违背需求） |
| RQ-032（AC-032，A-1） | 满足 | `SameVersionAndPvfIsUpToDateWithoutReadingOtherFiles`、`MissingInstalledJsonNeedsRepair`；A-1 已在设计稿 14.3 记为实现说明 |
| RQ-033 | 满足 | 见 SC-8 |
| RQ-034（AC-034） | 满足 | 见 SC-6；A-04 进度区显示版本、已下载/总量、速度、剩余时间 |
| RQ-035（AC-035） | 满足 | `GameRunningChangesNothing`、`ProtectedAndReservedPathsAreNeitherDeletedNorOverwritten`、`InterruptedApplyKeepsOldInstallStateAndSecondRunCompletes`、`MissingObjectFailsUntilRecheckedAfterRestore`；e2e A-10、B-02 至 B-04 |
| RQ-036（AC-035） | 满足 | 共享 `ContentManifestRules` + 启动器侧 `ResolvePath`；e2e A-11（网关预检拒绝 6 种路径，冒牌网关下启动器拒绝且游戏目录无改动） |
| RQ-037（AC-037） | 满足 | 齿轮菜单与设置页两处入口均有组件测试；A-07 |
| RQ-038（AC-038） | 满足 | 见 SC-9 |
| RQ-039 | 满足 | `BootstrapDecision` 测试（无指针取最高可启动版本、损坏指针、缺 exe 回退）；引导器随包更新的 e2e 在 A-12 |
| RQ-040（AC-002） | 满足 | 公钥只经 `-p:LauncherSigningPublicKey` 嵌入，仓库内为空；`TrustNotConfiguredRefusesWithoutAnyRequestOrFileAccess`；设计稿 14.2 与 15 写明"发布前必须换成生产公钥" |
| RQ-041（AC-030） | 满足 | 占位实现已删除；`--preview` 场景测试 `Every_scenario_renders_its_state` 与 `evidence/launcher-ui/` 截图 |
| RQ-050 至 RQ-053（AC-050） | 满足 | MockCdn（Range、删除对象模拟 404）、MockGameServer（健康/401/非法/停止、设置 pvfSha256、记录请求）、FakeGame、一键脚本 |
| RQ-054（AC-050） | 满足 | 流程文档覆盖全部 14 项场景，另加"应用中断后有效版本变化" |
| RQ-055（AC-050） | 满足 | 31 步全部执行；9.3 修复后复验；C-05 列为已知问题 |
| RQ-056（AC-056） | 满足 | 设计稿 12.1、14、15；HTTP 测试环境与测试信任根均已记入 |
| RQ-060（AC-060） | 满足 | 构建与测试复现；`ProjectReference` 全在本仓 `Launcher/` 与 `Tool/e2e/` 内，无服务端仓路径 |
| RQ-061 | 基本满足 | 后台与启动器新增界面未见导语或填充文字；一处玩家可见错误消息带规则说明，见 N-6 |

## 2. 单元之间的集成

逐项核对了以下接缝：

- **网关与启动器的状态规则**：错误码 `maintenance`/`server_unavailable`/`pvf_mismatch` 与启动器提示一一对应（组件测试 + e2e A-03、A-05、A-09）。PVF 比较两端都用 `ContentManifest.FindPvf()`（忽略大小写）。一致。
- **版本文件路径规则**：网关 `ManifestRules.ValidateContent`、启动器 `ManifestValidator`、发布工具 `ContentPublisher` 都调用共享的 `ContentManifestRules.Validate`（含 `IsAllowedObjectBase`）。一致。e2e A-11 证实网关先拦下。
- **启动器配置（安装包地址）规则：不一致，见 B-1。**
- **自更新与界面阻塞**：`BlocksLogin`（需要更新/下载中/待重启/失败）与 `SelfUpdateAllowsStart`（只有 UpToDate、NotApplicable）合起来，使自更新的任何非正常状态都不能开始游戏；开始前重查自更新与内容。e2e A-12 证实横幅期间登录、注册、修复都被禁用。一致。
- **e2e 实际覆盖范围**：与 RQ-054 逐项对应；以下只有自动化测试、没有 e2e：DNF.exe 运行中拒绝应用、单文件重试 3 次后报错、K3 坏版本循环（A-13 先发布了 1.0.3，循环本身由 TASK-09 的测试固定）。这些在 Spec 中本就只要求自动化测试，不构成缺口。

## 3. TaskContract 约束

| 约束 | 结论 | 说明 |
|---|---|---|
| 不引用服务端仓 | 满足 | 全部 `ProjectReference` 在本仓内；代码、脚本中无 `DNF-JP-86-Server`/`Dfo.Server` 引用。约定文档第 6 节点名服务端仓的文件，是给服务端仓的改动说明，不是代码引用 |
| 不提交密码、票据、私钥 | 满足（附 N-2） | `git ls-files` 无 `Launcher.ini`、`preferences.json`、`*.key`、`*.pem`、`secrets*`、数据库文件；`artifacts/` 被 `.gitignore` 忽略；无 `PRIVATE KEY` 标记、无硬编码 base64 密钥；把 `artifacts/e2e/secrets.json` 的后台密码与服务端 token、`artifacts/e2e/keys/` 的私钥与公钥逐个对全部已跟踪文件做字节搜索，0 处命中；`Dfo.Launcher.csproj` 与网关 `appsettings.json` 的公钥均为空。但 mock 账号的口令字面值与一张 mock 签发的票据已提交，见 N-2 |
| 文档中文、放 `Document/` | 满足 | 新增 `GameServer-Interface.md`、`LauncherV2-E2E.md` 均在 `Document/`，中文；`Document/` 外没有新增 md（任务目录除外） |
| 界面不放解释性文字 | 基本满足 | 见 RQ-061 与 N-6 |
| 偏离第 13 节已定决定须先问用户 | 未发现改变已定决定的偏离；有一处字面偏离未向用户说明，见 N-1 | 逐条核对了第 13 节已定项：维护与服务端无关且维护中只返回 status（A-03）、启动器一律强制、公告最新 5 条、PVF 两处拒绝式兜底、版本只增、单账号、绑定前不显示维护开关等，实现一致。"检查更新只比版本号"按 Spec A-1 处理并记入 14.3 |

## 4. 已知问题与待裁定项的披露

- 三个已知待裁定项都已如实列出，没有被当成"已完成"：
  - **E1 大小单位**：设计稿第 13 节待定项 5；`run.md` C-05 判"不通过"，汇总为"14 通过、1 不通过"；设计稿 12.1 也写明。
  - **坏启动器版本"回退 → 再次强制更新"循环**：第 13 节待定项 4，写明"现状有测试固定"；TASK-14 写明本次 e2e 未单独观察。
  - **NoRemoteVersion / TrustNotConfigured 不能开始游戏**：第 13 节待定项 6。
- 其他已知问题：E2、E4 在 `run.md` 与 TASK-14 列出；14.3 的"文件与目录互转"已知限制、14.4 的引导器残留风险、第 15 节的 ForwardedHeaders 缺失都已写明。
- 披露上的小瑕疵（非阻塞）：
  - TASK-14 Result 的 Remaining 仍把 E3 列为"已知问题（未修）"，而 `run.md` 与同文件的评审段已撤销 E3。见 N-3。
  - 前序单元的几项残留风险没有进入设计稿或最终记录：签名输入依赖 .NET 默认 `JavaScriptEncoder` 转义集合（TASK-01）、`reset-admin-password` 在 GBK 控制台中文乱码（TASK-05）、系统文件对话框与拖放未实测且后台脚本没有自动化测试（TASK-06）、解压"实际字节超过声明大小"没有专门测试（TASK-12）。见 N-4。

## 5. 是否有只靠自我声明的成功条件

没有。每条 SC 都有可核对的证据，且关键证据经本评审抽查或复现：

- 构建与测试：TASK-14 的声明已由本评审复现（0 警告、162/321/657 全过）。
- e2e：抽查 `A-02-fake-dnf-launch.json`、`A-02-mock-server-requests.json`、`A-03`/`A-05` 登录响应、`A-11-2-checks.txt`、`A-12-step5-game-state.json`、`A-13-step4/step6-game-state.json`、`A-13-step6-processes.json`、`Z-01-stop.txt`，与 `run.md` 所述一致。
- 证据偏弱、但不影响结论的地方：B-03 没有单独证据文件（B-04 的结果间接证实有效版本已是 1.0.2）；A-13 回退瞬间的指针未采到（以运行进程路径与目录清理为证）；构建与测试输出尚未按 EV-001 落盘到 `verification/`（N-7）。

## 6. 阻塞问题

### B-1 启动器配置的安装包地址：网关与发布工具接受、启动器拒绝，一次误操作即可让全部玩家无法开始游戏且无法撤回

- **证据**：
  - 网关：`Launcher/Dfo.Launcher.Gateway/Releases/LauncherReleaseService.cs` 的 `PreviewAsync` 只调用 `ManifestRules.ValidateLauncher`，后者对 `url` 只做 `IsHttpUrl`（`ManifestRules.cs` 第 69、92–94 行：任意 http/https 绝对地址，不查主机、查询串、用户信息）。
  - 发布工具：`Launcher/Dfo.ReleaseTool/ReleaseOutput.cs` 的 `ParseBaseUrl` 接受任意 http/https；`LauncherPublisher.cs` 第 75 行直接拼出 `url`。
  - 启动器：`Launcher/Dfo.Launcher.Updates/SelfUpdate/LauncherSelfUpdater.cs` 第 426–443 行 `Verify` 要求 `ContentManifestRules.IsAllowedObjectBase(manifest.Url)`（https，或回环地址的 http，且不带查询串、用户信息），不满足即 `InvalidManifest`。该方法的注释写"按网关同样的规则校验内容"，与网关实际规则不符。
  - 界面：`LauncherShell.SelfUpdateAllowsStart` 只在 `UpToDate`/`NotApplicable` 时为真，`InvalidManifest` 不能开始游戏，重试也只会得到同样结果。
  - 测试：网关测试只对内容版本的 `objectBase` 断言了非本机 http 被拒（`AdminVersionApiTests.cs` 第 225 行），发布工具只对内容的 `--object-base` 做了同样断言（`ContentPublisherTests.cs` 第 174 行）；启动器配置的 `url` 两端都没有对应测试。
- **后果**：运营用 `--url-base http://cdn.example.com`（非本机 http，或带查询串的地址）发布启动器版本，网关预检四项全部显示 ✓ 并使它成为有效版本；所有启动器检查自更新得到 `InvalidManifest`，全部玩家不能开始游戏。版本记录只增不删，只能再发布一个更高版本来恢复。设计稿 14.2 写的"两端规则必须一致，否则网关会接受一份启动器拒绝的版本，所有玩家都无法更新"正是这种情况，而同一行与"本地测试环境使用 HTTP"一行给读者的印象是安装包地址也受共享规则约束——对网关与发布工具而言并不成立。第 10 节要求 CDN 一律 HTTPS，所以这只会由误操作触发，但网关的预检存在的意义正是拦住这类误操作。
- **最小修正**：
  1. 网关 `ManifestRules.ValidateLauncher` 改用 `ContentManifestRules.IsAllowedObjectBase(manifest.Url)`（或在 Contracts 中提取一个两端共用的"启动器配置校验"，启动器 `Verify` 也调用它）。
  2. 发布工具 `launcher` 命令在写出任何产物前，用同一规则校验拼好的 `url`，不合格时报错退出。
  3. 补测试：网关对"非本机 http""带查询串"的启动器配置返回 400 `invalid_manifest` 且不下载安装包；发布工具对应的拒绝测试。
  4. 修正 `LauncherSelfUpdater.Verify` 的注释，使其与实际一致。
  不影响 e2e（本地环境全是回环地址），重跑网关与 Updates 测试即可。

## 7. 非阻塞建议

- **N-1 第 13 节"只有检查并修复才实际计算本地文件哈希"的字面偏离**：`ObjectDownloader.AreTargetsInPlaceAsync` 与 `ContentApplier.AllInPlaceAsync` 在每次正常更新时，对下载集合中大小与目标相同的本地文件计算 sha256；应用记录的"只来自记录的删除"也会哈希本地文件。范围只限于本来就要替换的文件，"默认信任本地、版本号相同不算差异"这一决定的结果没有改变，设计稿 14.3 也已记录。但约束要求偏离第 13 节须先问用户，建议在交付说明中向用户点明这一处，由用户确认即可。
- **N-2 mock 用的口令与票据已提交**：`Passw0rd-e2e`（`Document/LauncherV2-E2E.md` 4 处、`run.md` 2 处）是 e2e 流程要输入的 mock 账号口令；`A-02-fake-dnf-launch.json` 与 `run.md` 中有一张 mock 服务端签发的票据 `D3A4…410F`。两者都只在 mock 中有效，不是真实凭据，但与"不提交密码、票据"的字面要求有出入。建议把证据中的票据打码（保留"32 位大写十六进制"这一可核对的事实），口令在流程文档中注明只用于 mock；或由用户确认可以保留。
- **N-3 TASK-14 Result 的 Remaining 与 `run.md` 不一致**：前者仍列 E3"并行中的其他对象在重试时整份重新下载"，后者已撤销。建议删掉或标注撤销。
- **N-4 补记前序单元的残留风险**：把 TASK-01 的签名输入依赖 `JavaScriptEncoder` 一项写进设计稿 14.2（将来升级 .NET 或换语言实现签名方时会碰到）；TASK-05、TASK-06、TASK-12 的几项可在 `run.md` 已知问题或设计稿中留一行。
- **N-5 约定文档 401 的歧义**：第 2 节写"token 缺失或不匹配时服务端返回 401"（对全部接口），第 4 节又写"服务端返回 401 时只代表账号或密码错误"。服务端换 token 后、网关下次轮询前的一次登录转发，玩家会看到"账号或密码错误"。建议注明登录接口以 `code`（`invalid_credentials`）区分，或 token 错误改用别的状态码。
- **N-6 玩家可见的错误消息带规则说明**：A-11.2 中启动器显示"files[10] 的路径“../evil.txt”越界或不合法（必须是以 / 分隔的相对路径，不能含 \、:、非法文件名字符、空段、. 或 ..）。"。括号里的规则说明属于解释性文字，对玩家没有用处；该情形只在网关被绕过时出现，影响很小，可改为简短的"更新文件不合法"并把细节写入日志。
- **N-7 完成验证的证据落盘**：Spec EV-001 要求的 `verification/`（各测试项目运行结果）尚不存在。按 Plan，这在本评审之后的完成验证中产出，届时连同 B-1 修正后的构建与测试输出一起保存。

## 第 2 轮（复审 remediation 1）

```yaml
kind: rks-review
round: 2
target: 52e6f991ef70b0c9c3cc81663a87b7bb98cffeed（e60d760..52e6f99，1 个提交）
verdict: approved
```

### 范围与做法

- 读了 `reviews/remediation-1.md` 与 `git diff e60d760..HEAD` 的全部产品代码、测试与文档改动。复审第 1 轮的未解决问题（B-1），并检查 N-2 至 N-6 的修复是否带来新问题。N-1、N-7 按协调方说明由主代理处理，本轮不复审。
- 本评审亲自复现（HEAD `52e6f99`，工作区只有本文件的改动）：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx --no-build`：Dfo.Launcher.Tests 163、Dfo.Launcher.Gateway.Tests 328、Dfo.Launcher.Updates.Tests 688，全部通过，0 失败，0 跳过。与 remediation-1 的记录一致。
- 未运行 e2e 脚本，未结束任何进程。

### B-1：已解决

- **三处用的是同一条规则**：Contracts 新增 `ContentManifestRules.IsAllowedPackageUrl`，实现就是 `IsAllowedObjectBase`。
  - 网关 `ManifestRules.ValidateLauncher` 改为调用它，宽松的私有 `IsHttpUrl` 已删除。`PreviewAsync` 先做结构校验、后下载，所以被拒时不访问 CDN。
  - 发布工具：`ReleaseOutput.ParseBaseUrl` 改为由调用方传入共享规则。`LauncherPublisher` 先校验 `--url-base`，拼好的安装包地址在读私钥、写任何产物之前再校验一次。`ContentPublisher` 的 `--object-base` 也改用同一条规则，提前拒绝。
  - 启动器 `LauncherSelfUpdater.Verify` 改用 `IsAllowedPackageUrl`，原来"按网关同样的规则"那句注释已改为如实描述。
  - 三处的规则只由一个函数决定，以后改规则不会再分叉。
- **测试是否充分**：
  - 共享规则：`ContentManifestRulesTests.PackageUrlRule` 13 例，并断言与 `IsAllowedObjectBase` 结果相同。
  - 网关：`LauncherUrlRejectedBySharedRuleIsInvalidManifest` 6 例，覆盖非本机 http 两种、查询串、片段、用户信息、ftp。断言 `invalid_manifest`、CDN 请求为 0、没有有效版本。本机 http 被接受由已有测试覆盖。
  - 发布工具：拒绝 7 例（退出码 2、不写输出目录），本机 http 接受 3 例（含 `[::1]`）。
  - 启动器：拒绝新增 3 例且断言没有请求安装包，接受 4 例。
  - remediation-1 记录了变异检查：把规则放宽后，Updates 测试 12 个失败、Gateway 测试 4 个失败。
  - 这正是第 1 轮指出的缺口，覆盖充分。
- **对 e2e 的影响**：`Tool/e2e` 只用回环地址，规则不变的部分照常通过，不需要重跑。
- **设计稿**：14.2 新增"安装包地址的校验位置"一行，14.6 补上 `--url-base`，与代码一致。

### N-2 至 N-6：没有引入阻塞问题

| 项 | 复审结论 |
|---|---|
| N-2 | `A-02-fake-dnf-launch.json` 与 `run.md` 中的票据已改为 `<ticket>`，并注明"提交前已打码"，保留了"32 位大写十六进制"这一可核对的事实。流程文档注明 `e2e01`/`Passw0rd-e2e` 只用于 mock。`tasks/TASK-13.md` 第 282 行仍有一张 mock 票据，协调方决定保留：它只在 mock 中有效，接受为残留，不阻塞 |
| N-3 | TASK-14 末尾追加了更正节，原文未改，与 `run.md` 一致 |
| N-4 | 设计稿 14.1、14.2、14.4 补了四项残留风险，内容与对应单元的记录一致 |
| N-5 | 约定文档把 401 拆成两种含义，第 4 节新增 `unauthorized`，第 6 节要求服务端区分。与 mock（401 `unauthorized`）、网关（原样转发）和启动器（`unauthorized` 不清空登录）的实际行为一致，并有 `ForwardingTests.TokenRejectedBeforeNextPollIsForwardedAsUnauthorized` 与 `LauncherShellTests.Token_rejection_from_the_server_is_not_treated_as_wrong_credentials` 固定 |
| N-6 | 版本文件被拒时，`ContentCheckResult.Message` 改为固定短句"更新文件无效。"（签名无效时为"更新文件的签名无效。"），逐条原因只留在 `Errors`。已确认界面层不读取 `Errors`（产品代码中 `.Errors` 的唯一使用是检查器给它赋值），测试断言 `Message` 不等于任何一条 `Errors`。设计稿 14.5 已记录。引入一处文档不一致，见 R2-1 |

### 非阻塞建议（第 2 轮）

- **R2-1 e2e 流程文档 A-11.2 的预期仍是旧文字**：`Document/LauncherV2-E2E.md` 第 551 行写的是"说明为‘files[10] 的路径“../evil.txt”越界或不合法……’"。N-6 修复后，当前构建在这一步只显示"更新文件无效。"，下次按流程重跑，A-11.2 会被误判为不通过。这不影响产品行为：新行为已由 `PathGuardTests.OutOfBoundsPathShowsShortMessageAndKeepsDetailInErrors` 与 `Content_errors_show_the_updater_message_with_retry` 覆盖。所以不阻塞，但建议交付前改成"说明为‘更新文件无效。’"，并在 `run.md` 的 A-11.2 备注一句：该截图早于 N-6 的修复。
- **R2-2 修复记录的元数据过时**：`reviews/remediation-1.md` 的 frontmatter 仍写"工作区改动，未提交"、正文写"未 commit"，实际已提交为 `52e6f99`。建议补一行提交号。
- **R2-3 发布工具 `--object-base` 的退出码变了**：非本机 http 的 `--object-base` 由退出码 1 变为 2（用法错误），更早拒绝且不读源目录。这是改进；`Tool/e2e` 只用回环地址，不受影响。如果有外部脚本依赖旧退出码需要知道，否则无需处理。

### 结论

第 1 轮唯一的阻塞问题 B-1 已解决，三处共用同一条规则，测试覆盖了网关、发布工具、启动器和规则本身。N-2 至 N-6 的修复没有引入阻塞问题。第 1 轮对 SC-1 至 SC-12、RQ/AC 的逐条结论不变：SC-5、RQ-014、RQ-021 原先附带的 B-1 保留意见撤销，RQ-061 由"基本满足"改为满足。本轮结论为 **approved**，只针对评审范围内的代码与文档；N-1（向用户说明）与 N-7（完成验证落盘）仍由主代理在后续阶段完成，评审通过不能代替完成验证。
