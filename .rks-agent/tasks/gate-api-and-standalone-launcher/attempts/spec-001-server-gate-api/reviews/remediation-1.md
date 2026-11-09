# 修复记录 1：change-challenges CH-1～CH-6

- 依据：`reviews/change-challenges.md`；控制者裁定六条都处理，修正尽量小。
- 工作区：`E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，基线 HEAD `70b6bf33b`。改动未提交、未推送。
- 生产代码（`Server/src`）未改；路由、中间件行为不变。

## CH-1：status 结果的调用方解读与端口暴露口径

- 处理：
  - `GateApi.md` 新增一节「调用方如何解读 status 结果」，表格按控制者给定的六行写入（200、401、429、404、503、连接失败或超时）。表下补一句：401 与 429 都只表示 token 失败，轮换后重新绑定之前会先 401、后 429，两者给同一种提示；重启加载 PVF 期间的 503 是暂时状态。
  - `GateApi.md` 新增一节「端口暴露」：网关和单机启动器都直连 LauncherAuth 监听端口；只用网关时，可以只对网关开放；有单机启动器直连时，按单机启动器所在的网络开放。
  - issue 正文源文件 `evidence/task-05/issue-304-body.md` 加入同样的表与口径（status 小节之后）。用 `gh issue edit 304 --repo Gloria-GK-406/DNF-JP-86-Server --body-file …` 重新提交，再用 `gh issue view 304 --json body -q .body` 回读，存为 `evidence/task-05/issue-304-body-after.md`。
- 改动文件：
  - `DNF-JP-86-Server-gate/Document/GateApi.md`
  - `evidence/task-05/issue-304-body.md`
  - `evidence/task-05/issue-304-body-after.md`（回读）
- 检查：回读正文与提交的源文件比较（统一换行、去首尾空白后），结果完全一致；两节标题都在。GitHub 上只执行了这一次 `issue edit`。

## CH-2：HTTPS 的做法与反向代理的影响

- 处理：`GateApi.md` 的 HTTPS 一节补两条，不改代码：
  - 启用 HTTPS：`LauncherAuth:ListenUrl` 写成 `https://` 地址，并配置 Kestrel 证书（ASP.NET Core 标准键 `Kestrel:Certificates:Default:Path`、`:Password`）；或者放在反向代理之后，由代理终止 TLS。
  - 放在反向代理之后时，限流按代理的 IP 计数；`X-Forwarded-For` 的最后一项是代理追加的地址。
- 依据：`Program.cs` 把应用配置整体替换为服务端配置管线，`HttpApiHostingExtensions` 用 `ConfigureWebHostDefaults` + `UseUrls`。按 ASP.NET Core 的默认行为，Kestrel 会从应用配置的 `Kestrel` 节读取证书。这一点未做实机 HTTPS 验证，置信度为 High。
- 改动文件：`Document/GateApi.md`
- 检查：只改文档，无需测试。

## CH-3：Kestrel 去掉头值首尾空白

- 处理：
  - `GateApi.md` 认证一节改为"token 部分原样比较；HTTP 服务器会去掉头值首尾的空白。"
  - 采用方案 (b)：
    - `GateAuthenticationTests` 中的枚举成员 `TrailingSpace` 改名为 `TrailingSpaceReachingTheMiddleware`，并加注释，说明它只覆盖中间件自身对原始值的解析；生产环境中，Kestrel 在中间件之前就去掉了尾随空白。
    - 在 `GateHttpHostTests` 新增 `Kestrel_strips_trailing_whitespace_so_the_right_token_still_passes`：真实 Kestrel Host，用原始 TCP socket 发送 `Authorization: Bearer <正确 token>` 后跟三个空格或一个制表符的请求，断言状态行为 `HTTP/1.1 200 OK`。用原始 socket 是为了避免客户端库改写头值。
  - 中间件代码未改。
- 改动文件：
  - `Server/tests/Dfo.Server.HttpApi.Tests/GateAuthenticationTests.cs`
  - `Server/tests/Dfo.Server.Host.Tests/GateHttpHostTests.cs`
  - `Document/GateApi.md`
- 检查：新增的两个用例（空格、制表符）都通过，与挑战者的黑盒探针结论一致。

## CH-4：方法不匹配返回 405

- 处理：
  - 先用测试确认行为，再写文档。在 `GateHttpHostTests` 中：
    - 新增 `On_the_gm_listener_a_gate_path_is_not_found_but_a_wrong_method_is_not_allowed`：在 GmWeb 端口上，`GET /api/gate/v1/login` 返回 405，`Allow` 含 `POST`；`POST /api/gate/v1/login` 返回 404。
    - 在 `Without_a_gate_token_the_gate_paths_are_not_found_and_the_host_warns` 末尾加断言：未配置 token 时，`GET /api/gate/v1/login` 返回 405，`Allow` 含 `POST`。
  - 两项都通过，行为得到确认后再写入 `GateApi.md`：
    - 端点一节：方法不匹配一律 405 并带 `Allow`，不认证、不计数，不受 token 配置和监听端口影响；GmWeb 端口上用正确方法访问返回 404。
    - 认证表中"未配置 token"一行限定为"用正确的方法访问"。
  - 路由行为未改。
- 改动文件：
  - `Server/tests/Dfo.Server.Host.Tests/GateHttpHostTests.cs`
  - `Document/GateApi.md`
- 检查：新用例与新增断言通过。

## CH-5：gate 配置无条件校验，以及发布包与冒烟的 token 防护

- 处理：
  - `GateApi.md` 配置一节补一句：gate 配置无论 LauncherAuth 是否启用都会校验，所以 token 等值不合法时，只开 GmWeb 的 Host 也会启动失败。token 小节补一句：发布脚本拒绝打包非空的 `LauncherAuth:GateToken`，发布冒烟不继承同名环境变量。
  - `Tool/Release/release.py` 的 `verify_runtime_content`：在拦截 GM 管理员初始口令的检查之后，加一条：`launcherauth:gatetoken` 存在、且不是空串或纯空白串时，抛出 `ValueError("LauncherAuth:GateToken must not ship")`。
    - 键经已有的 `flatten` 归一化（嵌套写法或冒号写法、任意大小写都能识别）。
    - 发布包本来就拒绝 `appsettings.json` 以外的 `appsettings.*.json`，所以只需检查 `appsettings.json`。
  - `smoke()`：冒烟子进程环境排除归一化后等于 `launcherauth:gatetoken` 的所有继承键（`__` 或 `:` 写法、任意大小写）。
  - `Tool/Release/test_gm_package.py`：
    - 新增 `test_gate_token_must_not_ship`：空串、纯空白、键不存在时放行；非空字符串、非字符串值时拒绝。三种写法（嵌套、扁平冒号、小写）都覆盖。
    - `test_smoke_overrides_all_inherited_configuration_aliases`：继承环境加入 `LauncherAuth__GateToken` 与 `launcherauth:gatetoken`，并断言子进程环境中没有该键。
  - 两个 Python 文件原为 CRLF。用脚本按 bytes 读写，只替换目标片段；改后两文件的 CRLF 数与 LF 数相等（354/354、170/170），换行符保持不变。
- 改动文件：
  - `Tool/Release/release.py`
  - `Tool/Release/test_gm_package.py`
  - `Document/GateApi.md`
- 检查：
  - `python -m unittest discover -s Tool/Release -p "test_*.py"`：16 个，OK。
  - 区分度：在 scratch 副本中，用 HEAD 版本的 `release.py` 跑新测试，`test_gate_token_must_not_ship` 的 6 个拒绝子用例和冒烟别名用例全部失败；换回修改后的版本则全部通过。

## CH-6：AC-001 子进程 harness

- 处理（`LauncherHttpHostStartupTests.cs`）：
  - `StartHost` 在设置 token 之前，先移除 `startInfo.Environment` 中所有归一化（`__` 换成 `:`，忽略大小写）后等于 `LauncherAuth:GateToken` 的键，然后照旧 `SetOrRemove("LauncherAuth__GateToken", …)`。
  - `EnvironmentSettingsFile` 在本进程第一次写文件前（`Lazy`，每个测试进程只执行一次），删除构建输出目录中匹配 `appsettings.GateTokenTest*.json` 的遗留文件。只在首次使用时清理，不会误删本进程正在使用的文件。
- 改动文件：`Server/tests/Dfo.Server.Host.Tests/LauncherHttpHostStartupTests.cs`
- 检查：
  - 遗留清理：在输出目录预置 `appsettings.GateTokenTestStaleLeftover.json`，跑完 `LauncherHttpHostStartupTests` 后该文件已不存在，目录中也没有残留。
  - 别名清除：父进程设置 `launcherauth:gatetoken=short`（小写、冒号写法、值不合法）。在这个环境下，`LauncherHttpHostStartupTests` 21 个全部通过。临时去掉移除循环后重新构建，同样的环境下 5 个失败。随后已按字节还原文件，并重新构建确认。
- 遗留（写入 spec-result）：测试进程被强行中断（超时、调试器停止、CI 取消）时，Host 测试的构建输出目录可能残留 `appsettings.GateTokenTest*.json`，其中含一次性随机 token。下一次测试进程首次使用时会清理，但在此之前文件会一直存在。这是对 RQ-012"不写入任何文件"的偏离；理由见该类注释（`ServerConfiguration` 从 `AppContext.BaseDirectory` 读取设置文件）。

## 收尾检查

| 检查 | 结果 |
|---|---|
| `dotnet build Server/86JP.Server.slnx` | 成功，0 个警告，0 个错误 |
| `dotnet test Server/tests/Dfo.Server.HttpApi.Tests` | 146 通过，0 失败 |
| `dotnet test Server/tests/Dfo.Server.Host.Tests` | 230 通过，14 跳过（PVF 等条件用例），0 失败 |
| `python -m unittest discover -s Tool/Release -p "test_*.py"` | 16 个，OK |

- 运行过程中没有停止任何已有的 `Dfo.Server.Host` 进程，没有使用 18080/18081 端口。测试拉起的子进程由测试自身结束。

## 偏离

- issue 正文除了加入表格与端口口径，还顺带改了两处已被证伪的约定，以免 spec-002 的同步输入自相矛盾：
  - "token 原样比较"后补"HTTP 服务器会去掉头值首尾的空白"（CH-3）；
  - 加一条"方法不匹配一律 405……GmWeb 端口上用正确方法访问返回 404"（CH-4）。
- `GateApi.md` 在 CH-1 表下多写了一句 401/429 在轮换期间的先后关系。这是对表格的说明，没有新增规则。
- CH-4 除了在 GmWeb 端口补用例，还在"未配置 token"用例里加了一条 405 断言，以固定文档中"不受 token 配置影响"这一半的说法。
