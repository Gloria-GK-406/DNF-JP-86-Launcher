# TASK-02 — 单机版骨架、配置、gate 客户端、标识与偏好存储

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 新建单机版项目 `Launcher/Dfo.Launcher.Standalone`。此时 `App` 是能构建的空壳，界面到 TASK-04 才做。
  - 新建测试项目 `Launcher/Dfo.Launcher.Standalone.Tests`，两者都加入 `slnx`。
  - 交付以下组件：`StandaloneIdentity`、`SingleInstance`、`StandaloneArguments`、`StandaloneConfiguration` 与解析器、`Launcher.ini.example`、`GateClient` 与 `GateClientFactory`、`GateConnection`、`LauncherPreferencesStore`。
  - `.gitignore` 增加偏好文件的忽略规则。
  - 对应 Plan 中的 TASK-02 行与 Approach，覆盖 Spec RQ-002～RQ-005、AC-002（标识部分）、AC-003、AC-004。
- Owned boundary：
  - 上述两个新项目；
  - `DNF-JP-86-Launcher.slnx`；
  - `.gitignore`。
  - 联网版与其他项目一律不改。
- Required checks：
  - `dotnet build DNF-JP-86-Launcher.slnx` 零警告。
  - `dotnet test DNF-JP-86-Launcher.slnx` 全部通过。
  - `git check-ignore -v Launcher/Dfo.Launcher.Standalone/bin/Launcher.local.preferences.json Launcher/Dfo.Launcher.Standalone/Launcher.ini x/Launcher.preferences.json` 三项都命中。
- Dependencies：TASK-01（已提交）。
- Result review：required。理由：
  - 配置与客户端是本 Spec 的安全核心：token 泄露、走代理、地址规则放宽都在这里。
  - TASK-03 和 TASK-04 都建立在这些接口之上。

## Detailed Plan

工作目录：`E:\Project\DNF\DNF-JP-86-Launcher`。参照文件只读复制，**不得引用**联网版、Updates、Gateway 三个项目：
- 联网版：`Launcher/Dfo.Launcher/` 下的 `Hosting/SingleInstance.cs`、`Configuration/*`、`Preferences/LauncherPreferencesStore.cs`、`Gateway/GatewayConnection.cs`、`App.xaml(.cs)`、`MainWindow.xaml(.cs)`；
- Updates：`Launcher/Dfo.Launcher.Updates/Gateway/GatewayClient.cs`；
- 网关：`Launcher/Dfo.Launcher.Gateway/Servers/GameServerClient.cs`。

### 1. 项目

- **`Dfo.Launcher.Standalone.csproj`**
  - Razor SDK，TFM `net10.0-windows10.0.17763.0`，`WinExe`，`UseWPF`，`AssemblyName=DfoLauncherLocal`，`RootNamespace=Dfo.Launcher.Standalone`。
  - 包：`Microsoft.AspNetCore.Components.WebView.Wpf`。
  - 项目引用：Contracts、`Dfo.Launcher.Launching`。
  - `InternalsVisibleTo Dfo.Launcher.Standalone.Tests`。
  - `Launcher.ini.example` 复制到输出目录与发布目录。
- **空壳 `App.xaml(.cs)`**：只有最小的 WPF Application，`OnStartup` 直接 `Shutdown`。TASK-04 会替换它。确认零警告。
- **测试项目**：复制 `Dfo.Launcher.Tests.csproj` 的模板（bunit、xunit、`UseWPF`、`FrameworkReference Microsoft.AspNetCore.App`），引用单机版与 `Dfo.Launcher.Mocks`；加 `Usings.cs`。

### 2. `Hosting/StandaloneIdentity`（internal static）

- `MutexName(string gameDirectory)`：沿用联网版的哈希规则（完整路径去掉末尾分隔符，转大写，取 SHA256 十六进制的前 32 位），前缀为 `Local\DfoLauncherLocal-`。
- `WebView2DataDirectory(string localAppData)`：返回 `Path.Combine(localAppData, "DfoLauncherLocal", "WebView2")`。
- `const string PreferencesFileName = "Launcher.local.preferences.json"`。
- `const string ConfigurationFileName = "Launcher.ini"`。

### 3. `Hosting/SingleInstance`

照抄联网版，去掉 `fromUpdate` 与等待参数：`Acquire(name)` 拿不到锁时返回 null；`ActivateOtherInstance` 按当前进程名查找已有窗口并激活。

### 4. `Hosting/StandaloneArguments`

- 只解析 `--preview` 与 `--preview=<场景>`。场景以字符串保存，不在这里校验，由 TASK-04 的预览工厂校验。
- 其他参数一律忽略。
- 游戏目录固定为 `AppContext.BaseDirectory`。

### 5. `Configuration/`

- **`StandaloneConfiguration`**
  - 形式为 `sealed record StandaloneConfiguration(Uri BaseUrl, string Token)`，重写 `PrintMembers` 与 `ToString`，只输出 `BaseUrl`，token 显示为 `***`。
- **`StandaloneConfigurationParser.Parse(string text)`**，规则按 Spec RQ-004：
  - 只允许一个 `[Launcher]` 节；节名与键名的大小写规则沿用联网版。
  - `;`、`#` 开头的行是注释。
  - `BaseUrl` 与 `Token` 两个键都必填、各出现一次；出现未知键、重复键、第二个节，或值为空，都算错误。
  - `BaseUrl` 的规则：
    - 必须是绝对 URI，scheme 只能是 http 或 https；
    - http 只接受 loopback，判定方法沿用联网版的 `IsLoopback`；
    - 不能有 userinfo、query、fragment；
    - `AbsolutePath` 必须是 `/`；
    - 规范化为 `scheme://host:port/`。
  - `Token`：trim 之后长度至少 32，每个字符都在 0x21–0x7E 范围内。
  - 错误使用自定义异常 `LauncherConfigurationException`，消息为中文并指明具体的键，例如 `Launcher.ini 中的 BaseUrl 无效。`、`Launcher.ini 中的 Token 无效。`、`Launcher.ini 缺少 Token。`、`Launcher.ini 只能包含 [Launcher] 下的 BaseUrl 与 Token。`。消息不带任何值。
- **`StandaloneConfigurationSource`**：沿用联网版的写法，读取文件；文件不存在或读取失败时抛出 `无法读取 Launcher.ini，请检查文件和权限。`。
- **`Launcher.ini.example`**：

  ```
  [Launcher]
  BaseUrl=http://127.0.0.1:8080/
  ; Token=<从服务端获取>
  ```

  Token 那一行是注释，示例中不放值。按解析器的规则，直接复制使用会报"缺少 Token"，这是有意为之。

### 6. `Gate/`

- **`GateOutcome`**：Ok、TokenRejected、GateDisabled、NotReady、Unreachable、InvalidResponse、Failed。
- **`GateResult<T>`**：成员为 `Outcome`、`Value`、`Error`（`ApiError?`）、`HttpStatus`、`Message`。`Message` 是客户端层的中文消息，用于不可达或无效响应的情况。
- **`GateClientFactory`**
  - `CreateHandler()` 返回 `SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }`。
  - `Create(StandaloneConfiguration, TimeSpan? timeout = null)` 返回 `IGateClient`，默认超时 10 秒，只通过 `CreateHandler()` 构造。
- **`GateClient : IGateClient, IDisposable`**
  - `GetStatusAsync()`：GET `BaseUrl + GameServerRoutes.Status`，带 Bearer，分类规则如下：
    - 200：用 `GameServerStatusValidator.Parse` 校验，合法为 Ok（`Value` 为 `GameServerStatus`），否则为 InvalidResponse；
    - 401 或 429：TokenRejected；
    - 404：GateDisabled；
    - 503：NotReady；
    - 3xx 及其他状态码：InvalidResponse；
    - 连接失败或超时：Unreachable，`Message` 分别为 `无法连接服务器，请检查网络后重试。`、`连接服务器超时，请重试。`，沿用旧版单机的文案。
  - `RegisterAsync(login, CredentialsRequest)` 与 `LoginAsync(login, CredentialsRequest)`：路径由 `GameServerRoutes.RegisterPath/LoginPath(login)` 拼接，带 Bearer，使用 `ContractJson.Options` 序列化。成功分别为 201 与 200。失败时的分类**按 `ApiError.Code` 与状态码共同判定**（plan-review 非阻断意见 1）：
    - `unauthorized`（401）或 `too_many_requests`（429）：TokenRejected；
    - `not_found`（404）：GateDisabled；
    - `service_unavailable`（503）：NotReady；
    - 连接失败或超时：Unreachable；
    - `invalid_credentials`、`invalid_request`（含 fieldErrors）、`account_exists`：Failed，并带 `Error`；
    - 3xx、500、其他状态码、错误体不是 JSON：InvalidResponse。账号流程的处理放在 TASK-03 的 Shell 中。
  - 错误体的读取有上限，例如 64 KB。
  - 不记录任何 token。客户端没有日志依赖。
- **`GateConnection`**
  - 持有当前的 `(BaseUrl, Token)` 与客户端。`Configure(StandaloneConfiguration)` 时，只有 `(BaseUrl, Token)` 有变化才换用新客户端；旧客户端放进 retired 列表，在 Dispose 时统一释放。
  - 对外暴露同样的三个方法，并提供 `IsConfigured`。

### 7. `Preferences/LauncherPreferencesStore`

照抄联网版，文件名改用 `StandaloneIdentity.PreferencesFileName`，路径为"游戏目录 + 文件名"。

### 8. `.gitignore`

增加两行：`*.preferences.json`、`Launcher.local.preferences.json`。后一行虽然已被前一行覆盖，仍然显式写出，便于检索。

### 9. 测试（`Dfo.Launcher.Standalone.Tests`）

- **标识**：
  - `MutexName` 带前缀，同一路径（含末尾分隔符、大小写不同）结果相同，不同路径结果不同；
  - WebView2 目录与偏好文件名的断言；
  - 与联网版的前缀不同：直接用字符串 `Local\DfoLauncher-` 断言不相等，不引用联网版代码。
- **配置**：覆盖 Spec AC-003 列出的全部情况，并补充 spec-review N-3 的几项：
  - fragment 被拒；
  - 缺少 `BaseUrl` 或值为空；
  - 非 http(s) 的 scheme；
  - 错误消息中带有对应的键名；
  - token 含 `=` 时合法。

  另外断言 `ToString()` 与 `$"{config}"` 都不含 token。
- **客户端**：对端用测试内建的 Kestrel 服务端（`WebApplication` 监听随机端口，按用例返回指定响应），以及 `Dfo.Launcher.Mocks` 的 MockGameServer。
  - Bearer 头和路径正确；
  - 200 合法、200 不合法、401、429、404、503、302、500、非 JSON 错误体、连接拒绝、超时（超时设为 1 秒）各自映射到预期分类；
  - register/login 的 `unauthorized` 与 `invalid_credentials` 区分开；
  - 用 mock 跑一遍注册、登录成功的流程。
- **代理**：放在 `[Collection("DefaultProxy")]` 中并禁止并行。
  - 断言 `GateClientFactory.CreateHandler().UseProxy == false`；
  - 把 `HttpClient.DefaultProxy` 设为一个记录请求的本地代理（`WebProxy` 指向测试监听），经工厂构造的客户端访问 loopback 对端，断言代理收到 0 次请求；
  - 正对照：用 `UseProxy=true` 的 handler 访问时，代理收到请求；
  - 用例结束后在 `finally` 中恢复 `DefaultProxy`。
- **泄露**：所有用例中 `GateResult.Message` 与异常文本都不含 token。
- **偏好**：沿用联网版的偏好测试，适配新文件名。
- **连接**：只改 Token 的 `Configure` 会换用新客户端，地址和 token 都不变的 `Configure` 不换。

### 10. 检查

按 Required checks 执行，并在 Result 中写明测试数量。

## Result

- **Outcome**：done（第 1 轮执行，基线 `d666ebf`，未提交）。
- **Changed**：
  - `DNF-JP-86-Launcher.slnx`：加入单机版与其测试项目。
  - `.gitignore`：加入 `*.preferences.json`、`Launcher.local.preferences.json`。
  - `Launcher/Dfo.Launcher.Standalone/`：
    - `Dfo.Launcher.Standalone.csproj`：Razor SDK、`net10.0-windows10.0.17763.0`、`WinExe`、`UseWPF`、`AssemblyName=DfoLauncherLocal`、`RootNamespace=Dfo.Launcher.Standalone`；包只有 `Microsoft.AspNetCore.Components.WebView.Wpf`；项目引用只有 Contracts 与 `Dfo.Launcher.Launching`；`InternalsVisibleTo Dfo.Launcher.Standalone.Tests`；`Launcher.ini.example` 复制到输出与发布目录。
    - `App.xaml(.cs)`：空壳，`OnStartup` 直接 `Shutdown(0)`。
    - `Hosting/`：`StandaloneIdentity`（internal static：`MutexName`、`WebView2DataDirectory`、`PreferencesFileName`、`ConfigurationFileName`）、`SingleInstance`（`Acquire(name)`、`ActivateOtherInstance`）、`StandaloneArguments`（只认 `--preview[=场景]`，场景存为小写字符串；`GameDirectory` 为 `AppContext.BaseDirectory`）。
    - `Configuration/`：`StandaloneConfiguration`（重写 `ToString`/`PrintMembers`，token 显示 `***`）、`LauncherConfigurationException`、`StandaloneConfigurationParser`、`IStandaloneConfigurationSource` + `StandaloneConfigurationSource`（含 `ForGameDirectory`）、`Launcher.ini.example`（Token 行为注释占位）。
    - `Gate/`：`GateOutcome`、`GateResult<T>`、`GateClientMessages`、`IGateClient`、`GateClient`、`GateClientFactory`（`CreateHandler()` 为 `SocketsHttpHandler { UseProxy=false, AllowAutoRedirect=false }`，`Create` 默认 10 秒）、`IGateConnection` + `GateConnection`。
    - `Preferences/LauncherPreferencesStore.cs`：照抄联网版，加 `ForGameDirectory`（文件名取 `StandaloneIdentity.PreferencesFileName`）。
  - `Launcher/Dfo.Launcher.Standalone.Tests/`：csproj（bunit、xunit、`UseWPF`、`FrameworkReference Microsoft.AspNetCore.App`，引用单机版与 Mocks）、`Usings.cs`、`TestTokens.cs`，以及 `Configuration/`、`Gate/`（含 `TestServers.cs`：Kestrel 脚本服务端、TCP 记录代理、空闲端口）、`Hosting/`、`Preferences/` 下的测试。
- **Why**（实质性的局部选择）：
  - **`GateConnection` 未配置时抛 `InvalidOperationException`，释放后抛 `ObjectDisposedException`**，不像联网版那样自己去读 ini 或返回失败结果。理由：Spec 要求配置错误时零请求，读配置、调用 `Configure` 的责任放在 TASK-03 的 Shell；另提供 `IsConfigured` 与 `IGateConnection` 接口（`Configure` + `IsConfigured`），供 Shell 和预览注入假实现。
  - **`login` 前缀防护**：`RegisterAsync`/`LoginAsync` 要求前缀以 `/` 开头、不以 `//` 开头、不含 `?#\`，并核对拼出的地址与 `BaseUrl` 的 scheme、主机、端口一致，不满足时在发送前抛 `ArgumentException`。计划中没有这一项，加上它是为了防止 token 发往别的主机。正常流程里 `login` 已经过 `GameServerStatusValidator` 校验，不会触发。
  - **register/login 的分类**：成功只认约定状态码（201/200）且响应体可反序列化，其他 2xx 或响应体不合法时为 InvalidResponse。失败按 `(状态码, code)` 的组合判定（plan-review 意见 1）：`(401,unauthorized)`、`(429,too_many_requests)` 为 TokenRejected；`(404,not_found)` 为 GateDisabled；`(503,service_unavailable)` 为 NotReady；`(401,invalid_credentials)`、`(400,invalid_request)`、`(409,account_exists)` 为 Failed。其余组合，以及错误体不是约定 JSON（缺 code 或 message 也算），都为 InvalidResponse。**InvalidResponse 不带 `Error`**，Shell 拿不到服务端消息，也就无法照抄 `Message ?? GenericFailure`（spec-review N-4 / CH-5）。
  - **status 的分类**只看状态码（按计划）；200 以外的 2xx（如 204）和超过 64 KB 的响应体都为 InvalidResponse。
  - **所有 `HttpRequestException`/`IOException` 都归为 Unreachable**，TLS 或协议错误也一样。网关会把"连上了但对方不是 HTTP"判为无效，这里不做区分；Spec 也只规定了"连接失败或超时"。
  - **解析器**：在 Task 给出的消息之外，补充了 `Launcher.ini 中的 {键} 为空。`、`Launcher.ini 中的 {键} 重复。`、`Launcher.ini 缺少 [Launcher] 节。`。`BaseUrl` 在 Uri 解析之前，先按原文拒绝含 `? # @ \` 的值，因为空 query、空 fragment、空 userinfo 在 `Uri` 的属性上看不出来。loopback 的判定改用 `uri.DnsSafeHost` 而不是 `uri.Host`，否则 `[::1]` 带方括号，`IPAddress.TryParse` 解析不了；其余与联网版相同。
  - **代理测试**：记录代理用原始 TCP 监听计数连接，比 Kestrel 更直接。正对照用一个 `UseProxy=true` 的原始 `HttpClient`，没有经过 `GateClient`，因此 `GateClient` 的构造函数仍是 internal，测试中的客户端全部经 `GateClientFactory.Create` 创建。
  - 测试中的 ticket 同样在运行时随机生成，仓库里没有任何 32 位以上的类 token 字面量（用 `grep -E "[A-Za-z0-9+/=_-]{32,}"` 检查，只命中测试方法名）。
- **Checks**：
  - RED：解析器与 `GateClient` 先写成抛 `NotImplementedException` 的桩，执行 `dotnet test Launcher/Dfo.Launcher.Standalone.Tests/Dfo.Launcher.Standalone.Tests.csproj --no-build`，退出码 1，结果为"失败 109，通过 20，总计 129"。失败的都是解析器、客户端相关用例，原因都是桩抛出的 `NotImplementedException`；通过的 20 个是标识、参数、单实例、偏好、连接，以及 handler 属性的用例。
  - GREEN：同一命令"失败 0，通过 129"。
  - 变异检查：把 `CreateHandler` 临时改成 `UseProxy=true, AllowAutoRedirect=true`，有 6 个用例失败，即 4 个跳转用例、端到端代理用例和 handler 属性用例。检查后已还原，`git diff --no-index` 与备份比对无差异。
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 个警告，0 个错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：全部通过，共 1325 个。其中 Launching.Tests 13、**Standalone.Tests 129**、Gateway.Tests 341、Launcher.Tests 150、Updates.Tests 692。
  - `git check-ignore -v Launcher/Dfo.Launcher.Standalone/bin/Launcher.local.preferences.json Launcher/Dfo.Launcher.Standalone/Launcher.ini x/Launcher.preferences.json`，退出码 0，三项都命中：
    - `.gitignore:1:[Bb]in/`
    - `.gitignore:13:Launcher.ini`
    - `.gitignore:15:*.preferences.json`

    另外 `git check-ignore -v --no-index Launcher/Dfo.Launcher.Standalone/Launcher.local.preferences.json` 命中 `.gitignore:16`。
  - 构建产物中有 `DfoLauncherLocal.exe` 与 `Launcher.ini.example`。测试 `The_shipped_example_leaves_the_token_commented_out_and_is_rejected_as_is` 读取了输出目录中的示例文件，解析结果为"缺少 Token"。
  - 新建文件都是 LF、无 BOM，与仓库多数文件一致。`.gitignore`、`slnx` 用 Edit 追加，仍是 LF。
- **Remaining**（不阻断本单元）：
  - AC-004 中"映射到 RQ-006 的状态与文字"、"Shell 暴露的文字属性不含 token"两项由 TASK-03 承接。
  - TASK-03 的 Shell 需遵守以下约定：先读配置并 `Configure`，配置错误时不调用连接；`Failed` 显示 `Error.Message`，`InvalidResponse` 显示通用文案。

## Result Review

### Independent Quick Review — 第 1 轮

- **评审对象**：第 1 轮执行结果；Task Unit Contract Revision 1，无修正案；基线 `d666ebf` 之上未提交的改动，即 `.gitignore`、`DNF-JP-86-Launcher.slnx` 两处追加，加上未跟踪的 `Launcher/Dfo.Launcher.Standalone/`、`Launcher/Dfo.Launcher.Standalone.Tests/`。未跟踪的 `TASK-03.md` 不在评审范围内。
- **评审方式**：独立评审者，未参与计划与实现。依据 reviewing-work 的 Task Unit 与 Code 准则；对照 Spec RQ-002～RQ-007、AC-002～AC-004，`plan.md`，`Document/GameServer-Interface.md` 第 2、3.3、4 节，以及 `main` 上旧版 `LauncherConfiguration.cs`。逐个阅读了新项目的全部源码和测试。
- **复核运行**：
  - `dotnet test Launcher/Dfo.Launcher.Standalone.Tests`：失败 0，通过 129，总计 129，与 Result 一致。
  - `git check-ignore -v` 三项都命中（`[Bb]in/`、`Launcher.ini`、`*.preferences.json`）；`--no-index` 对 `Launcher.local.preferences.json` 命中第 16 行；`Launcher.ini.example` 没有被忽略（退出码 1），符合预期。
  - `git ls-files --eol -o`：新文件全部是 LF，也都没有 BOM；`.gitignore` 与 `slnx` 仍是 LF。
  - 没有重新执行整个解决方案的 build/test，也没有重做变异实验，这两项采信 Result 中的记录。

```yaml
kind: rks-review
verdict: approved
```

#### 核对结论

1. **安全**
   - **token 不外露**：
     - `StandaloneConfiguration` 是 sealed record，自定义了 private `PrintMembers` 与 `ToString`，token 显示为 `***`；`$"{config}"` 有测试。
     - 解析器的异常消息都是固定文案，只带键名。`StandaloneConfigurationSource` 读取失败时也是固定文案。
     - `GateResult.Message` 只取 `GateClientMessages` 中的三条常量；`Resolve` 抛出的 `ArgumentException` 也是固定文案。`HttpRequestException` 与 `IOException` 都被吞掉，换成固定文案。
     - 客户端没有日志依赖。测试里的 token 都在运行时生成，仓库中没有 32 位以上的类 token 字面量（已用 grep 复核）。
   - **不走代理、不跟随跳转**：
     - `GateClientFactory.Create` 只经由 `CreateHandler()` 构造，并设置 `HttpClient.Timeout = Infinite`，超时由 linked CTS 统一控制，覆盖读取响应体的阶段。
     - `GateClient` 的构造函数是 internal，测试中的客户端全部经工厂创建。
   - **代理测试能区分对错**：
     - 端到端用例经工厂创建客户端，断言记录代理收到 0 次连接；正对照用 `UseProxy=true` 的 handler，代理收到 1 次连接。正对照证明了 `WebProxy` 不会自动绕过 127.0.0.1，所以"0 次"是有效断言。
     - 若实现错误地使用代理，status 会收到 502，变成 InvalidResponse，用例在 Outcome 断言处就会失败。
     - Result 中的变异记录（6 个用例失败）与测试结构吻合，可信。
   - **地址规则**：
     - 先按原文拒绝含 `? # @ \` 的值，这堵住了空 query、空 fragment、空 userinfo 在 `Uri` 属性上看不出来的口子。
     - `AbsolutePath == "/"` 拒绝了 `//`、`/api`、`%2F`。
     - loopback 判定用 `DnsSafeHost`，所以 `[::1]` 能被接受，非回环的 IPv6 被拒。`localhost.` 不等于 `localhost`，也解析不成 IP，因此被拒（从严）。八进制、十六进制的 IPv4 写法由 `Uri` 规范化后再判定，与 HttpClient 实际连接的主机一致，不存在绕过。
     - token 按 0x21–0x7E 校验，含 `=` 时合法（按第一个 `=` 分隔）。
   - **偏离 2（login 前缀同源防护）正确，不会误拒合法前缀**：
     - 字符串预检的规则与 gate 约定第 3.1 节、`GameServerStatusValidator` 对 `login` 的规则完全一致。凡是通过 validator 的前缀，都以 `/` 开头且不以 `//` 开头，按 RFC 3986 解析时 authority 不变，`Uri.Compare(SchemeAndServer)` 必然相等。
     - 测试中的 `/custom/prefix/`，以及 mock 的 `LoginPrefix` 都能通过。

2. **映射**
   - **status**：按状态码分类——200 且通过 validator 为 Ok，401 与 429 为 TokenRejected，404 为 GateDisabled，503 为 NotReady，其余（含 204、3xx、500）为 InvalidResponse，连接失败或超时为 Unreachable。与 gate 约定第 3.3 节、Spec RQ-006 一致。
   - **register/login**：按 `(状态码, code)` 共同判定，与 gate 约定第 4 节的码表一一对应；500 `internal_error`、码与状态不符、非 JSON、缺 code 或 message，都为 InvalidResponse 且不带 `Error`，与 RQ-007"显示 `操作失败，请重试。`"的要求相容。`unauthorized` 与 `invalid_credentials` 同为 401，靠 code 区分开，测试用例两边都有。
   - **偏离 3、4 合理**：
     - 成功只认约定状态码；`ContractJson.Options` 开启了 `RespectRequiredConstructorParameters` 与 `RespectNullableAnnotations`，缺字段的 `LoginResponse` 会被判为无效，不会以 null ticket 冒充成功。
     - 所有 `HttpRequestException` 与 `IOException` 都归为 Unreachable，Spec 只规定了"连接失败或超时"，这样处理不违反 Spec。

3. **隔离**
   - csproj 只引用 Contracts 与 `Dfo.Launcher.Launching`；Launching 只引用 Contracts；输出目录中只有 `Dfo.Launcher.Contracts.dll`、`Dfo.Launcher.Launching.dll` 和 `DfoLauncherLocal.dll` 三个程序集，`project.assets.json` 中也只有这两个项目依赖。
   - 标识：`AssemblyName=DfoLauncherLocal`；互斥体前缀 `Local\DfoLauncherLocal-`，哈希规则与联网版 `SingleInstance.GetName` 逐行相同；WebView2 目录为 `DfoLauncherLocal\WebView2`；文件名为 `Launcher.local.preferences.json` 与 `Launcher.ini`。
   - `.gitignore` 规则生效（见上文复核运行）。

4. **测试有效性**：几种典型的错误实现都会被现有用例抓到——只看 code 不看状态码（`401 invalid_request` 用例）、只看状态码不看 code（`401 unauthorized` 与 `401 invalid_credentials` 两个用例）、不限制响应体大小（70 KB 前导空白加合法 JSON 的用例）、跟随跳转（4 个跳转用例）、超时参数不生效（1 秒用例加 9 秒上限）、Bearer 头格式错（精确比较）、配置相同也换客户端（GateConnection 用例）。

5. **范围与格式**：改动只落在 Owned boundary（两个新项目、`slnx`、`.gitignore`），联网版和其他项目都没有改动；编码与换行一致。

#### 发现（均不阻断）

- **F-1（低）默认 10 秒超时没有测试断言**：RQ-005 要求超时 10 秒，`GateClientFactory.DefaultTimeout` 目前没有用例覆盖，改成别的值也不会有测试失败。建议补一行 `Assert.Equal(TimeSpan.FromSeconds(10), GateClientFactory.DefaultTimeout)`，可在 TASK-03 或最终评审前补上。
- **F-2（低）`Resolve` 中的 `Uri.Compare` 同源校验没有被单独覆盖**：现有的越界用例都在前面的字符串预检阶段就被拒绝了，删掉 `Uri.Compare` 不会有用例失败。它属于纵深防御，按目前的预检规则本来就不可达，所以不作为缺陷，只记录为残余风险。
- **F-3（信息）代理用例用的是 `HttpClient.DefaultProxy`，没有设置 `HTTP_PROXY`**：AC-004 原文写的是"设置 `HTTP_PROXY`"。两者是同一机制（环境变量只在初始化 `DefaultProxy` 时读取一次，进程内改环境变量不可靠），而且这是 Plan 第 9 节明确批准的做法。最终验收对照 AC-004 时应注明这一点。
- **F-4（信息）`GateClientFactory.Create` 不重新校验地址规则**：`StandaloneConfiguration` 的构造函数是 public，绕过解析器直接构造时，可以把 http 非回环地址交给工厂。生产路径必须经 `StandaloneConfigurationSource.Read` 进入；TASK-03 与 TASK-04 组装时应遵守这一点，最终评审时核对。
- **F-5（信息）不带 fieldErrors 的 400 `invalid_request` 判为 Failed，显示服务端消息**：RQ-007 字面写的是"400 带 fieldErrors"，但 gate 约定第 4 节规定 fieldErrors 可以省略，且"其他错误显示服务端给出的消息"。实现与约定相容，没有违反 Spec 的兜底条款。TASK-03 的 Shell 测试宜沿用这一点。
- **F-6（信息）`GateClientMessages.InvalidResponse` 的文案与 RQ-006、RQ-007 都不同**：RQ-006 的提示是 `服务器响应无法识别`，RQ-007 的提示是 `操作失败，请重试。`。TASK-03 必须按 Outcome 映射到 Spec 文案，不能直接显示 `Message`；Result 的 Remaining 已经写了"InvalidResponse 显示通用文案"。

#### 交接

本评审只覆盖 TASK-02 的局部结果，不代表整个变更已通过，也不能代替完成验证。F-1 到 F-6 交给控制者处理。

## Controller Disposition

- 快审 approved。
- F-1（默认超时没有断言）、F-4（配置只能经 `StandaloneConfigurationSource.Read` 进入）、F-6（界面按 Outcome 映射 Spec 文案）并入 TASK-03 第 10 步。
- F-3 在最终验证时注明。
- F-2、F-5 接受。
