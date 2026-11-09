---
kind: rks-adversarial-challenges
target: ../spec.md
target_revision: 1（frontmatter 绑定 TaskContract revision 2，state ready；启动器仓 task/gate-api-and-standalone-launcher @32e6865，spec.md 尚未提交）
challenger: 独立挑战者 subagent（Opus 5.5），未参与 Spec 写作
---

# Spec 对抗挑战集：spec-003 共享启动库与单机启动器

## 范围与依据

- **目标**：`attempts/spec-003-standalone-launcher/spec.md` 第 1 版。
- **治理依据**：
  - 同目录 `TaskContract.md`（revision 2）及 `task-contract-review.md`（approved）；
  - 根 `TaskContract.md`（revision 4）、根 `multi-spec-map.md`。
- **对照的实际代码与资料**：
  - 联网版 `Launcher/Dfo.Launcher`：`App.xaml.cs`、`MainWindow.xaml.cs`、`Shell/LauncherShell.cs`、`Components/*.razor`、`Configuration/`、`Hosting/`、`Preferences/`、`Launching/GameLauncher.cs`、`Preview/PreviewServices.cs`；
  - `Dfo.Launcher.Contracts`（GameServer、Gateway 命名空间）、`Dfo.Launcher.Mocks/MockGameServer.cs`、`Dfo.Launcher.FakeGame`、`Tool/e2e`；
  - `Document/GameServer-Interface.md`，以及服务端 worktree 的 `Document/GateApi.md`（`e7a6e5a27`）；
  - 旧版单机：`git show main:Launcher/Dfo.Launcher/...`（配置、API 客户端、ViewModel、App、MainWindow、偏好、csproj）；
  - 工作区客户端目录 `E:\Project\DNF\DNFClient-OneKey` 等现有部署。
- **攻击方向**：token 与密码泄露路径、地址规则绕过、旧版功能对等、与联网版隔离、状态映射、AC 可判定性、抽库回归、范围蔓延与文案。

### 已检查、未形成挑战的方向

- **地址规则绕过**：用 `Uri` 加 `IPAddress.TryParse(uri.Host)`（新旧两版的现有写法）实测，下列输入都判定安全：`localhost.`、`127.0.0.1.`、全角 `ｌｏｃａｌｈｏｓｔ`、`xn--localhost` 被拒；`loopback` 被 `Uri` 改写成 `localhost`、`0x7f000001`/`127.1` 被规范为 `127.0.0.1`、`[::ffff:127.0.0.1]` 判为回环，实际连接都落在本机；`0.0.0.0`、`[::]` 被拒；`%2e%2e` 路径被规范为 `/`。地址判定本身没有发现可绕过的路径，真正的绕过在传输层，见 CH-1。
- **抽库回归**：`GameLauncherTests` 的辅助类型都是文件内 private，可以整体迁移；Shell 测试经联网版的项目引用间接拿到共享库的类型；发布工具 `LauncherPublisher` 按目录打包，新增的 DLL 会自动进包。没有发现会造成联网版回归的具体路径。
- **token 规则与服务端是否一致**：`GateApi.md` 的规则是“至少 32 个字符，只允许 0x21–0x7E”，与 RQ-004 一致。服务端文档示例里 Base64 生成的 token 带 `=`，按第一个 `=` 分割键值时值能完整保留。

---

## CH-1：http 回环规则挡不住代理，token 会以明文发给代理
- Risk: high-risk
- Failure and impact：
  - RQ-004 只允许 http 指向回环地址，目的是让明文 token 不出本机。但 RQ-005 没有规定代理行为。照搬旧版或联网版的写法（`HttpClientHandler`/`SocketsHttpHandler` 默认 `UseProxy=true`）时，只要环境里设了 `HTTP_PROXY`，发往 `127.0.0.1`、`localhost`、`[::1]` 的请求也会走代理。`Authorization: Bearer <token>` 和注册、登录时的明文密码，都会原样交给代理进程或远端代理主机。
  - 本机代理连不到回环服务时，还会表现为“无法连接”，这种故障很难排查。
  - 这是单机版的主力配置（`BaseUrl=http://127.0.0.1:...`）。AC-003 只测解析；AC-004 的测试环境没有代理，也就测不到这一点。实现、评审、实际运行都会照常通过，所以必须在 Spec 阶段写成要求。
- Evidence：
  - 实测（`scratchpad/uriprobe/proxy.cs`，设 `HTTP_PROXY=http://10.9.9.9:3128`）：`HttpClient.DefaultProxy.IsBypassed` 对 `http://127.0.0.1:18080/`、`http://localhost:18080/`、`http://[::1]:18080/` 都返回 `False`，`GetProxy` 都返回 `http://10.9.9.9:3128/`。
  - 旧版 `main:Launcher/Dfo.Launcher/Api/LauncherApiClient.cs` 的 `LauncherApiClientFactory` 只设了 `AllowAutoRedirect = false`，没有设 `UseProxy`。
  - spec.md RQ-005（第 62 行）只写了 Bearer、不跟随 3xx、10 秒超时。
- Minimum correction：
  - RQ-005 增加一条：gate 客户端不使用系统代理和环境变量代理（`UseProxy=false`），或至少在 http 回环时强制直连。
  - AC-004 增加一个断言：用于生产的 handler 不经代理。可以检查 handler 配置，也可以设一个代理环境变量后确认请求仍然直达 mock 服务端。

## CH-2：按 RQ-002 的方式部署到现有游戏目录，单机版启动不了
- Risk: high-risk
- Failure and impact：
  - RQ-002 和 RQ-011 只写了“`dotnet publish` 后把产物放进游戏目录”，没有规定发布形态（框架依赖还是自包含、是否单文件），也没有规定怎么处理目录里已有的旧版单机文件。
  - 服务端 `GateApi.md` 已明确告诉一键包用户“需改用单机启动器并配置 token”，所以真实的部署目标就是 `DNFClient-OneKey` 这类目录。那里放着旧版**自包含**的单机启动器：带 `hostfxr.dll`、`hostpolicy.dll`、`coreclr.dll`，以及 300 多个运行时文件。
  - 把框架依赖的新版 exe 放进这种目录后，apphost 会优先使用同目录的 `hostfxr.dll`，把这个目录当成 .NET 安装位置，结果直接报“You must install or update .NET”并退出（exit 150）。如果改成自包含发布，又会和旧版运行时文件互相覆盖。
  - BlazorWebView 版还会往 DNF 目录里散放几十个 DLL、`wwwroot/` 和 `runtimes/`。
  - AC-007 用的是全新的游戏目录，AC-008 只看文档 diff，两者在结构上都发现不了这个问题。用户第一次实际部署就会失败，而且错误提示和真正原因对不上。
- Evidence：
  - `E:\Project\DNF\DNFClient-OneKey\Dfo.Launcher.runtimeconfig.json` 的 `includedFrameworks` 是 NETCore.App 与 WindowsDesktop.App 10.0.10，目录中有 `hostfxr.dll`、`hostpolicy.dll`、`coreclr.dll`，共 304 个条目。
  - 实测（`scratchpad/fdprobe`）：一个框架依赖的 win-x64 控制台程序单独运行时 exit 0；同目录放入 OneKey 的 `hostfxr.dll` 后报 “No frameworks were found … .NET location: <app 目录>”，exit 150。
  - 服务端 `Document/GateApi.md` 第 26 行：“一键启动包与旧版启动器不再能登录，需改用单机启动器并配置 token”。
- Minimum correction：
  - RQ-002 写定发布形态，例如自包含单文件，或者框架依赖并放进独立子目录。
  - RQ-011 的部署说明写明：部署前要删除旧版单机的文件（`Dfo.Launcher.*` 以及它自带的运行时文件）。
  - AC-007 增加一步：在含旧版单机文件的目录（或 OneKey 目录的副本）里，按文档的命令部署并启动一次。

## CH-3：token 和密码的防泄露验收形同虚设，分发风险也没写进文档
- Risk: low-risk
- Failure and impact：
  - RQ-005 要求 token 不出现在“日志、异常消息、界面文字和诊断输出”中，但验收只覆盖了一部分：
    - AC-003 只检查配置错误消息；
    - AC-004 只检查“捕获的日志与异常”。单机版沿用 `NullLauncherEventLog`，又不新增日志落盘，“日志中没有 token”这条断言天然成立，无法区分实现对错。
  - 真正会把文字放进 DOM 的通道没有被验收：
    - `ServerMessage` 会进入顶栏的 `title` 属性和进度区；
    - 此外还有 `LaunchError`、`AccountError`。
  - 有一类常见写法容易漏 token：把配置写成 `record (Uri BaseUrl, string Token)`，它自动生成的 `ToString` 会打印出 token，测试断言失败时会输出整个 record。AC-007 的证据要提交进仓库，这些输出可能随之带入运行时生成的 token。
  - RQ-004 允许 https 指向任意主机，单机版因此可以分发给远端玩家。可是 RQ-011 只写了“等同凭据”，没有说明持有 token 的人可以绕过网关的维护开关和 PVF 校验，直连 register/login。
  - 这几点都不影响正确的实现能否写出来，所以列为低风险。
- Evidence：
  - spec.md RQ-005（第 62 行）、AC-003（第 87 行）、AC-004（第 88 行）。
  - 联网版 `Components/TopBar.razor` 第 11 行：`title="@Shell.ServerMessage"`。
  - TaskContract Assumptions：“不新增日志落盘”。
  - `GameServer-Interface.md` 第 4 节：网关只在 `ready` 时转发；`GateApi.md`“客户端 IP”一节。
- Minimum correction：
  - AC-004 或 AC-005 增加一项：各错误状态渲染出的 DOM 文本和属性中都不含 token。
  - RQ-005 要求承载 token 的类型不得在 `ToString`、调试输出中显示 token 值。
  - RQ-011 补一句分发后果：不要把含 token 的 `Launcher.ini` 分发给不可信的人，持有 token 即可绕过网关直连 register/login。

## CH-4：状态与错误映射对照 gate 约定仍有缺口，部分文案没有出处
- Risk: low-risk
- Failure and impact：
  - **register/login 的错误映射不全**。RQ-007 只列了 `invalid_credentials`、400、`unauthorized`、`too_many_requests`、`account_exists`、`service_unavailable`。gate 约定第 4 节另有以下情况，实现者会各自处理，AC-005 也区分不了：
    - 404 `not_found`：服务端重启后撤掉了 token；
    - 500 `internal_error`；
    - 3xx；
    - 登录时连接失败或超时；
    - 错误响应体不是 JSON。在 `ContractJson.Options` 要求构造参数必填的情况下，这种响应体会解析失败。
  - **AC 只覆盖了登录**。register 收到 `unauthorized`、`too_many_requests` 时是否也切到 token 错误，RQ-007 的小标题“服务端返回的错误”没说清是否同样适用于注册。
  - **顶栏文字会误导**。RQ-006 让“响应无效”（服务端确实返回了 3xx、5xx 或非法 200）和“不可达”都显示 `无法连接`，让 404 与 503 都显示 `服务器不可用`。只靠进度区提示来满足子 SC-3 的“各自显示不同”，例如把地址指向别的 HTTP 服务时，顶栏仍显示“无法连接”。
  - **进度区标题没有出处**。联网版进度区的标题来自内容更新状态，例如“游戏已是最新”。单机版没有内容更新，就绪、token 错误、未启用时进度区写什么标题，Spec 没有规定，实现者只能自己编文案，与“不编造、不放解释性文字”的约束冲突。“不可达”的提示也只写成“客户端的连接错误文字”，没有给出具体出处。
- Evidence：
  - `Document/GameServer-Interface.md` 第 4 节错误码表（404、409、500、503）。
  - 联网版 `Components/ActionBar.razor` 的 `Describe()`：Ready 时的标题来自 `content`。
  - spec.md RQ-006（第 63 行）、RQ-007（第 69 行）、AC-005（第 89 行）。
- Minimum correction：
  - RQ-007 补一条兜底：其余错误码和网络失败都显示服务端消息或客户端错误文字，不改变服务器状态，404 `not_found` 视同未启用；并写明这些规则对 register 同样适用。
  - RQ-006 为每个状态写定进度区的标题，或者写明沿用联网版的哪一句。
  - AC-005 增加注册收到 `unauthorized` 的用例。

## CH-5：部分 AC 区分不了正确与错误的实现，几条要求没有对应的 AC
- Risk: low-risk
- Failure and impact：
  - **AC-002 只测常量**。测试只断言互斥体前缀、WebView2 目录、偏好文件名这几个常量，而联网版的 WebView2 目录是在 `App.OnStartup` 里内联拼出来的。照抄 `App.xaml.cs` 时，`"DfoLauncher"` 字面量可能原样留着，这个测试照样通过。Spec 没有要求通过可测试的入口把这些值接到实际使用的位置。
  - **AC-006 检查范围比 RQ-009 窄**。AC-006 只检查资讯、更新日志、设置、更新四类元素，RQ-009 排除的齿轮菜单、打开游戏目录、暂停、修复、自更新横幅、维护提示、PVF 提示都不在检查范围内。照抄 `ActionBar.razor` 留下“⚙ / 打开游戏目录”也能通过。“不存在……元素”也没有给出判定用的选择器或文字。
  - **“取消勾选后清除”的时机没有定义**。联网版只在网络登录成功时写入 Empty，切换账号时只清密码。AC-005 无法区分“立即清除”和“下次登录成功才清除”这两种实现，而在后一种实现下，取消勾选后直接关闭窗口，明文密码会留在磁盘上。
  - **两条行为没有任何 AC 覆盖**：RQ-004 的“配置错误时不发起网络请求、重试会重新读取配置”，以及 RQ-006 的 60 秒自动刷新。
  - **预览模式**：根契约没有提到它，路由文件也把“是否保留预览”列为 Plan 层的取舍，Spec 却把它定为必需，AC-006 还依赖它。RQ-010 没有要求预览模式不读写真实的 `Launcher.ini` 和偏好文件。
- Evidence：
  - 联网版 `App.xaml.cs` 第 97–101 行：WebView2 目录内联拼接。
  - 联网版 `Components/ActionBar.razor` 的齿轮菜单（打开游戏目录等）。
  - 联网版 `Shell/LauncherShell.cs` 的 `StartGameAsync` 与 `SwitchAccountAsync` 对偏好文件的写法。
  - 单机版 `routing-decision.md` 的 SDD Readiness 一节。
  - spec.md AC-002、AC-005、AC-006（第 86、89、90 行）。
- Minimum correction：
  - AC-002 改为对实际使用这些值的组装点断言，例如把宿主的组装逻辑抽成可测的工厂。
  - AC-006 的检查清单与 RQ-009 的排除项逐项对应，并给出判定方式（选择器或文字）。
  - RQ-007 写定清除偏好文件的时机。
  - AC-003 或 AC-005 补上“配置错误时 0 次请求、重试会重读配置”。
  - RQ-010 补一句：预览模式不读写磁盘上的 ini 和偏好文件。
