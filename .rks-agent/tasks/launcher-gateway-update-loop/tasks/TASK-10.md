# TASK-10 — 启动器接入网关与更新子系统

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 启动器只与网关交互：读状态、显示提示、经网关登录与注册、按返回的服务器信息启动。
  - 界面接入公告、活动、更新日志。
  - 主按钮、进度区、暂停、限速、修复入口接入 TASK-08 的 `ContentUpdater`。
  - 自更新横幅与"立即重启"接入 TASK-09；新版本启动后完成确认。
  - 信任根在构建时注入。
  - 移除旧的占位实现，`--preview` 保留。
  - 覆盖 RQ-030、RQ-031、RQ-034 的界面部分、RQ-038 的界面部分、RQ-040 的构建注入、RQ-041，以及 AC-030。
  - 对应 Plan T-008。
- Owned boundary：
  - `Launcher/Dfo.Launcher/**`
  - `Launcher/Dfo.Launcher.Tests/**`
- Required checks：
  - 解决方案构建与全部测试通过。
  - `--preview` 各场景能启动，不抛异常。可以用之前的 CDP 方式取一张截图，也可以用 bUnit 渲染检查。
- Dependencies：TASK-07、TASK-08、TASK-09
- Result review：required。界面的禁用规则（维护、不可用、PVF、内容未更新、自更新未完成时不能开始游戏）一旦写错，玩家就能绕过更新或在维护中登录；这些都是用户逐条定下的文字与行为。

## Detailed Plan

### 依赖与构建

- `Dfo.Launcher.csproj` 引用 `Dfo.Launcher.Updates`（经由它间接引用 Contracts）。
- 新增 MSBuild 属性 `LauncherSigningPublicKey`，默认空。用 `<AssemblyMetadata Include="LauncherSigningPublicKey" Value="$(LauncherSigningPublicKey)" />` 写入程序集元数据。仓库里不写任何公钥值。
- 版本号使用 `<Version>`，默认 `1.0.0`，可以通过 `-p:Version=` 覆盖。界面显示和自更新比较都读 InformationalVersion，去掉 `+` 之后的部分。

### 游戏目录

`App` 解析 `--game-dir <目录>`；没有这个参数时沿用当前逻辑，即程序所在目录。`Launcher.ini`、`DNF.exe`、`.dnfupdate/` 都相对游戏目录。

注意：经引导器启动时，程序位于 `launcher/app-<v>/` 下，`Launcher.ini` 在游戏目录里，不在程序目录里。

### 网关接入

- 用 TASK-07 的 `IGatewayClient` 替换 `LauncherApiClient`，`Launcher.ini` 的 `BaseUrl` 指向网关。删除 v1 客户端及其测试；如有需要，把其中仍然适用的断言迁到 Updates 的测试里。
- `LauncherShell.CheckServerAsync` 根据 `GatewayStatus` 设置服务器状态。`ServerState` 需要能区分以下几种状态，胶囊文字与提示文字严格按下表，不加额外解释：

| 状态 | 胶囊 | 提示 |
|---|---|---|
| ready | 服务器正常 | — |
| maintenance | 维护中 | 服务器维护中 |
| unavailable:server | 服务器不可用 | 服务器暂不可用 |
| unavailable:pvf | 服务器不可用 | 服务器数据与客户端版本不一致，暂时无法登录 |
| 网关不可达 | 无法连接 | 沿用现有的重试提示 |

- 定期刷新：在原有触发点之外，每 60 秒自动刷新一次状态。
- 维护期间可以检查和下载内容更新（设计稿第 9 节）。
- 登录和注册经网关完成，网关返回的 503 错误码映射为上表对应的提示。
- 启动游戏时，按 `status.server.launch` 选择启动方式，目前只有 `a21`，遇到未知值就报错不启动；使用登录响应里的 channel 与票据。

### 内容与资讯

- `ILauncherContentFeed` 改为网关实现。资讯区只保留"公告"和"活动"两个标签，删掉"更新"标签和 `NewsKind.Update`、`NewsKind.Maintenance` 这类不再需要的类型。
- 轮播显示进行中且 `carousel` 为真的活动，最多 5 个。
- 更新日志页按 `changelog` 显示，游戏与启动器各自有标识。更新内容按纯文本原样显示，保留换行。
- 网关不可达时，资讯区和更新日志显示简短的失败提示，并提供重试。

### 更新

- 用 `ContentUpdater` 替换 `IUpdateService` 和 `NotConfiguredUpdateService`，删除旧的占位类型。
- 主按钮与进度区按设计稿第 9 节的状态表：

| 状态 | 主按钮 | 进度区 |
|---|---|---|
| 检查中 | 检查中…（禁用） | |
| 有更新 | 更新 | 显示需下载大小 |
| 下载中 | 暂停 | 版本、已下载/总量、速度、剩余时间 |
| 暂停 | 继续 | |
| 应用中 | 安装中…（禁用） | |
| 需要修复 | 检查并修复 | 固定的一行提示 |
| 就绪 | 开始游戏 | |

- 开始游戏同时要求：内容 `CanStartGame`、服务器 ready、已登录、自更新没有阻塞、游戏未在运行。
- 齿轮菜单和设置页的"检查并修复"调用 `RepairAsync`，扫描期间显示进度。
- 设置页的"下载限速"保存到现有的设置存储，并调用 `SetRateLimit` 立即生效。
- 错误显示 `ContentUpdater` 给出的中文消息。

### 自更新

- 启动时先检查自更新。状态为 `UpdateRequired` 时立即开始 `PrepareAsync`，期间顶部横幅显示下载进度；就绪后横幅显示"启动器 x.y.z 已就绪"和"立即重启"按钮。
- 只要 `BlocksLogin` 为真，就禁止登录、禁止开始游戏、不启动内容更新。这时横幅不允许关闭，原来的"关闭横幅"只对非强制情况有效，而现在已经没有非强制情况了。
- 点"立即重启"时调用 `RestartIntoBootstrapper`，然后关闭应用。
- 窗口显示并完成首次状态检查后，调用 `ConfirmStartup`。

### 异常兜底

`InstallState` 遇到 IO 异常时（文件被占用、`installed.json` 是目录等），`CheckAsync` 可能抛出。界面层要捕获并显示为可重试的错误，不能让启动器崩溃。

### 自更新接线要点（来自 TASK-09 的 Result 与评审）

- `LauncherSelfUpdater` 的构造要按 TASK-09 的实际签名来：运行版本取自所在的 `app-<v>` 目录，由可注入的 `AppDirectory` 给出；预览模式传入 `Options.Disabled = true`。
- **确认启动不依赖网关**：窗口显示、本地自检（游戏目录可读、`Launcher.ini` 能解析）通过后，就调用 `ConfirmStartup`。即使网关不可达也要确认，否则离线时好版本会被误判为失败并回退。
- **单实例**：带 `--from-update` 启动的实例，最多等待 10 秒，让旧实例退出后再获取单实例锁。不能因为锁被占用就直接退出，否则会白白计入一次 attempts。
- `ContentUpdater` 和 `LauncherSelfUpdater` 的 `Changed` 都是在锁内同步触发的，界面层一律异步投递到界面线程。
- `Failed` 状态也会阻止登录（TASK-09 的决定），界面上显示可重试。

### Preview

`--preview` 继续使用假数据，假服务要实现新的接口。原有场景 `ready`、`update`、`downloading`、`offline`、`banner` 保留；新增 `maintenance`、`pvf`、`repair` 三个场景。

### 测试

- `LauncherShell` 的单元测试：
  - 四种网关状态加上不可达，各自的胶囊、提示文字和开始按钮的可用性；
  - 503 错误码到提示文字的映射；
  - 内容更新未完成或自更新阻塞时不能开始游戏、不能登录；
  - 维护期间仍可执行内容更新；
  - 未知的 `launch` 值不启动游戏。
- bUnit 组件测试：资讯区只有两个标签；更新日志渲染出多行文本；暂停与继续按钮；"立即重启"横幅。
- 已有的 79 个测试中，随占位实现一起删除的要说明原因，其余全部通过。

## Result

- **Outcome**：done

- **Changed**（均在 Owned boundary 内；证据截图在任务目录 `evidence/launcher-ui/`）：
  - `Launcher/Dfo.Launcher/`：
    - `Dfo.Launcher.csproj`：引用 `Dfo.Launcher.Updates`；`<Version>1.0.0</Version>`；新增构建属性 `LauncherSigningPublicKey`（默认空），以 `<AssemblyMetadata Include="LauncherSigningPublicKey" .../>` 写入程序集。仓库里没有任何公钥值。
    - 删除：`Api/LauncherApiClient.cs`（v1 客户端）、`Updates/UpdateService.cs`（`IUpdateService`、`NotConfiguredUpdateService`、`UpdateSnapshot`、`ContentUpdateStatus/Kind`）；`EmptyLauncherContentFeed`、`NewsKind.Update/Maintenance`、旧的分节式 `ChangelogEntry/ChangelogSection`；`LauncherBannerDismissed`/`DismissLauncherBanner`。
    - 新增 `Gateway/GatewayConnection.cs`：`ILauncherGateway`（`IGatewayClient` + `Configure(Uri)`）及实现。内容更新、自更新、资讯区、登录注册共用这一个网关入口。
    - 新增 `Updates/ContentUpdates.cs`（`ContentStatus`、`IContentUpdates`，以及包装 `ContentUpdater` 的 `ContentUpdates`）和 `Updates/SelfUpdates.cs`（`ISelfUpdates`，以及包装 `LauncherSelfUpdater` 的 `SelfUpdates`）。
    - `Content/LauncherContentFeed.cs`：`NewsKind` 只剩公告和活动；新增 `ChangelogItem`（游戏或启动器 + 纯文本）；`GatewayContentFeed` 经网关读取，失败时返回 null。
    - 新增 `Hosting/LauncherArguments.cs`（解析 `--game-dir`、`--from-update`、`--preview`）和 `Hosting/SingleInstance.cs`（按游戏目录加单实例锁）。
    - `Shell/LauncherShell.cs` 重写，覆盖：
      - 网关状态与 503 映射；
      - 经网关登录，按 `launch` 启动游戏；
      - 内容更新、修复、暂停、继续、限速；
      - 自更新的检查、准备、重启、确认；
      - 每 60 秒自动刷新。
    - `Launching/GameLauncher.cs`：签名改为 `Launch(string launch, LoginResponse login)`；新增 `GameLaunchKinds.A21`，未知值报 `unsupported_launch`；路径与提示文字由"启动器目录"改为"游戏目录"。
    - `Settings/LauncherSettingsStore.cs`：`LauncherSettings` 增加 `DownloadRateLimit`，只认 0、10、5、2 MB/s，其余值按不限处理。设置与偏好两个 store 各增加 `FileName` 常量。
    - `Preview/PreviewServices.cs` 重写：
      - 假网关、假内容更新；
      - `banner` 场景用假自更新，其余场景用真实 `LauncherSelfUpdater`（`Disabled = true`）；
      - 场景为 `ready/update/downloading/offline/banner/maintenance/pvf/repair`。
    - `App.xaml.cs`：解析参数，加单实例锁，确定游戏目录，组装真实服务（`UpdateTrust.FromAssembly(typeof(App).Assembly)`，CDN 用不自动解压的 `HttpClient`）。
    - 组件：
      - `TopBar`：胶囊文字取自 shell；
      - `LauncherApp`：自更新横幅；
      - `ActionBar`：按状态表显示，接入暂停、继续、修复，以及错误与重试；
      - `NewsPanel`：两个标签，轮播只放勾选的活动，加载失败可重试；
      - `ChangelogView`：显示版本、标识和纯文本；
      - `SettingsView`：限速与修复变为可用；
      - `AccountCard`：自更新阻塞时禁用登录按钮；
      - 另有 `Format`、`_Imports.razor`。
    - `wwwroot/css/launcher.css`：只加了一条 `.detail .notes`，字号、行高、颜色沿用原 `.detail ul`，另加 `white-space: pre-wrap`。布局和其他样式未动。
  - `Launcher/Dfo.Launcher.Tests/`：
    - 删除 `Api/LauncherApiClientTests.cs`；改写 `Shell/ShellTestDoubles.cs`、`Shell/LauncherShellTests.cs`、`Components/LauncherAppTests.cs`、`Launching/GameLauncherTests.cs`。
    - 新增 `Gateway/GatewayConnectionTests.cs`、`Gateway/GatewayClientCarryoverTests.cs`、`Content/GatewayContentFeedTests.cs`、`Updates/ContentStatusTests.cs`、`Updates/TrustInjectionTests.cs`、`Settings/LauncherSettingsStoreTests.cs`、`Hosting/HostingTests.cs`、`Preview/PreviewScenarioTests.cs`。

- **Why**（实质性的本地选择）：
  - **界面层接口 `IContentUpdates`、`ISelfUpdates` 与 `ContentStatus`**：`VerifiedContentManifest` 只能由校验器产生，测试和预览的假服务构造不出 `ContentUpdatePlan`。因此界面只看 `ContentStatus`，由 `ContentStatus.From(ContentUpdaterSnapshot)` 映射，包含状态、版本、需下载的大小与文件数、下载与扫描进度、错误码、消息、能否重试。真实实现只是包装 `ContentUpdater` 和 `LauncherSelfUpdater`，语义不变。
  - **只用一个网关入口 `GatewayConnection`**：
    - 内容更新和自更新构造时拿的是同一个网关对象，所以 `Launcher.ini` 修好后点重试就能换到新地址，不必重建这两个服务。
    - 资讯区可能先于状态检查加载，此时它自己读一次 `Launcher.ini`；读不了就返回 `launcher_configuration_invalid` 失败，不抛异常。
    - 换地址后，旧客户端要到程序退出时才释放。
  - **启动顺序**：
    1. 读设置；
    2. 读 `Launcher.ini`，做本地自检（游戏目录可枚举）；
    3. 调用 `ConfirmStartup`，只调一次，不依赖网关；
    4. 检查自更新，结果为 `UpdateRequired` 时立即在后台 `PrepareAsync`；
    5. 同时检查服务器状态与内容；
    6. 开始 60 秒定时刷新。

    `Launcher.ini` 无效时不确认，修好后重试时再确认。
  - **开始游戏的条件**（同时满足）：
    - 内容 `CanStartGame`，即只有 `UpToDate`；
    - 服务器 ready，且有 `server` 信息；
    - 已登录；
    - 自更新已检查过（不是 `Idle`、`Checking`），且 `BlocksLogin` 为假；
    - 游戏未在运行。

    以上按字面执行，所以 `NoRemoteVersion`（网关还没有有效游戏版本）和 `TrustNotConfigured`（没注入公钥的构建）也不能开始游戏，见 Remaining。
  - **"禁止登录"的范围**：
    - 自更新阻塞时，账号卡的"登录"按钮、注册、开始游戏、更新、继续、修复全部禁用。`SignIn`、`ShowRegister`、`UpdateContentAsync`、`RepairAsync` 都有守卫。此时主按钮也不再提示"请先在右侧登录"。
    - 内容未更新完时只禁止开始游戏（网关登录发生在开始游戏时）。账号卡仍可填写，与原型中"下载时也能登录"的设计一致。
  - **防止离线绕过强制更新**：
    - 自更新检查失败（网关错误）不阻塞。但之后每次定时刷新或重试，只要服务器可达就重新检查。
    - 内容检查没成功的（未检查、网关错误、没有有效版本、版本文件无效）同样重新检查。
    - 准备失败（`Failed`）只能由横幅上的"重试"重来。
  - **503 映射**：登录或注册返回 `maintenance`、`server_unavailable`、`pvf_mismatch` 时，提示文字取状态表，同时把服务器状态改成对应状态，胶囊随之变化。不显示网关返回的原文。
  - **未知 `launch` 值在登录前就报错**，不浪费一次票据。比较区分大小写，`A21` 也不认。`GameLauncher` 内部会再检查一次。
  - **事件投递**：两个更新器的 `Changed` 在各自锁内同步触发。shell 只记下快照，再用线程池投递自己的 `Changed`；组件照旧经 `InvokeAsync` 转到界面线程。
  - **设置与偏好文件改放游戏目录**（`Launcher.settings.json`、`Launcher.preferences.json`）：经引导器运行时，程序位于 `launcher/app-<v>/`。如果文件放在程序目录，每次更新都会丢失，旧目录清理时还会被删掉。开发运行（无 `--game-dir`）时位置与原来相同。
  - **单实例**：
    - 每个游戏目录一把 `Local\` 命名互斥体；
    - 普通启动时锁被占用，就把已有窗口带到前台，然后退出；
    - 带 `--from-update` 时最多等 10 秒，等不到也照常运行（此时不持有锁）；
    - 预览模式不加锁。
  - **任务表没给出、由我定的文字**（尽量短，不加解释）：
    - 横幅：
      - 下载中："正在下载启动器 x.y.z"，加已下载/总量；
      - 重启失败："启动器 x.y.z 已就绪，请手动重新打开启动器"；
      - 准备失败：显示 `LauncherSelfUpdater` 的消息，加"重试"。
    - 进度区：
      - 暂停："已暂停 x"；
      - 扫描："正在检查文件"，带文件数和按字节计的进度条；
      - 出错："更新失败"或"无法检查更新"，加 `ContentUpdater` 的消息和"重试"；
      - 需要修复：那一行固定提示就用 `ContentUpdater` 的消息。
    - 资讯区和更新日志加载失败："加载失败"，加"重试"。
    - 网关不可达时主按钮下的提示："无法连接服务器"。
    - 未知启动方式："不支持的启动方式"。
    - 重试按钮：按设计稿第 9 节，维护中和 PVF 不一致不放；服务器不可用和网关不可达放。
  - **版面上的小改动**：
    - 资讯列表最多显示 5 行（原为 4 行），依据设计稿第 8 节"只显示最新 5 条"。
    - 更新日志详情：标题改为版本号，副标题为标识加日期，正文按纯文本原样输出。原因是网关数据没有标题和分节。
    - 暂停时不显示进度条。设计稿写明"进度条只在检查更新 / 下载中 / 安装中显示"。
  - **更新日志只取第一页（50 条）**：原界面没有分页控件。
  - **删除的旧测试及原因**（旧的 79 个中）：
    - `LauncherApiClientTests` 共 11 个，因 v1 客户端已删除：
      - 迁走 5 个：经真实 Kestrel 不跟随 307/308、卡住的 200/503 响应体触发超时、响应体卡住时调用者取消后能恢复。Updates 测试里没有对应项，改写为针对 `GatewayClient` 的 `GatewayClientCarryoverTests`。
      - 删除 6 个：bootstrap 解析、注册只发凭据与字段错误、登录解析、错误体不回显、取消传播、超时与网络错误区分。这些已由 Updates 的 `GatewayClientTests` 覆盖，分别是 `ConsistentStatusIsReturned`、`LoginAndRegisterPostOnlyCredentialsLikeV1`、`ForwardedErrorKeepsCodeMessageAndFieldErrors`、`MalformedErrorBodyIsSafeRequestFailed`、`CallerCancellationPropagates`、`NetworkErrorAndTimeoutAreMappedLikeV1AndRetryable`。
    - `Bootstrap_problems_leave_the_server_unavailable_and_retryable`（3 例）：v1 的 apiVersion/status 判断已不存在，改由"网关四种状态加不可达"的理论测试覆盖。
    - `Update_states_take_over_the_primary_button`：占位的 `UpdateSnapshot` 已删除，改由 12 种内容状态的理论测试覆盖。
    - `Ready_launcher_update_shows_a_dismissable_banner`：横幅不再能关闭，改由"下载进度 → 立即重启，且不可关闭"的测试覆盖。
    - `Changelog_entries_render_sections_and_switch_versions`：分节模型已删除，改由多行纯文本与标识的测试覆盖。
    - 其余旧测试保留，改用新接口（登录、注册、启动后行为、记住密码、重复点击等），全部通过。

- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：
    - 数量：Dfo.Launcher.Tests 154（原 79），Gateway.Tests 321，Updates.Tests 605。
    - 最后连续两次全部通过。
    - 此前多轮中，Updates.Tests 的 `ObjectDownloaderTests.InterruptionsWithProgressDoNotCountAsFailures` 失败过一次，见 Remaining。
    - Dfo.Launcher.Tests 修正 bUnit 交互后连跑 8 轮全部通过。修正的问题：更新器事件经线程池投递，界面随时可能重新渲染，所以把"查找元素"和"触发事件"放进同一次 `InvokeAsync`。修正前 5 轮中出现过一次 `UnknownEventHandlerIdException`。
  - 测试覆盖（对应任务文件"测试"一节）：
    - 网关四种状态加不可达，共 5 例：检查胶囊、提示、开始按钮能否点、能否注册、是否发起登录。
    - 503 到提示文字的映射：登录 3 例、注册 3 例；同时检查服务器状态被更新、账号保持登录。
    - 内容未完成时不能开始游戏、不能登录：
      - 12 种内容状态，检查主按钮，以及不调用网关登录；
      - 读 `installed.json` 抛 IO 异常时，显示为可重试的错误，重试后恢复。
    - 自更新阻塞：
      - 检查到新版本后立即准备；禁止登录、注册、开始游戏、更新、修复；就绪后仍阻塞；
      - `Failed` 同样阻塞，横幅"重试"会再次准备；
      - 立即重启成功时关闭窗口，失败时提示手动重新打开。
    - 维护期间仍可更新与修复，开始按钮禁用并提示"服务器维护中"。
    - 未知 `launch`：
      - `a22`、`A21` 既不登录也不启动；
      - `GameLauncher` 对 `""`、`A21`、`a22` 一律拒绝，且不碰文件。
    - 确认启动：网关不可达也确认，且只确认一次；游戏目录读不了时不确认。
    - 刷新：
      - 60 秒定时刷新时胶囊不会闪成"正在连接"；
      - 离线时自更新检查失败，恢复后刷新会补查，并进入强制更新。
    - 限速：启动时应用；修改即时生效，并与"游戏启动后"设置一起保存；非法值忽略。
    - bUnit：
      - 资讯区只有两个标签；轮播只放勾选的活动；加载失败可重试。
      - 更新日志：多行文本原样显示（含 `<b>` 也不被解析）；游戏与启动器各有标识；空列表与加载失败重试。
      - 更新 → 暂停 → 继续；下载进度；需要修复；扫描进度；错误与重试；齿轮菜单的修复入口。
      - 横幅：下载进度 → 立即重启，没有关闭按钮。
    - 单实例：
      - 普通启动遇锁立即放弃；
      - 带 `--from-update` 时等旧实例释放后持有锁；
      - 旧实例一直不释放时照常运行；
      - 另有参数解析的测试。
    - 信任根：启动器程序集带有 `LauncherSigningPublicKey` 元数据，值为空即视为未配置。用 `dotnet msbuild -getItem:AssemblyMetadata` 实测：传 `-p:LauncherSigningPublicKey=TESTKEY` 时值为 `TESTKEY`，不传时为空。
  - `--preview` 验证：
    - bUnit：`PreviewScenarioTests` 对 8 个场景各渲染一次真实界面，断言胶囊、进度区标题、主按钮文字、横幅、资讯区（离线时为"加载失败"），全部通过。
    - 真实窗口：
      - 方法：运行 Debug 版 `Dfo.Launcher.exe --preview=<场景>`，用 `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333` 加 CDP 截图。
      - 结果：8 个场景都启动成功，`#blazor-error-ui` 均未出现，进程用后已结束。
      - 另有点击操作后的截图：ready 的更新日志页与设置页，update 的下载中与已暂停，repair 的扫描中，offline 的更新日志加载失败页。
      - 截图共 14 张，存于 `evidence/launcher-ui/`。
    - 真实模式冒烟（不入证据）：
      - 准备：临时游戏目录（路径含空格），`Launcher.ini` 指向不可达地址，带 `--game-dir` 启动。
      - 结果：胶囊为"无法连接"；进度区为"无法检查更新 / 没有配置签名信任根，不能更新。"；资讯区为"加载失败"；无异常。

- **Remaining**：
  - **需要用户裁定**：按"内容 CanStartGame"的字面要求，以下两种情况都不能开始游戏：
    - 网关还没有有效游戏版本（`NoRemoteVersion`）：运营必须先发布一个游戏版本，玩家才能进游戏。
    - 构建没有注入公钥（`TrustNotConfigured`）：不带公钥的开发构建连本地联调都进不了游戏。预览模式不受影响。

    如需放行其中之一，要改 `LauncherShell.ComputePrimary`。
  - 仓库根 `README.md` 的"界面结构"一节仍写着占位实现和旧的预览场景列表。不在本单元边界内，留给文档单元更新。
  - 设计稿需补记：
    - 设置与偏好文件放在游戏目录；
    - 单实例按游戏目录区分，`--from-update` 最多等 10 秒；
    - 确认启动发生在联网之前；
    - 上面 Why 中列出的、由我定的文字。
  - `Dfo.Launcher.Updates.Tests` 中的 `ObjectDownloaderTests.InterruptionsWithProgressDoNotCountAsFailures` 在整个解决方案并行跑测时偶发失败，约 1/15：最后一次请求的 Range 为 `bytes=65536-`，而不是期望的 `bytes=98304-`。单独连跑 8 次全部通过。这是 TASK-08 测试的时序问题，不在本单元边界内，未改。
  - 更新日志只显示第一页 50 条，没有分页。
  - "导出诊断日志"仍未启用，不在本单元范围。
  - 单实例激活已有窗口时按进程名查找。同一台机器上多个游戏目录各开一个启动器时，可能激活到另一个目录的窗口。
  - 经网关登录、引导器重启、真实 CDN 的端到端验证在 TASK-11。

### 第 2 轮（快速评审 changes_required 后返工）

- **改了什么**：
  - **B1：内容或自更新为 UpToDate 后不再重查**
    - `StartGameAsync` 在走网关登录之前，依次重查自更新（`CheckAsync`）和内容（`CheckAsync`）。只有自更新仍是 `UpToDate`/`NotApplicable`、内容仍是 `UpToDate` 时才继续登录。否则不登录、不报错，界面直接切到对应状态：查到新启动器时照常开始准备，出现强制更新横幅；查到新内容时主按钮变成"更新"。
    - 如果定时刷新的检查正在进行，开始游戏会等它结束，以它的结果为准，最多等 30 秒。
    - 登录成功后、调用 `Launch` 之前，再判断一次自更新和内容。登录期间若有刷新查到新版本，就不启动游戏。
    - `RefreshAsync`（每 60 秒定时刷新和手动重试共用）：
      - 自更新为 `Idle`、`UpToDate`、`GatewayError`、`InvalidManifest`、`TrustNotConfigured` 时都重查。
      - 内容检查没成功过的照旧重查。
      - 服务器从非 ready 变成 ready 时（例如维护结束），已是 `UpToDate` 的内容也重查一次。
      - 服务器一直是 ready 时，不重查已是最新的内容。
  - **B2：自更新检查失败时也禁止开始游戏**
    - 开始游戏要求自更新状态为 `UpToDate` 或 `NotApplicable`（新增 `SelfUpdateAllowsStart`）。
    - `GatewayError`、`InvalidManifest`、`TrustNotConfigured`（新增 `SelfUpdateCheckFailed`）时开始按钮禁用。进度区显示"无法检查启动器更新"、`LauncherSelfUpdater` 的消息，以及"重试"；"重试"会重新读配置并重查。
    - 进度区的优先级：网关不可达或配置错误时只显示服务器问题，不再叠加这条提示。
  - **一并处理的 4 项**：
    1. 进度区显示服务器状态时（正在连接、配置错误、不可达、维护、不可用、PVF 不一致），主按钮下方不再显示提示（`Progress.ShowsServer`），同一句话只出现一次。shell 的 `Primary.Hint` 保持不变，仍用于进度区显示别的内容时。
    2. 删掉了以下解释性文字：
       - `ActionBar` 的"游戏退出后可再次启动"和"请勿关闭启动器"；
       - `SettingsView` 的"逐个计算文件校验值，只重新下载损坏或缺失的文件。"和"最小化或保持打开时，游戏退出后可以直接再次启动。"；
       - 齿轮菜单"导出诊断日志"的悬停说明"诊断日志尚未接入"（"未启用"标记保留）。
    3. 删除 `JsonLauncherSettingsStore.DefaultPath` 和 `JsonLauncherPreferencesStore.DefaultPath`，同时删掉只测试它的 `LauncherPreferencesStoreTests.Default_preferences_path_is_next_to_the_launcher`。
    4. 重新截图，覆盖 `preview-maintenance.png`、`preview-pvf.png`、`preview-update-downloading.png`。其余截图未动。
  - 改动文件：
    - `Launcher/Dfo.Launcher/Shell/LauncherShell.cs`
    - `Launcher/Dfo.Launcher/Components/ActionBar.razor`
    - `Launcher/Dfo.Launcher/Components/SettingsView.razor`
    - `Launcher/Dfo.Launcher/Settings/LauncherSettingsStore.cs`
    - `Launcher/Dfo.Launcher/Preferences/LauncherPreferencesStore.cs`
    - `Launcher/Dfo.Launcher.Tests/Shell/LauncherShellTests.cs`
    - `Launcher/Dfo.Launcher.Tests/Components/LauncherAppTests.cs`
    - `Launcher/Dfo.Launcher.Tests/Preferences/LauncherPreferencesStoreTests.cs`
  - 代价：
    - 每次开始游戏多两次网关请求，外加一次本地 `Script.pvf` 哈希。
    - 定时刷新每次多一次启动器配置请求。
    - 定时刷新查自更新的那一瞬间，自更新处于 `Checking`，开始按钮短暂禁用。

- **怎么检查的**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx` 跑了 3 次。Dfo.Launcher.Tests 162（上轮 154：新增 9 个，删除 1 个）、Gateway.Tests 321，3 次都全过。Updates.Tests 605，第 2、3 次全过，第 1 次是已知的 `ObjectDownloaderTests.InterruptionsWithProgressDoNotCountAsFailures` 偶发失败（TASK-08 的测试时序问题，已转 TASK-12，本单元没有改动 Updates）。
  - 新增测试：
    - 开始游戏前重查内容：初始为 UpToDate，假内容服务改为返回新版本。断言不发起登录、不启动游戏、主按钮变成"更新"。
    - 开始游戏前重查自更新：初始为 UpToDate，假自更新改为返回新版本。断言不登录、不启动游戏，自更新进入就绪并阻塞，内容不再重查。
    - 登录进行中收到新的启动器版本：断言登录返回后不调用 `Launch`。
    - 定时刷新：已是最新的自更新被重查，新版本被强制更新。
    - 服务器从维护变成 ready 时重查已是最新的内容，查到新版本后显示"更新"；服务器一直 ready 时不重查。
    - 自更新为 `GatewayError`、`InvalidManifest`、`TrustNotConfigured`，内容 UpToDate、服务器 ready、已登录：开始按钮禁用且不登录；重试成功后可以开始。
    - bUnit：自更新检查失败时显示"无法检查启动器更新"与"重试"，重试后恢复；维护、不可用、PVF 三种状态下，主按钮下方的提示为空。
  - 变异检查（临时去掉登录前重查和启动前判断，之后已还原）：3 个新的开始游戏测试失败，说明测试确实拦得住。
  - 新截图中，维护、PVF 不一致两种状态下提示只出现在进度区；`#blazor-error-ui` 未出现，进程用后已结束。

- **Remaining（本轮新增与更新）**：
  - 第 1 轮 Remaining 中"需要用户裁定"一条仍然有效：`NoRemoteVersion` 和 `TrustNotConfigured` 时不能开始游戏。另外，本轮按主代理决定，自更新为 `TrustNotConfigured` 时同样不能开始游戏。因此不带公钥的构建（除预览外）一律不能开始游戏。
  - Updates.Tests 的偶发失败交给 TASK-12。

### 快速评审

- **第 1 轮**：changes_required。
  - B1：内容和自更新一旦进入 UpToDate 就不再重查，两条强制规则都能被绕过。
  - B2：自更新检查失败时仍放行开始游戏。主代理决定改为只有 `UpToDate` 或 `NotApplicable` 才放行。
  - 另有 5 条非阻塞建议。
- **第 2 轮**：approved。B1、B2 已修好；删除文字没有引入新问题。
- **留存的残留风险**：
  - `busy` 与 `Checking` 之间存在微秒级的竞态窗口，登录后的二次判断能兜住。
  - `WaitWhileAsync` 在测试时钟下不会超时。
  - 已有的界面小问题："游戏运行中"重复显示两次；维护期间有可更新内容时，进度区显示的是更新信息。
- **交用户裁定**：以下情况都不能开始游戏：
  - 网关没有有效游戏版本（`NoRemoteVersion`）；
  - 构建没有注入公钥（`TrustNotConfigured`，内容侧和自更新侧都算）。
