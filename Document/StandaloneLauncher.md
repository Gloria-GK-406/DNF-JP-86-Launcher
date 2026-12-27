# 单机启动器

项目 `Launcher/Dfo.Launcher.Standalone`，程序名 `DfoLauncherLocal.exe`。部署、覆盖旧版单机启动器或排查单机版问题前阅读。

## 1. 用途

单机启动器直接访问服务端的 gate 接口（`/api/gate/v1/status`、`register`、`login`、`password`），不经过网关，也不需要 CDN。玩家在 `Launcher.ini` 中写好服务端地址和 token 后，就可以注册、登录并进入游戏。

单机版是独立项目，与联网版（`Launcher/Dfo.Launcher`）只共用 `Dfo.Launcher.Contracts`（协议模型）和 `Dfo.Launcher.Launching`（启动参数拼装与启动 `DNF.exe`）。接口约定见[游戏服务端接口约定](GameServer-Interface.md)，服务端的配置与行为见服务端仓 `Document/GateApi.md`。

## 2. 构建与发布

需要 `global.json` 指定的 .NET 10 SDK。在仓库根目录执行：

    dotnet publish Launcher/Dfo.Launcher.Standalone -c Release -r win-x64 --self-contained true -o <发布目录>

产物是自包含的，目标机器不需要安装 .NET。发布目录的内容：

| 产物 | 说明 |
|---|---|
| `DfoLauncherLocal.exe` | 入口 |
| `DfoLauncherLocal.dll`、`.deps.json`、`.runtimeconfig.json`、`.staticwebassets.endpoints.json`、`.pdb` | 程序本身 |
| `Dfo.Launcher.Contracts.dll`、`Dfo.Launcher.Launching.dll` 等依赖 | 共享库与第三方库 |
| `wwwroot/` | 界面（`index.html`、css、图片、`_framework/blazor.webview.js`） |
| `hostfxr.dll`、`coreclr.dll`、`System.*.dll`、`Presentation*.dll` 等，`runtimes/`，语言目录 `cs/`、`zh-Hans/` 等 | .NET 与 WPF 运行时文件、WebView2 加载器 |
| `Launcher.ini.example` | 配置示例，`Token` 一行是注释占位 |

## 3. 部署

- 把发布目录的全部内容拷进游戏目录，与 `DNF.exe` 同级。`DNF.exe`、`Launcher.ini` 和偏好文件都按 `DfoLauncherLocal.exe` 所在目录查找，单机版不支持 `--game-dir`。
- 需要 Microsoft Edge WebView2 运行时（Windows 10 1809 及以上，Win10/11 一般已自带）。缺少时，单机版会弹窗提示安装地址后退出。
- 自包含发布会把 .NET 运行时文件（`hostfxr.dll`、`hostpolicy.dll`、`coreclr.dll` 等）放进游戏目录。同一目录下框架依赖的 .NET 程序会被这些文件干扰，可能无法启动；真实的 `DNF.exe` 是原生程序，不受影响。
- 在游戏目录新建 `Launcher.ini`，格式见第 4 节。

## 4. Launcher.ini

    [Launcher]
    BaseUrl=https://game.example.com/
    Token=<服务端的 gate token>

规则：

- 文件只能有一个 `[Launcher]` 节，节中只能有 `BaseUrl` 和 `Token` 两个键，都必填，各出现一次。节名和键名区分大小写。
- 以 `;` 或 `#` 开头的行是注释。
- `BaseUrl` 填服务端 `LauncherAuth:ListenUrl` 的根地址：
  - 必须是绝对地址。https 可以是任意主机；http 只能是本机回环地址（`localhost`、`127.0.0.1`、`[::1]` 等）。
  - 不能带用户名密码、`?` 查询、`#` 片段，路径只能为空或 `/`。
  - 末尾的 `/` 可以省略。
- `Token` 去掉首尾空白后，至少 32 个字符，只能由 0x21–0x7E 的可打印 ASCII 字符组成，不能含空格。

配置有错时，顶栏显示 `配置错误`，进度区显示具体是哪个键有问题，提示中不会出现 token。此时单机版不发任何网络请求，改好文件后点"重试"会重新读取。提示有以下几种：

| 提示 | 原因 |
|---|---|
| `无法读取 Launcher.ini，请检查文件和权限。` | 文件不存在或读不了 |
| `Launcher.ini 缺少 [Launcher] 节。` | 没有节 |
| `Launcher.ini 只能包含 [Launcher] 下的 BaseUrl 与 Token。` | 未知键、第二个节、节外的键或不是 `键=值` 的行 |
| `Launcher.ini 缺少 BaseUrl。`、`Launcher.ini 缺少 Token。` | 缺键 |
| `Launcher.ini 中的 BaseUrl 重复。`、`Launcher.ini 中的 Token 重复。` | 重复键 |
| `Launcher.ini 中的 BaseUrl 为空。`、`Launcher.ini 中的 Token 为空。` | 空值 |
| `Launcher.ini 中的 BaseUrl 无效。`、`Launcher.ini 中的 Token 无效。` | 不满足上面的规则 |

## 5. token

- token 就是服务端配置的 `LauncherAuth:GateToken`（或环境变量 `LauncherAuth__GateToken`），由服务端管理员提供。生成方法与服务端校验规则见服务端仓 `Document/GateApi.md`。
- token 等同凭据：持有者可以绕过网关，直接调用服务端的 gate 接口注册账号、签发游戏票据。网关与单机启动器共用同一个 token，只发给自己信任的单机用户，不要放进公开分发的包里。
- 服务端换 token 后，所有单机用户都要把 `Launcher.ini` 的 `Token` 改成新值，否则会显示 `token 错误`。
- 跨公网使用时，服务端必须启用 HTTPS（见 `GateApi.md` 的 HTTPS 一节），否则 token 和密码以明文传输。单机版本身只允许 http 访问本机回环地址。
- 单机版不经过系统代理，一律直连 `BaseUrl`，token 和密码不会发给代理。

## 6. 覆盖旧版单机启动器

旧版单机启动器（`Dfo.Launcher.exe`，例如一键启动包里的那份）是自包含发布的 WPF 程序，把自己的运行时文件放在游戏目录。新版不会读取旧版的任何文件，但旧文件留在目录里会与新版的运行时文件混在一起，所以要先把旧文件移出游戏目录，再拷新产物。

移出清单以游戏目录中旧版发布产物自带的 `Dfo.Launcher.deps.json` 为准，包括：

1. 启动器文件：`Dfo.Launcher.exe`、`Dfo.Launcher.deps.json`、`Dfo.Launcher.runtimeconfig.json`、`Dfo.Launcher.pdb`；
2. `Dfo.Launcher.deps.json` 中 `targets` 下 `runtimeTarget` 一项列出的全部 `runtime`、`native`、`resources` 文件（含 `Dfo.Launcher.dll` 与 .NET、WPF 运行时文件）；
3. 语言目录（`cs`、`de`、`es`、`fr`、`it`、`ja`、`ko`、`pl`、`pt-BR`、`ru`、`tr`、`zh-Hans`、`zh-Hant`）中与第 2 项程序集同名的 `*.resources.dll`（WPF 的语言资源，deps.json 不列出它们）。

清单只含旧启动器与 .NET 运行时的文件，不含任何游戏文件。一键启动包中的旧版（运行时 10.0.10）共 400 个文件，完整名单见附录。

步骤：

1. 先确认服务端已经提供 gate 接口：
   - 向服务端管理员要到 token（见第 5 节）。
   - 在游戏目录之外的发布目录里按第 4 节写好 `Launcher.ini`，运行其中的 `DfoLauncherLocal.exe`，顶栏显示 `服务器正常` 后关闭，再继续。
   - 显示 `服务器不可用`（`服务端未启用 gate 接口或地址不对`）时，说明服务端还没提供 gate 接口或地址不对，不要覆盖旧版。
2. 关闭旧版启动器。
3. 记下旧 `Launcher.ini` 中的地址，然后在 Windows PowerShell 中执行下面的脚本。脚本不删除文件，而是把旧版文件按原来的相对路径移进游戏目录下新建的备份目录 `OldLauncher-backup-<时间>`：

   ```powershell
   $game = 'D:\DNF'   # 游戏目录
   $backup = Join-Path $game ('OldLauncher-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
   $json = [IO.File]::ReadAllText((Join-Path $game 'Dfo.Launcher.deps.json')) | ConvertFrom-Json
   $files = New-Object System.Collections.Generic.List[string]
   foreach ($name in 'Dfo.Launcher.exe', 'Dfo.Launcher.deps.json', 'Dfo.Launcher.runtimeconfig.json', 'Dfo.Launcher.pdb') {
       $files.Add($name)
   }
   foreach ($library in $json.targets.($json.runtimeTarget.name).PSObject.Properties) {
       foreach ($kind in 'runtime', 'native', 'resources') {
           if ($library.Value.$kind) {
               foreach ($entry in $library.Value.$kind.PSObject.Properties) { $files.Add($entry.Name.Replace('/', '\')) }
           }
       }
   }
   $assemblies = @($files | Where-Object { $_ -like '*.dll' } | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
   foreach ($culture in Get-ChildItem -LiteralPath $game -Directory | Where-Object { $_.Name -cmatch '^[a-z]{2}(-[A-Za-z]{2,4})?$' }) {
       foreach ($resource in Get-ChildItem -LiteralPath $culture.FullName -File -Filter '*.resources.dll') {
           if ($assemblies -contains $resource.Name.Substring(0, $resource.Name.Length - '.resources.dll'.Length)) {
               $files.Add($culture.Name + '\' + $resource.Name)
           }
       }
   }
   $files = @($files | Select-Object -Unique)
   foreach ($file in $files) {
       $path = Join-Path $game $file
       if (Test-Path -LiteralPath $path -PathType Leaf) {
           $target = Join-Path $backup $file
           New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
           Move-Item -LiteralPath $path -Destination $target
       }
   }
   foreach ($culture in @($files | Where-Object { $_.Contains('\') } | ForEach-Object { $_.Split('\')[0] } | Select-Object -Unique)) {
       $path = Join-Path $game $culture
       if ((Test-Path -LiteralPath $path -PathType Container) -and @(Get-ChildItem -LiteralPath $path -Force).Count -eq 0) {
           Remove-Item -LiteralPath $path -Force
       }
   }
   ```

   脚本最后只删除移空了的语言目录。
4. 把新版发布目录的全部内容拷进游戏目录，例如 `robocopy <发布目录> D:\DNF /E`。
5. 改写 `Launcher.ini`。旧格式只有 `BaseUrl`，不能原样保留，必须按第 4 节写成带 `Token` 的新格式；`BaseUrl` 填服务端 `LauncherAuth:ListenUrl` 的地址。
6. 旧版的 `Launcher.preferences.json`（记住的账号）不会被新版读取，可以删除。新版的偏好文件是 `Launcher.local.preferences.json`。
7. 运行新版，确认可以正常登录、进入游戏后，再删除备份目录。要回退时，先移走新版的发布产物（第 2 节的清单），再把备份目录里的内容按原相对路径移回游戏目录。

一键启动包：包内的 `Server\Start-OneKey.ps1` 把 `Dfo.Launcher.exe` 列为必需文件，并按这个名字查找和启动启动器。覆盖之后，要把脚本中的 `Dfo.Launcher.exe`（启动器路径和查找已打开启动器时的进程名两处）改成 `DfoLauncherLocal.exe`，否则 `一键启动.bat` 会报 `Required file is missing` 并退出。

## 7. 部署边界

- 单机版与联网版不要部署在同一个游戏目录。两者都读游戏目录的 `Launcher.ini`，但内容不兼容：联网版只接受网关地址 `BaseUrl`，单机版要求服务端地址 `BaseUrl` 加 `Token`，任一方拿到对方的文件都会报配置错误。
- 两者的其余标识互不相同，同一台机器上可以各装一份：

  | 标识 | 单机版 | 联网版 |
  |---|---|---|
  | 单实例互斥体 | `Local\DfoLauncherLocal-<游戏目录哈希>` | `Local\DfoLauncher-<游戏目录哈希>` |
  | WebView2 用户数据 | `%LOCALAPPDATA%\DfoLauncherLocal\WebView2` | `%LOCALAPPDATA%\DfoLauncher\WebView2` |
  | 偏好文件（游戏目录） | `Launcher.local.preferences.json` | `Launcher.preferences.json` |

- 设置了环境变量 `WEBVIEW2_USER_DATA_FOLDER` 时，WebView2 改用它指向的目录，程序设置的上表 WebView2 用户数据目录不再生效。
- 同一游戏目录只能运行一个单机版实例，再次打开会激活已有窗口。
- 自包含发布带来的运行时文件见第 3 节。

## 8. 与联网版的差异

- 没有资讯（公告与活动）、更新日志、设置页、内容更新、启动器自更新、检查并修复、齿轮菜单、网关维护与 PVF 不一致提示。
- 登录卡和已登录账号卡均提供“修改密码”。输入旧密码、新密码和确认值后直连 Gate，成功后回到登录页，移除 `Launcher.local.preferences.json` 内该账号的旧密码。改密不依赖注册开关。联网版使用自己的偏好文件，两者互不改写。
- 登录分两步：账号卡上的"登录"只在本地记下账号和密码；点"开始游戏"时才向服务端登录、拿到票据并启动 `DNF.exe`。勾选"记住账号和密码"时，联网登录成功后把账号和密码以明文 JSON 存进 `Launcher.local.preferences.json`，下次打开直接显示账号卡；不勾选时，联网登录成功的那一刻清除已保存的记录。
- 游戏启动成功后单机版立即关闭窗口，不等待游戏退出，也没有可配置项。
- 注册入口是否可用取决于服务端 status 的 `registration`。
- `--preview[=ready|token|offline|config]` 用内存假实现运行真实界面，不发网络请求、不读写 `Launcher.ini` 与偏好文件，用于检查界面。

## 9. 状态提示对照

顶栏状态胶囊与底部进度区标题的文字相同，进度区详情是下表的提示；出错或未就绪时带"重试"，正在连接时不带。启动时检查一次，此后每 60 秒自动刷新，点"重试"立即检查；检查还没结束时点"重试"，会在这次检查结束后按重新读取的配置再查一次，连点多次也只补查一次。

| status 结果 | 胶囊文字 | 提示 |
|---|---|---|
| 检查中 | `正在连接服务器…` | 无 |
| 200 且内容合法 | `服务器正常` | 无 |
| 401 或 429 | `token 错误` | `Launcher.ini 中的 Token 与服务端不一致` |
| 404 | `服务器不可用` | `服务端未启用 gate 接口或地址不对` |
| 503 | `服务器不可用` | `服务器暂不可用` |
| 连接失败或超时 | `无法连接` | 客户端的连接错误文字 |
| 200 但内容不合法、其他状态码或 3xx | `服务器异常` | `服务器响应无法识别` |
| 配置错误 | `配置错误` | 配置错误文字（见第 4 节） |

注册、登录时服务端返回的错误：

| 结果 | 界面 |
|---|---|
| `invalid_credentials`、400 `invalid_request`（带或不带 `fieldErrors`） | 账号区显示服务端给出的消息，带 `fieldErrors` 时改为逐个字段显示各字段的消息；服务器状态不变 |
| `account_exists` | 账号区显示服务端给出的消息 |
| `unauthorized`、`too_many_requests` | 服务器状态变为 `token 错误` |
| 503 `service_unavailable` | 服务器状态变为 `服务器不可用`（`服务器暂不可用`） |
| 404 `not_found` | 服务器状态变为 `服务器不可用`（`服务端未启用 gate 接口或地址不对`） |
| 连接失败、超时 | 服务器状态变为 `无法连接` |
| 3xx、500、其他状态码、非 JSON 错误体 | `操作失败，请重试。`，服务器状态不变 |
| 注册时两次密码不一致 | `两次输入的密码不一致。`，不发请求 |
| 注册成功 | 回到登录表单，`账号注册成功，请登录。` |

开始游戏（点"开始游戏"时才向服务端登录）与注册的区别：

- 登录得到上表第一行的账号类错误时，账号卡换回登录表单，账号保留、密码清空，错误显示在表单上。
- 登录得到 3xx、500 等通用失败时，`操作失败，请重试。` 显示在底部进度区的 `启动失败` 下，而不是账号区；缺少 `DNF.exe`、启动方式不受支持等启动错误也显示在这里。账号卡保持登录，可以直接再点"开始游戏"。
- 进度区的 `启动失败` 只在服务器正常时显示。服务器状态一变化（例如自动刷新发现 token 错误），进度区就改为服务器状态、提示和"重试"，服务器恢复正常后也不再显示之前的 `启动失败`。

## 附录：一键启动包中旧版单机启动器的文件

由该目录的 `Dfo.Launcher.deps.json`（运行时 10.0.10）求出，共 400 个。其他版本的旧版以各自的 deps.json 为准，第 6 节的脚本会按实际文件求出清单。

- 启动器（5）：`Dfo.Launcher.exe`、`Dfo.Launcher.dll`、`Dfo.Launcher.deps.json`、`Dfo.Launcher.runtimeconfig.json`、`Dfo.Launcher.pdb`
- .NET 运行时（186，`runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.10`）：`clretwrc.dll`、`clrgc.dll`、`clrgcexp.dll`、`clrjit.dll`、`coreclr.dll`、`createdump.exe`、`hostfxr.dll`、`hostpolicy.dll`、`Microsoft.CSharp.dll`、`Microsoft.DiaSymReader.Native.amd64.dll`、`Microsoft.VisualBasic.Core.dll`、`Microsoft.VisualBasic.dll`、`Microsoft.Win32.Primitives.dll`、`Microsoft.Win32.Registry.dll`、`mscordaccore.dll`、`mscordaccore_amd64_amd64_10.0.1026.32716.dll`、`mscordbi.dll`、`mscorlib.dll`、`mscorrc.dll`、`msquic.dll`、`netstandard.dll`、`System.AppContext.dll`、`System.Buffers.dll`、`System.Collections.Concurrent.dll`、`System.Collections.dll`、`System.Collections.Immutable.dll`、`System.Collections.NonGeneric.dll`、`System.Collections.Specialized.dll`、`System.ComponentModel.Annotations.dll`、`System.ComponentModel.DataAnnotations.dll`、`System.ComponentModel.dll`、`System.ComponentModel.EventBasedAsync.dll`、`System.ComponentModel.Primitives.dll`、`System.ComponentModel.TypeConverter.dll`、`System.Configuration.dll`、`System.Console.dll`、`System.Core.dll`、`System.Data.Common.dll`、`System.Data.DataSetExtensions.dll`、`System.Data.dll`、`System.Diagnostics.Contracts.dll`、`System.Diagnostics.Debug.dll`、`System.Diagnostics.DiagnosticSource.dll`、`System.Diagnostics.FileVersionInfo.dll`、`System.Diagnostics.Process.dll`、`System.Diagnostics.StackTrace.dll`、`System.Diagnostics.TextWriterTraceListener.dll`、`System.Diagnostics.Tools.dll`、`System.Diagnostics.TraceSource.dll`、`System.Diagnostics.Tracing.dll`、`System.dll`、`System.Drawing.dll`、`System.Drawing.Primitives.dll`、`System.Dynamic.Runtime.dll`、`System.Formats.Asn1.dll`、`System.Formats.Tar.dll`、`System.Globalization.Calendars.dll`、`System.Globalization.dll`、`System.Globalization.Extensions.dll`、`System.IO.Compression.Brotli.dll`、`System.IO.Compression.dll`、`System.IO.Compression.FileSystem.dll`、`System.IO.Compression.Native.dll`、`System.IO.Compression.ZipFile.dll`、`System.IO.dll`、`System.IO.FileSystem.AccessControl.dll`、`System.IO.FileSystem.dll`、`System.IO.FileSystem.DriveInfo.dll`、`System.IO.FileSystem.Primitives.dll`、`System.IO.FileSystem.Watcher.dll`、`System.IO.IsolatedStorage.dll`、`System.IO.MemoryMappedFiles.dll`、`System.IO.Pipelines.dll`、`System.IO.Pipes.AccessControl.dll`、`System.IO.Pipes.dll`、`System.IO.UnmanagedMemoryStream.dll`、`System.Linq.AsyncEnumerable.dll`、`System.Linq.dll`、`System.Linq.Expressions.dll`、`System.Linq.Parallel.dll`、`System.Linq.Queryable.dll`、`System.Memory.dll`、`System.Net.dll`、`System.Net.Http.dll`、`System.Net.Http.Json.dll`、`System.Net.HttpListener.dll`、`System.Net.Mail.dll`、`System.Net.NameResolution.dll`、`System.Net.NetworkInformation.dll`、`System.Net.Ping.dll`、`System.Net.Primitives.dll`、`System.Net.Quic.dll`、`System.Net.Requests.dll`、`System.Net.Security.dll`、`System.Net.ServerSentEvents.dll`、`System.Net.ServicePoint.dll`、`System.Net.Sockets.dll`、`System.Net.WebClient.dll`、`System.Net.WebHeaderCollection.dll`、`System.Net.WebProxy.dll`、`System.Net.WebSockets.Client.dll`、`System.Net.WebSockets.dll`、`System.Numerics.dll`、`System.Numerics.Vectors.dll`、`System.ObjectModel.dll`、`System.Private.CoreLib.dll`、`System.Private.DataContractSerialization.dll`、`System.Private.Uri.dll`、`System.Private.Xml.dll`、`System.Private.Xml.Linq.dll`、`System.Reflection.DispatchProxy.dll`、`System.Reflection.dll`、`System.Reflection.Emit.dll`、`System.Reflection.Emit.ILGeneration.dll`、`System.Reflection.Emit.Lightweight.dll`、`System.Reflection.Extensions.dll`、`System.Reflection.Metadata.dll`、`System.Reflection.Primitives.dll`、`System.Reflection.TypeExtensions.dll`、`System.Resources.Reader.dll`、`System.Resources.ResourceManager.dll`、`System.Resources.Writer.dll`、`System.Runtime.CompilerServices.Unsafe.dll`、`System.Runtime.CompilerServices.VisualC.dll`、`System.Runtime.dll`、`System.Runtime.Extensions.dll`、`System.Runtime.Handles.dll`、`System.Runtime.InteropServices.dll`、`System.Runtime.InteropServices.JavaScript.dll`、`System.Runtime.InteropServices.RuntimeInformation.dll`、`System.Runtime.Intrinsics.dll`、`System.Runtime.Loader.dll`、`System.Runtime.Numerics.dll`、`System.Runtime.Serialization.dll`、`System.Runtime.Serialization.Formatters.dll`、`System.Runtime.Serialization.Json.dll`、`System.Runtime.Serialization.Primitives.dll`、`System.Runtime.Serialization.Xml.dll`、`System.Security.AccessControl.dll`、`System.Security.Claims.dll`、`System.Security.Cryptography.Algorithms.dll`、`System.Security.Cryptography.Cng.dll`、`System.Security.Cryptography.Csp.dll`、`System.Security.Cryptography.dll`、`System.Security.Cryptography.Encoding.dll`、`System.Security.Cryptography.OpenSsl.dll`、`System.Security.Cryptography.Primitives.dll`、`System.Security.Cryptography.X509Certificates.dll`、`System.Security.dll`、`System.Security.Principal.dll`、`System.Security.Principal.Windows.dll`、`System.Security.SecureString.dll`、`System.ServiceModel.Web.dll`、`System.ServiceProcess.dll`、`System.Text.Encoding.CodePages.dll`、`System.Text.Encoding.dll`、`System.Text.Encoding.Extensions.dll`、`System.Text.Encodings.Web.dll`、`System.Text.Json.dll`、`System.Text.RegularExpressions.dll`、`System.Threading.AccessControl.dll`、`System.Threading.Channels.dll`、`System.Threading.dll`、`System.Threading.Overlapped.dll`、`System.Threading.Tasks.Dataflow.dll`、`System.Threading.Tasks.dll`、`System.Threading.Tasks.Extensions.dll`、`System.Threading.Tasks.Parallel.dll`、`System.Threading.Thread.dll`、`System.Threading.ThreadPool.dll`、`System.Threading.Timer.dll`、`System.Transactions.dll`、`System.Transactions.Local.dll`、`System.ValueTuple.dll`、`System.Web.dll`、`System.Web.HttpUtility.dll`、`System.Windows.dll`、`System.Xml.dll`、`System.Xml.Linq.dll`、`System.Xml.ReaderWriter.dll`、`System.Xml.Serialization.dll`、`System.Xml.XDocument.dll`、`System.Xml.XmlDocument.dll`、`System.Xml.XmlSerializer.dll`、`System.Xml.XPath.dll`、`System.Xml.XPath.XDocument.dll`
- WPF 运行时（53，`runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.10`）：`Accessibility.dll`、`D3DCompiler_47_cor3.dll`、`DirectWriteForwarder.dll`、`Microsoft.Win32.Registry.AccessControl.dll`、`Microsoft.Win32.SystemEvents.dll`、`PenImc_cor3.dll`、`PresentationCore.dll`、`PresentationFramework-SystemCore.dll`、`PresentationFramework-SystemData.dll`、`PresentationFramework-SystemDrawing.dll`、`PresentationFramework-SystemXml.dll`、`PresentationFramework-SystemXmlLinq.dll`、`PresentationFramework.Aero.dll`、`PresentationFramework.Aero2.dll`、`PresentationFramework.AeroLite.dll`、`PresentationFramework.Classic.dll`、`PresentationFramework.dll`、`PresentationFramework.Fluent.dll`、`PresentationFramework.Luna.dll`、`PresentationFramework.Royale.dll`、`PresentationNative_cor3.dll`、`PresentationUI.dll`、`ReachFramework.dll`、`System.CodeDom.dll`、`System.Configuration.ConfigurationManager.dll`、`System.Diagnostics.EventLog.dll`、`System.Diagnostics.EventLog.Messages.dll`、`System.Diagnostics.PerformanceCounter.dll`、`System.DirectoryServices.dll`、`System.Drawing.Common.dll`、`System.Formats.Nrbf.dll`、`System.IO.Packaging.dll`、`System.Printing.dll`、`System.Private.Windows.Core.dll`、`System.Private.Windows.GdiPlus.dll`、`System.Resources.Extensions.dll`、`System.Security.Cryptography.Pkcs.dll`、`System.Security.Cryptography.ProtectedData.dll`、`System.Security.Cryptography.Xml.dll`、`System.Security.Permissions.dll`、`System.Windows.Controls.Ribbon.dll`、`System.Windows.Extensions.dll`、`System.Windows.Input.Manipulations.dll`、`System.Windows.Presentation.dll`、`System.Windows.Primitives.dll`、`System.Xaml.dll`、`UIAutomationClient.dll`、`UIAutomationClientSideProviders.dll`、`UIAutomationProvider.dll`、`UIAutomationTypes.dll`、`vcruntime140_cor3.dll`、`WindowsBase.dll`、`wpfgfx_cor3.dll`
- 语言资源（13 个目录 × 12 个，共 156）：目录 `cs`、`de`、`es`、`fr`、`it`、`ja`、`ko`、`pl`、`pt-BR`、`ru`、`tr`、`zh-Hans`、`zh-Hant`，每个目录下 `PresentationCore.resources.dll`、`PresentationFramework.resources.dll`、`PresentationUI.resources.dll`、`ReachFramework.resources.dll`、`System.Windows.Controls.Ribbon.resources.dll`、`System.Windows.Input.Manipulations.resources.dll`、`System.Xaml.resources.dll`、`UIAutomationClient.resources.dll`、`UIAutomationClientSideProviders.resources.dll`、`UIAutomationProvider.resources.dll`、`UIAutomationTypes.resources.dll`、`WindowsBase.resources.dll`
