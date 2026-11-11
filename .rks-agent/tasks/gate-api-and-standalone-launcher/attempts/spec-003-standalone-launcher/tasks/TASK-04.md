# TASK-04 — 单机版界面、组装与预览

## Task Unit Contract

- Revision: 1
- **交付内容**：
  - 单机版的 `App.xaml(.cs)`，替换空壳；
  - `MainWindow.xaml(.cs)`；
  - Razor 组件；
  - `wwwroot`；
  - `Preview/`；
  - 组件测试。
- **覆盖范围**：Plan 的 TASK-04 行；Spec 的 RQ-002（运行形态）、RQ-003（App 只经 `StandaloneIdentity`）、RQ-009、RQ-010；AC-002 的 App 部分；AC-006。
- **Owned boundary**：
  - `Launcher/Dfo.Launcher.Standalone/` 下的 `App.*`、`MainWindow.*`、`Components/`、`wwwroot/`、`Preview/`、`_Imports.razor`、`Hosting/WindowProxy`（如需要）、csproj（如需加 wwwroot 等）；
  - `Launcher/Dfo.Launcher.Standalone.Tests/Components/`、`Tests/Preview/`。
  - 不改 Shell 和 Gate 的对外行为。确实需要小的扩展时，写进 Result。
- **Required checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx` 零警告；
  - `dotnet test DNF-JP-86-Launcher.slnx` 全部通过；
  - `dotnet publish Launcher/Dfo.Launcher.Standalone -c Release -r win-x64 --self-contained true -o <临时目录>` 成功；产物中有 `DfoLauncherLocal.exe`、`wwwroot/`、`Launcher.ini.example`，没有 `Dfo.Launcher.Updates.dll` 和 `Dfo.Launcher.dll`。
- **Dependencies**：TASK-03（已提交）。
- **Result review**：required。原因有两点：
  - 这里是展示层与组装根。RQ-009 的排除清单是否完整，只能靠评审和 DOM 测试双重把关。
  - `App` 若没有通过 `StandaloneIdentity` 组装，就会和联网版发生冲突，测试未必能发现。

## Detailed Plan

工作目录 `E:\Project\DNF\DNF-JP-86-Launcher`。参照联网版 `Launcher/Dfo.Launcher/` 下的 `App.xaml(.cs)`、`MainWindow.xaml(.cs)`、`Components/*.razor`、`ShellComponent.cs`、`_Imports.razor`、`wwwroot/`、`Preview/PreviewServices.cs`，以及 `Dfo.Launcher.Tests` 中的组件测试与预览测试。只做复制裁剪，不加引用。

1. **App**
   - 复制联网版 `App.xaml.cs` 的启动流程后裁剪，顺序如下：
     1. WebView2 运行时检查；
     2. 解析 `StandaloneArguments`；
     3. 非预览时用 `StandaloneIdentity.MutexName(gameDirectory)` 取单实例锁，拿不到就激活已有窗口并退出；
     4. 依赖注入 `AddWpfBlazorWebView`（DEBUG 下开 DevTools）；
     5. 组装 `StandaloneShell`：配置来源用 `StandaloneConfigurationSource.Read`，偏好存储用 `LauncherPreferencesStore.ForGameDirectory`，再加上 `GateConnection`、共享库的 `GameLauncher(gameDirectory, TimeProvider.System, new SystemGameProcessStarter(), NullLauncherEventLog.Instance)`、`WindowProxy`；
     6. WebView2 数据目录用 `StandaloneIdentity.WebView2DataDirectory(Environment.GetFolderPath(LocalApplicationData))`。
   - `gameDirectory` 为 `AppContext.BaseDirectory`。
   - `App` 中不得出现 `DfoLauncherLocal`、`WebView2`、`preferences` 等字面量拼接（AC-002 的代码检查）。
2. **MainWindow**：复制联网版，删除 `OpenFolder`，Title 为 `DNF Launcher`。缩放、圆角、WebView2 设置、`BlazorWebViewInitializing` 都保持不变。
3. **组件**
   - `LauncherApp.razor`：只包含 TopBar、AccountCard（含 Messages）和底部 ActionBar，没有横幅、资讯、更新日志、设置视图。css `.home` 的布局要调整，让账号区不会因为资讯被移除而错位。
   - `TopBar.razor`：logo、服务器状态胶囊（按新的 `ServerState` 映射 `data-s`：Ready 为 ok，Checking 为 check，TokenRejected、ConfigError、InvalidResponse 为 bad，GateDisabled、NotReady、Unreachable 为 warn）、最小化、关闭，没有导航。
   - `AccountCard.razor`、`Messages.razor`：复制后接到 `StandaloneShell`。
   - `ActionBar.razor`：
     - 左侧进度区依次判断：启动错误 → 启动中/运行中 → 服务器状态（非 Ready 时标题为胶囊文字，详情为提示，带"重试"；Ready 时不显示重试）。
     - 右侧只有"开始游戏"主按钮。
     - 没有齿轮菜单，没有进度条及其相关逻辑。
   - `ShellComponent.cs`：去掉 `LauncherView` 中 Changelog 和 Settings 两项；如果只剩一个视图，可以删除这个枚举。
   - `_Imports.razor`：只引入单机版自己的命名空间。
4. **wwwroot**：复制 `index.html`、`images/launcher-hero.png`、`css/launcher.css`。css 删除不再使用的选择器（`.banner`、`.news`、`.carousel`、`.slide`、`.dots`、`.feed`、`.tabs`、`.k.*`、`.menu*`、`.gear`、`.track`、`.fill`、`.indet`、`.sheet`、`.log`、`.vers`、`.chip`）；删除前先在组件中检索，确认确实没用到。
5. **Preview/**：
   - `StandalonePreview.Create(string scenario)` 返回一个由内存实现组装的 `StandaloneShell`：内存配置来源、按场景返回结果的假 `IGateConnection`/`IGateClient`、内存偏好存储、不启动进程的假 `IGameLauncher`、空窗口。
   - 工厂方法不接收游戏目录参数。
   - 场景 `ready`、`token`、`offline`、`config` 分别对应：Ready 并已登录、TokenRejected、Unreachable、ConfigError。未知场景报错，`App` 显示错误后退出。
   - 预览不取锁。
6. **测试**
   - **bunit 组件测试**：对四个预览场景各渲染一次 `LauncherApp`。断言 RQ-009"不包含"清单中的每一项都不存在：资讯、轮播、更新日志、设置入口、更新、下载、暂停、修复按钮、自更新横幅、齿轮菜单、打开游戏目录、维护与 PVF 文案。
   - 断言胶囊文字与提示和 Spec RQ-006 一致；ready 场景下"开始游戏"可用，token 场景下不可用。
   - **预览不读写真实文件**：建一个临时游戏目录，放入 `Launcher.ini` 与偏好文件，记下它们的内容和时间戳；运行预览工厂的四个场景并渲染；之后断言目录内容未变，没有新增文件。
   - **AC-002 的代码检查**：用测试读取 `App.xaml.cs` 源文件（路径相对仓库），断言其中没有 `"DfoLauncherLocal"`、`"WebView2"`、`"preferences"` 字面量，并且调用了 `StandaloneIdentity`。
7. **发布检查**：执行 Required checks 中的 publish 命令，在 Result 里列出产物的关键文件；临时目录用完即删。

8. **TASK-03 快审 N-3 与 Result 交接**
   - 已登录的账号卡也要显示 `AccountError`。服务器拒绝的提示和账号错误都会出现在这里。
   - 注册表单中，`CanRegister` 为 false 时，"注册"按钮显示为禁用，"返回登录"始终可以点。补一个组件用例：服务器拒绝注册后，"返回登录"可以点，注册按钮处于禁用状态。
   - 进度区用 `ServerLabel`、`ServerMessage` 加"重试"展示服务器状态；有 `LaunchError` 时优先显示启动错误。

## Result

- **Outcome**：done（第 1 轮执行，基线 `f79c331`，未提交）。
- **Changed**（全部在 Owned boundary 内；Shell、Gate、配置、偏好、Hosting 均未改动）：
  - `Launcher/Dfo.Launcher.Standalone/App.xaml.cs`：替换空壳。启动顺序如下：
    1. WebView2 运行时检查，MessageBox 文案照抄联网版；
    2. `StandaloneArguments.Parse`；
    3. 非预览时调用 `SingleInstance.Acquire(StandaloneIdentity.MutexName(gameDirectory))`，拿不到锁就 `ActivateOtherInstance` 后退出；
    4. `AddWpfBlazorWebView`，DEBUG 下开 DevTools；
    5. 组装 `StandaloneShell`：`StandaloneConfigurationSource.ForGameDirectory`、`GateConnection`、`JsonLauncherPreferencesStore.ForGameDirectory`、共享库的 `GameLauncher(gameDirectory, TimeProvider.System, new SystemGameProcessStarter(), NullLauncherEventLog.Instance)`、`WindowProxy`；
    6. WebView2 数据目录取 `StandaloneIdentity.WebView2DataDirectory(LocalApplicationData)`。
    - `gameDirectory` 为 `StandaloneArguments.GameDirectory`，即 `AppContext.BaseDirectory` 的完整路径。
    - 预览分支调用 `StandalonePreview.Create(scenario, window)`；未知场景显示异常消息后 `Shutdown(1)`。
    - `WindowProxy` 仍是 App 内的私有嵌套类（照联网版，去掉 `OpenFolder`），没有新建 `Hosting/WindowProxy`。
  - `MainWindow.xaml(.cs)`：复制联网版，只改命名空间与 `x:Class`，删除 `OpenFolder` 及相关 using。Title、尺寸、缩放、无边框、圆角、WebView2 设置、`BlazorWebViewInitializing` 都没动。
  - `_Imports.razor`：只引入 Components，以及 `Dfo.Launcher.Standalone.Components`、`Dfo.Launcher.Standalone.Shell`。
  - `Components/`：
    - `ShellComponent.cs`：注入 `StandaloneShell`。`LauncherView` 枚举整个删除，因为只剩首页。
    - `LauncherApp.razor`：只有 TopBar、`<section class="home">` 内的 AccountCard、ActionBar；`OnInitializedAsync` 调用 `Shell.InitializeAsync()`。
    - `TopBar.razor`：logo、spacer、状态胶囊、最小化、关闭，没有导航。
      - 胶囊的 `data-s`：Ready 为 ok，Checking 为 check，TokenRejected、ConfigError、InvalidResponse 为 bad，其余（GateDisabled、NotReady、Unreachable）为 warn。
      - 胶囊的 `title` 为 `ServerMessage`。
    - `AccountCard.razor`：复制联网版，改两处：
      - 已登录卡片加 `<Messages />`（第 8 步）；
      - 注册表单的"返回登录"去掉 `disabled`，始终可点；"注册"仍按 `CanRegister` 禁用。
    - `Messages.razor`：原样复制。
    - `ActionBar.razor`：
      - 左侧进度区依次判断：
        1. 启动错误：标题"启动失败"，详情为共享库的消息，红字；
        2. 启动中（"正在登录并启动游戏"）、运行中（"游戏运行中"）；
        3. 服务器状态：标题为 `ServerLabel`，详情为 `ServerMessage`，非 Ready 时带"重试"。
      - 右侧只有"开始游戏"主按钮。文字依次为"开始游戏"、"启动中…"、"游戏运行中"，`disabled = !CanStart`。
      - 按钮下方的提示只在 Ready 且未登录时显示，用联网版原文"请先在右侧登录"。
      - 没有齿轮菜单、进度条，也没有 meta、extra 行。
  - `wwwroot/`：
    - `index.html`、`images/launcher-hero.png` 原样复制。
    - `css/launcher.css` 删除了未使用的选择器：`.nav*`、`.banner*`、`.news`、`.carousel`、`.slide*`、`.dots*`、`.feed*`、`.tabs*`、`.k.*`、`.pl .meta`、`.track*`、`.fill`、`@keyframes indet`、`.sub .mono`、`.primary.alt`、`.gear*`、`.menu*`、`.sheet*`、`.log`、`.vers*`、`.chip*`、`.detail*`、`.set*`、`.form`、`.f*`、`.btn2*`、`.seg*`，以及只服务于这些选择器的 reduced-motion 媒体查询。
    - 删除前逐个在组件与 index.html 中检索过；剩下的 27 个类都有使用。
    - `.home` 的 `justify-content` 由 `space-between` 改为 `flex-end`，账号卡留在右下。
    - csproj 未改：Razor SDK 默认收入 wwwroot，publish 已确认。
  - `Preview/StandalonePreview.cs`：
    - `Scenarios` 为 `[ready, token, offline, config]`。
    - 签名为 `Create(string scenario, ILauncherWindow? window = null)`，不接收目录；未知场景抛 `ArgumentException`。
    - 配置：内存中的 ini 文本，经真实的 `StandaloneConfigurationParser` 解析。config 场景缺 Token，得到解析器自己的消息 `Launcher.ini 缺少 Token。`。
    - 假 `IGateConnection`：
      - status 按场景返回 Ok、TokenRejected 401、Unreachable（`NetworkError`）；
      - 注册、登录总是成功；
      - 带 500–600 ms 延迟，与联网版预览相同。
    - 内存偏好：ready 场景预置记住的账号 `player`，密码运行时随机生成。
    - `IGameLauncher` 不启动进程，直接报告成功。
    - `window` 为 null 时用空窗口。
    - token 运行时随机生成，只在内存中。
  - 测试 `Launcher/Dfo.Launcher.Standalone.Tests/`：
    - `Components/LauncherAppTests.cs`：20 个用例，复用 TASK-03 的 `ShellHarness`。
      - 首页显示登录卡，开始按钮禁用。
      - 本地登录后开始游戏：调用共享库并关窗。
      - 最小化、关闭按钮。
      - RQ-006 的八种非就绪状态：401、429、404、503、不可达、超时、响应无效、配置错误。逐一断言胶囊文字、`data-s`、`title`、进度区标题与提示、"重试"、已登录时开始按钮仍禁用，以及 DOM 中不含 token。
      - 重试。
      - 启动错误优先于服务器状态显示。
      - 开始游戏时遇到 token 错误：已登录卡片显示 `AccountError`。
      - `invalid_credentials` 退回登录表单。
      - 注册：两次密码不一致；注册成功。
      - `registration` 为 false 时隐藏注册入口。
      - N-3 用例：服务器拒绝注册后，"注册"禁用，"返回登录"可点并回到登录表单。
    - 同一文件中的 `Excluded.AssertNone`：RQ-009 排除清单的 DOM 检查。
      - 21 个联网版元素选择器都不存在，包括 `.news`、`.feed`、`.carousel`、`.slide`、`.tabs`、`.nav`、`.banner`、`.gear`、`.menu`、`.track`、`.fill`、`.sheet`、`.log`、`.vers`、`.set`、`.chip`、`[role=menu]` 等。
      - 渲染文本中不含以下词：公告、活动、更新、日志、设置、下载、暂停、继续、修复、重启、启动器、更多操作、⚙、诊断、目录、维护、PVF、数据与客户端版本不一致。
      - 以下界面都跑这项检查：首页、已登录、注册表单、八种服务器状态、四个预览场景。
    - `Components/AppCompositionTests.cs`：3 个用例，用于 AC-002 的代码检查。从仓库根定位 `Launcher/Dfo.Launcher.Standalone/App.xaml.cs`，断言：
      - 调用了 `SingleInstance.Acquire(StandaloneIdentity.MutexName(`、`StandaloneIdentity.WebView2DataDirectory(`，以及两个 `ForGameDirectory(gameDirectory)` 工厂；
      - 所有字符串字面量中没有 `"WebView2"`、`"DfoLauncherLocal"`，也不含 `DfoLauncher`、`preferences`、`Launcher.ini`、`Local\`；
      - 源码中没有 `Path.Combine`。
    - `Preview/PreviewScenarioTests.cs`：7 个用例。
      - 场景列表恰好是这四个。
      - 未知场景（空字符串、`update`、`READY`）抛异常。
      - 四个场景各渲染一次，断言胶囊、`data-s`、进度区、"重试"、开始按钮是否可用（ready 可用，其余不可用）、账号区（ready 为已记住的 `player`），并做排除检查。
      - 文件隔离用例见 Checks。
- **Why**（实质性的局部选择）：
  - **`StandalonePreview.Create` 多了一个可选参数 `window`**：
    - Task 写的签名是 `Create(string scenario)`，配空窗口。但预览窗口的最小化、关闭按钮需要真实窗口，否则预览打开后关不掉。
    - 所以加了 `ILauncherWindow? window = null`：测试不传，用空窗口；App 传 `WindowProxy`。
    - 仍然不接收游戏目录，不影响隔离。
  - **Checking 时进度区不带"重试"**：Task 写的是"非 Ready 时……带重试"。但 Checking 本身就是在检查，Shell 的刷新也有不重入保护；联网版在 Checking 时同样不给重试。所以只在 Checking 之外的六种非就绪状态带"重试"。
  - **提示的红字样式**：NotReady（`服务器暂不可用`）不标红，其余非就绪提示标红。这与联网版一致：联网版 Unavailable 不标红，ConfigError、Unreachable 标红。
  - **"返回登录"去掉 `disabled`**：按第 8 步"始终可以点"字面执行。注册请求进行中时点它，`Shell.ShowLogin` 会忽略。
  - **预览未知场景的报错文字**：`--preview=<场景>：ready, token, offline, config`。这是开发用预览的错误框，只由参数名和场景名拼成，没有新增说明文案。
  - **文件隔离的测法**：
    - 工厂在结构上就不接触文件。
    - 测试另外把两个文件以 `FileShare.None` 独占打开，并把进程的当前目录切到临时游戏目录，让任何相对路径的读写都落到这里。
    - 预览一旦去读，配置会报错，账号也不会是 `player`；一旦去写，会因文件被独占而失败。这样"没有读取"也能被观察到，不只靠时间戳。
    - 该用例放在 `DisableParallelization` 集合中。
- **Checks**：
  - **RED**：
    - 先把 `App.xaml.cs` 换回基线 `f79c331` 的空壳，运行 `dotnet test Launcher/Dfo.Launcher.Standalone.Tests/Dfo.Launcher.Standalone.Tests.csproj --filter "FullyQualifiedName~AppCompositionTests"`。
    - 退出码 1，"失败 3，通过 0"。三个用例失败的原因是找不到 `StandaloneIdentity` 或工厂调用，或者源码中没有任何字面量，说明行为确实缺失。
    - 之后还原为新版本，diff 确认无差异。
    - 组件与预览用例是在实现之后写的，不算 TDD；替代证据是下面的变异检查。
  - **GREEN**：
    - `dotnet test Launcher/Dfo.Launcher.Standalone.Tests/Dfo.Launcher.Standalone.Tests.csproj`："失败 0，通过 223，总计 223"，即 TASK-03 的 193 个加新增 30 个。
    - 中途修过一处：预览场景的断言原来只等胶囊，而进度区会晚一拍重绘，于是改为整组断言一起放进 `WaitForAssertion`。
  - **变异检查**：范围是 Components 与 Preview 中的 36 个用例。每次检查后都从备份还原，并确认还原后无差异。
    - ActionBar 加回齿轮按钮：失败 16；
    - LauncherApp 加回 `.news`：失败 16；
    - App 内联拼接 WebView2 目录：失败 2；
    - 预览改为按相对路径读真实的 `Launcher.ini`：失败 5；
    - 预览改用真实的偏好文件：失败 2；
    - 就绪时也显示"重试"：失败 4；
    - token 错误的胶囊改为 warn：失败 4；
    - 已登录卡片去掉 `<Messages />`：失败 1；
    - "返回登录"随 `CanRegister` 禁用：失败 1；
    - 启动错误不再优先显示：失败 1。
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 个警告，0 个错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：全部通过，共 1419 个。其中 Launching.Tests 13、Gateway.Tests 341、Launcher.Tests 150、**Standalone.Tests 223**、Updates.Tests 692。
  - `dotnet publish Launcher/Dfo.Launcher.Standalone -c Release -r win-x64 --self-contained true -o <scratchpad>/publish-task04`：成功，产物共 303 个文件。
    - 包含：
      - `DfoLauncherLocal.exe`、`DfoLauncherLocal.dll`；
      - `Dfo.Launcher.Contracts.dll`、`Dfo.Launcher.Launching.dll`、`Microsoft.Web.WebView2.Core.dll`；
      - `hostfxr.dll`（自包含发布）；
      - `Launcher.ini.example`，只有 `BaseUrl` 和注释掉的 Token 占位；
      - `wwwroot/index.html`、`wwwroot/css/launcher.css`、`wwwroot/images/launcher-hero.png`、`wwwroot/_framework/blazor.webview.js`。
    - 不包含：`Dfo.Launcher.dll`、`Dfo.Launcher.Updates.dll`、`Dfo.Launcher.Gateway.dll`、Mocks、`Launcher.ini`、偏好文件。
    - `DfoLauncherLocal.deps.json` 中的 `Dfo*` 条目只有 Contracts、Launching 和它自己。
    - 临时目录已删除。没有运行带窗口的单机版。
  - **编码与换行**：
    - 新文件全部为 LF、无 BOM：`git ls-files --eol -o` 显示 `w/lf`，png 为 `-text`。与同类已有文件一致。
    - 复制来的 razor、css、html 沿用源文件的 LF、无 BOM。
  - **引用**：csproj 未改，仍只引用 Contracts 与 `Dfo.Launcher.Launching`。
- **Remaining**（不阻断本单元）：
  - 本单元只做了 bunit 与 publish 检查。以下内容要等 TASK-05 实际运行时，用截图或 DOM 确认：
    - 界面的实际观感：`.home` 右对齐、各状态胶囊的颜色；
    - App 的实际启动、单实例激活、预览窗口的按钮。
  - `Excluded.Words` 中有"启动器"一词。将来界面如果确实需要用到这个词（例如错误文案），要同步调整这项检查。

## Result Review

### Independent Quick Review — 第 1 轮

```yaml
kind: rks-review
verdict: approved
```

- **评审对象**：TASK-04 第 1 轮执行结果；合同 Revision 1，无修订。改动为基线 `f79c331` 之上的未提交工作区：`App.xaml.cs` 有修改；`MainWindow.*`、`_Imports.razor`、`Components/`、`Preview/`、`wwwroot/`，以及测试目录 `Components/`、`Preview/` 为新增。未跟踪的 `TASK-05.md` 不在评审范围。
- **范围与依据**：reviewing-work 的 Task Unit 快审，加 Code 准则，只看本单元的局部结果。依据为 Spec RQ-002、RQ-003、RQ-006、RQ-009、RQ-010，AC-002、AC-006，Plan 的 TASK-04 行，以及 TASK-03 快审 N-3。对照对象是联网版 `Launcher/Dfo.Launcher/` 下的 App、MainWindow、Components、wwwroot、Preview。
- **评审者复核**：
  - `dotnet test Launcher/Dfo.Launcher.Standalone.Tests`：失败 0，通过 223。
  - `dotnet publish Launcher/Dfo.Launcher.Standalone -c Release -r win-x64 --self-contained true` 输出到 scratchpad：
    - 产物有 `DfoLauncherLocal.exe`、`Launcher.ini.example`，`wwwroot/` 下有 index、css、png 与 `_framework`；
    - 没有 `Dfo.Launcher.dll`、Updates、Gateway；
    - `deps.json` 中的 `Dfo*` 条目只有 Contracts、Launching 和它自己。
    - 临时目录已删除。
  - 未运行带窗口的单机版，也未改动代码。

#### 逐项核对

1. **组装根 App**：通过。
   - 锁名用 `StandaloneIdentity.MutexName(gameDirectory)`；WebView2 目录用 `StandaloneIdentity.WebView2DataDirectory(LocalApplicationData)`。
   - 偏好文件与配置文件分别由 `JsonLauncherPreferencesStore.ForGameDirectory`、`StandaloneConfigurationSource.ForGameDirectory` 提供，两者内部取 `StandaloneIdentity` 的文件名常量。App 里没有路径字面量，也没有 `Path.Combine`。
   - 配置只能经 `IStandaloneConfigurationSource.Read` 进入 Shell。
   - 预览分支不调用 `SingleInstance`，不创建 `GateConnection`，也不构造任何文件型存储。
   - WebView2 运行时检查与联网版逐字相同。
   - 没有 `--game-dir`、`--from-update`、Updates、`OpenFolder`。`ActivateOtherInstance` 按本进程名查找，即 `DfoLauncherLocal`，不会误激活联网版。
2. **界面范围**：通过。
   - 只保留顶栏（logo、胶囊、最小化、关闭）、账号卡含 Messages、进度区与"开始游戏"。
   - `Excluded.AssertNone` 用 21 个选择器和 18 个词覆盖 RQ-009"不包含"清单的每一项：资讯、更新日志、设置、更新、下载、暂停、修复、自更新横幅、齿轮菜单、打开游戏目录、维护、PVF。这项检查在首页、已登录、注册表单、8 种服务器状态和 4 个预览场景上都运行。
   - 文案逐条核对过：
     - 胶囊文字与提示来自 Shell 常量与 `ServerLabel`；
     - 以下文字是联网版原文：`请先在右侧登录`、`启动失败`、`正在登录并启动游戏`、`游戏运行中`、`重试`，以及 WebView2 提示。
     - 没有新增解释性文字。
   - 胶囊映射与 Plan 一致：TokenRejected、ConfigError、InvalidResponse 为 bad，其余非就绪状态为 warn，Checking 为 check。三种 bad 都需要用户改配置或服务端，warn 是可等待、可重试的状态，划分合理；css 中对应的四种 `data-s` 样式都在。
3. **N-3**：通过。
   - 已登录卡加入了 `<Messages />`，有用例覆盖：开始游戏时 token 被拒，账号卡显示 `AccountError`。
   - 注册被拒后，"注册"按钮因 `CanRegister=false` 禁用，"返回登录"可以点并回到登录表单，有用例覆盖。
4. **8 条偏离**：都没有违反 Spec。
   - **第 2 条（Checking 时不显示"重试"）**：RQ-006 要求"格式沿用联网版 ActionBar 中服务器状态的展示方式"，而联网版在 Checking 时就没有"重试"。Checking 本身也没有提示可显示。合理。
   - **第 5 条（预览报错文字）**：`--preview=<场景>：ready, token, offline, config` 只由参数名和场景名组成。它只在开发者传入未知预览场景时出现在错误框里，不在界面 DOM 中，不算 RQ-009 意义上的解释性文字。可以接受。
   - 其余几条：
     - `window` 可选参数：不接收目录，不影响隔离；
     - NotReady 不标红：与联网版的 Unavailable 一致；
     - 进度区与提示行：沿用联网版；
     - 文件隔离测法、csproj 未改：publish 已证实。
     - 都合理。
5. **测试有效性**：可信。
   - **变异证据**：每一项都能对应到具体断言。例如加回齿轮会触发选择器 `.gear` 与词"更多操作"/"⚙"；内联拼接会触发 `"WebView2"` 字面量与 `Path.Combine` 检查。RED 记录也可信。
   - **文件隔离用例**：
     - 用 `FileShare.None` 独占两个文件，同时把当前目录切到临时目录，并断言程序目录下没有这两个文件。这样读和写都能观察到，比只比较时间戳更强。
     - 切换当前目录的用例放在 `DisableParallelization` 集合中。xunit 2.9.3 会在并行集合全部结束后单独运行这类集合，并在 finally 中还原当前目录，不会影响其他测试。
   - **`AppCompositionTests`**：从测试输出目录向上查找 `DNF-JP-86-Launcher.slnx` 来定位源文件。前提是 bin 位于仓库内，本仓默认如此；找不到时会明确报错，不会误判通过。
6. **范围与格式**：通过。
   - 跟踪文件中只改了 `App.xaml.cs`。新文件都在 Owned boundary 内；Shell、Gate、Hosting、csproj 均未动。
   - css 删掉的选择器在组件与 index.html 中都没有使用；组件与 index.html 实际用到的 26 个类都有样式或不依赖样式。
   - 新文件为 LF、无 BOM，png 为 `-text`。
   - csproj 只引用 Contracts 与 Launching。

#### 非阻断发现

- **R-1（轻微）**：联网版的"返回登录"是 `disabled="@Shell.IsAccountBusy"`，本单元把它改成了始终可点。
  - 注册请求进行中（约 0.5 秒），按钮看起来可以点，但 `ShowLogin` 会忽略这次点击，形成一次无反应的点击。这正是 N-3 想避免的观感。
  - N-3 场景本身发生在请求结束后，那时 `IsAccountBusy` 已是 false，保留联网版原写法同样能满足要求。
  - 这样改是按 Plan 第 8 步"始终可以点"的字面执行，影响很小，不阻断。如果要还原联网版的写法，可以在后续顺手改。
- **R-2（信息）**：Checking 状态下进度区的标题为"正在连接服务器…"、不带"重试"，这一点没有专门的组件用例；各状态的用例只覆盖了就绪和非就绪的终态。不阻断。

本评审只覆盖 TASK-04 第 1 轮的局部结果，不代表整个变更已经通过，也不能代替完成验证。实际观感、单实例激活、预览窗口按钮，按 Remaining 的安排留给 TASK-05 实际运行时确认。

## Controller Disposition

- 快审 approved。
- R-1 由控制者修正：`AccountCard.razor` 中"返回登录"恢复为 `disabled="@Shell.IsAccountBusy"`，与联网版一致。只在请求进行中禁用，注册被拒后仍可点，N-3 依然满足。修正后 Standalone.Tests 223 个通过。
- R-2 接受。
- 实际观感、单实例激活、预览窗口按钮的验证交给 TASK-05。
