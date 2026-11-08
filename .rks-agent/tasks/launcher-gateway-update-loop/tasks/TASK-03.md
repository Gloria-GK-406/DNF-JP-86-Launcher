# TASK-03 — mock 游戏服务端、mock CDN 与假游戏程序

## Task Unit Contract

- Revision: 1
- Outcome and references: 可以在测试进程内托管、也可以作为独立进程运行的 mock 游戏服务端和 mock CDN，外加一个假 `DNF.exe`。覆盖 RQ-050、RQ-051、RQ-052，并为 AC-001、AC-011、AC-012、AC-034 和 e2e 提供基础设施。对应 Plan T-003、BD-004。
- Owned boundary：
  - `Launcher/Dfo.Launcher.Mocks/**`
  - `Launcher/Dfo.Launcher.FakeGame/**`
  - `Launcher/Dfo.Launcher.Updates.Tests/Mocks/**`
  - `Launcher/Dfo.Launcher.Updates.Tests/Dfo.Launcher.Updates.Tests.csproj`：只加项目引用
  - `DNF-JP-86-Launcher.slnx`
- Required checks: 解决方案构建通过、全部测试通过。
- Dependencies: TASK-01
- Result review: not-required。mock 只是测试基础设施，它的接口形状由 TASK-01 的模型和 `Document/GameServer-Interface.md` 约束；要是写错了，网关联调测试（TASK-04）和 e2e 会立刻失败，而 TASK-04 本身要做 result review。

## Detailed Plan

### `Dfo.Launcher.Mocks`

一个 net10.0 的 `Exe` 项目，同时供测试引用。加 `<FrameworkReference Include="Microsoft.AspNetCore.App" />`，引用 Contracts。

**`MockGameServer` 类**
- `static Task<MockGameServer> StartAsync(MockGameServerOptions options)` 用 Kestrel 监听 `http://127.0.0.1:<port>`，port 为 0 时随机分配。通过 `BaseUri` 属性暴露实际地址。实现 `IAsyncDisposable`。
- 选项：`Token`、`PvfSha256`、`Channel`（host/port，默认 `127.0.0.1:7001`）、`Launch`（默认 `a21`）、`Registration`（默认 true）、`Version`（默认 `mock`）。

接口以 `Document/GameServer-Interface.md` 为准：
- **`GET /internal/v1/status`**：校验 `Authorization: Bearer <token>`，不符时返回 401 和 `ApiError`。通过后按当前模式返回：
  - `healthy`：200，返回完整的合法 `GameServerStatus`，其中 `login` 为 `/api/launcher/v1`；
  - `unauthorized`：不论 token 是否正确，一律返回 401；
  - `invalid`：200，但内容不合法，例如缺 `pvfSha256`；
  - `down`：调用 `HttpContext.Abort()`，让对方看到连接失败。
- **`POST /api/launcher/v1/register`**：同样校验 Bearer token，不符时返回 401。账号存在内存里。成功返回 `{loginId}`；账号重复返回 409 `{code:"account_exists",message}`（错误码以 `Document/GameServer-Interface.md` 第 4 节为准）；参数为空返回 400 加 `fieldErrors`。
- **`POST /api/launcher/v1/login`**：同样校验 Bearer token。成功返回 `{mId, ticket, expiresAtUtc(+180s), channel}`；密码错误返回 401 `{code:"invalid_credentials",message}`。

运行时控制与请求记录：
- 用方法 `SetMode`、`SetPvf`、`SetRegistration`。
- 用 `Requests` 列表记录每次 register/login 调用的路径、loginId、`X-Forwarded-For`、Authorization 是否正确。
- 独立运行时还暴露 `POST /mock/control`，请求体为 `{mode?, pvfSha256?, registration?}`，以及 `GET /mock/requests`。这两个接口不要求 token，只供本地测试使用。

**`MockCdn` 类**
- `StartAsync(root, port)` 用 `UseStaticFiles` 托管目录，开启 `ServeUnknownFileTypes` 和 `application/octet-stream`，这样 Range 请求可用。
- 记录每个请求的路径、`Range` 头、状态码，供下载测试取证，可通过 `Requests` 读取。独立运行时还提供 `GET /mock/requests`。

**`Program`**
- `gameserver --port <p> --token <t> --pvf <sha256> [--channel-host --channel-port]`
- `cdn --port <p> --root <目录>`

两个子命令都启动后把实际地址打印到 stdout（`listening: http://127.0.0.1:xxxx`），然后运行到 Ctrl+C 为止。

### `Dfo.Launcher.FakeGame`

net10.0 控制台程序，`AssemblyName` 设为 `DNF`，这样输出 `DNF.exe`。启动时：
1. 在工作目录写 `fake-dnf-launch.json`，内容为 `{args:[...], commandLine, workingDirectory, startedAt, pid}`；
2. 然后每 200ms 检查一次工作目录下的 `fake-dnf.stop`，出现就删掉它并退出 0；被结束进程时直接退出。

它不依赖任何项目。

### 测试（`Updates.Tests/Mocks/`）

- 状态接口：没有 token、token 错误时返回 401；正确 token 时 healthy 返回合法内容，`GameServerStatusValidator` 判定为合法；`invalid` 模式被判定为不合法；`down` 模式下客户端得到 `HttpRequestException`。
- 先注册再登录成功，响应能用 TASK-01 的 `LoginResponse` 反序列化；重复注册返回 409；错误密码返回 401；请求被记录下来。
- CDN：带 Range 的请求返回 206 和对应字节；删除文件后返回 404；请求日志里有 Range 头。
- FakeGame：用 `Process.Start` 启动构建产物 `DNF.exe` 并带参数，断言 json 已写出且内容正确，写入 stop 文件后进程退出。这项测试可以通过 build output 路径找到 exe。

## Result

- **Outcome**：done。
- **Changed**：
  - 新增 `Launcher/Dfo.Launcher.Mocks/`：`MockGameServer`（状态 / 注册 / 登录，四种模式，`SetMode`/`SetPvf`/`SetRegistration`/`AddAccount`/`ClearRequests`，`Requests` 记录，可选 `/mock/control`、`/mock/requests`）、`MockCdn`（静态文件 + Range，请求记录，可选 `/mock/requests`）、`MockHost`（共用 Kestrel 宿主）、`FakeGameLocator`、`MockCli` 与 `Program`（`gameserver` / `cdn` 子命令）。
  - 新增 `Launcher/Dfo.Launcher.FakeGame/`：输出 `DNF.exe`，写 `fake-dnf-launch.json`，轮询 `fake-dnf.stop` 后退出 0。
  - 新增 `Launcher/Dfo.Launcher.Updates.Tests/Mocks/`：`MockGameServerTests`、`MockCdnTests`、`FakeGameTests`、`MockCliTests`、`TempDirectory`。
  - `Dfo.Launcher.Updates.Tests.csproj` 只加了对 Mocks 的项目引用；`DNF-JP-86-Launcher.slnx` 加入 Mocks 与 FakeGame。
- **Why**：
  - 找假游戏：Mocks 对 FakeGame 加 `ProjectReference`（`ReferenceOutputAssembly=false`、`Private=false`、`PrivateAssets=all`），保证先构建、不复制、不向测试项目传递；再在构建时调用 FakeGame 的 `GetTargetPath`，把实际输出路径写进 Mocks 的 `AssemblyMetadata`，由 `FakeGameLocator` 读取，不靠猜 bin 目录结构，Debug/Release 都对。测试用 `FakeGameLocator.CopyTo` 把输出复制到临时目录再运行，构建输出里的 `DNF.exe` 从不被锁。
  - 模式作用范围：`unauthorized` 与 `down` 同时作用于注册、登录（模拟换 token / 整机失联）；`invalid` 只影响状态接口；`/mock/*` 控制接口不受模式影响，否则 `down` 后无法切回。`down` 时的注册、登录也记一条，`StatusCode` 为 null。
  - `SetRegistration(false)` 只改状态接口报告的 `registration`，注册接口照常工作：接口约定第 4 节没有规定关闭注册时的错误码，服务端现有 v1 也没有，不在 mock 里编造。
  - 注册成功按约定返回 201；token 错误时的 401 响应体用 `{code:"unauthorized"}`（约定"响应体不作要求"）；请求体缺字段或为空返回 400 `invalid_request` 加 `fieldErrors`，JSON 非法返回 400 `invalid_request` 不带 `fieldErrors`。
  - 约定内接口用 `ContractJson.Options` 写出；`/mock/*` 用 Web 默认选项写出（保留 null 字段），因为 `ContractJson` 省略 null 后无法再用同一选项反序列化带可空构造参数的记录。
  - CDN 用 `PhysicalFileProvider(root, ExclusionFilters.None)`，点开头的目录与隐藏文件也照常提供。
  - 额外加了 `StatusRequestCount`、`AddAccount`、`MockCli` 参数测试，供 TASK-04 轮询与转发测试直接使用。
- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx`：0 警告 0 错误（Debug 与 Release 各一次）。
  - `dotnet test DNF-JP-86-Launcher.slnx`：Debug 连续两轮（每轮先 build 再 test）均为 79 + 240 全部通过；Release 一轮 79 + 240 全部通过。Updates.Tests 由 205 增至 240（新增 35 个）。
  - 独立进程手工冒烟：`Dfo.Launcher.Mocks.exe gameserver --port 0 …` 打印 `listening: http://127.0.0.1:xxxx`，状态接口返回合法 JSON，`POST /mock/control {"mode":"down"}` 后状态接口连接被重置（curl exit 56），`GET /mock/requests` 正常。
- **Remaining**：无。`mock CDN` 没有做失败注入与限速，TASK-05 若需要注入失败，可在自己的测试里包一层 handler 或再扩展 `MockCdn`。
