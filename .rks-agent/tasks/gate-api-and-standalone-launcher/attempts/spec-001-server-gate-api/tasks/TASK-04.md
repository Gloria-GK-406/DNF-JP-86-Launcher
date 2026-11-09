# TASK-04 — 迁移 GameplayLoad 与 WireSmoke，并实际运行

## Task Unit Contract

- Revision: 1
- Outcome and references：`Tool/GameplayLoad` 和 `Tool/WireSmoke`（含 README）改用 gate 端点，token 在运行时生成，经子进程环境变量交给 Host。两个工具都在本分支构建的 Host 上用真实 PVF 实际运行一次，运行记录脱敏保存。对应 Plan TASK-04，覆盖 Spec RQ-012（Tool 部分）和 AC-011。
- Owned boundary：
  - `Tool/GameplayLoad/`
  - `Tool/WireSmoke/`
  - 本子目录 `evidence/task-04/`
- Required checks：
  - `dotnet build Tool/GameplayLoad` 零警告。
  - `grep -rn "api/launcher" Tool/` 结果为空。
  - 两个工具各跑通一次，见第 3 步。
- Dependencies：TASK-03（已提交）。
- Result review：not-required。理由：
  - 改动只是两个工具的路径、请求头和就绪探针，边界清楚。
  - 实际运行要完成注册、登录、进入 Game 端口这一整条流程，任何错误都会让运行直接失败。
  - 运行记录本身就是证据。

## Detailed Plan

工作目录：`E:\Project\DNF\DNF-JP-86-Server-gate`。PVF：`E:/Project/DNF/DNFClient-A21-protocol/Script.pvf`，只读。

1. **GameplayLoad**（`HostProcess.cs`）
   - 生成 token：构造时用 `RandomNumberGenerator.GetBytes(32)` 生成 token（base64url，不少于 43 个字符）。
   - 传给 Host：写入子进程环境变量 `LauncherAuth__GateToken`，与现有的 `LauncherAuth__*` 写法一致，显式赋值以覆盖继承来的值。
   - 请求认证：`http` 客户端的 `DefaultRequestHeaders.Authorization` 设为 `Bearer <token>`。
   - 就绪探针：`WaitForBootstrapAsync` 改名为 `WaitForGateAsync`，改为轮询 `GET /api/gate/v1/status`，直到返回 200。
     - 200 以外的状态码：503 继续等；401 或 404 立即失败，错误信息带上状态码。
     - Kestrel 尚未开始监听时的 `HttpRequestException` 照旧重试。
   - 业务请求：register/login 改为 `/api/gate/v1/register`、`/login`。
   - 文案："launcher login" 一类文案可以保留原意，也可以改成 "gate login"。
2. **WireSmoke**（`capture.py`、`README.md`，以及同目录中其他引用旧路径的脚本，先 grep）
   - 生成 token：`token = secrets.token_urlsafe(32)`。
   - 传给 Host：写入 `env = dict(os.environ, …, LauncherAuth__GateToken=token)`。不要放进 `options`，因为 options 会拼进命令行，命令行在配置管线中又排在环境变量之后。
   - 请求认证：`request()` 增加 `Authorization: Bearer <token>` 头，路径前缀改为 `/api/gate/v1/`。
   - 就绪探针：改为 `status`。`urlopen` 遇到 503 会抛 `HTTPError`，捕获后继续等；遇到 401 或 404 时报错退出。
   - README：第 23 行一带的说明改为 gate 路径，并说明 token 由脚本自动生成，不需要配置。
3. **实际运行**
   - 先 `dotnet build Server/86JP.Server.slnx`，使用本分支的 Debug 产物。
   - **WireSmoke**：
     ```
     python Tool/WireSmoke/capture.py task04 <evidence 目录下的临时子目录> --pvf E:/Project/DNF/DNFClient-A21-protocol/Script.pvf
     ```
     参数与默认值以 `capture.py --help` 为准，并选最短的一种运行方式。产物和 Host 日志放在 `evidence/task-04/wiresmoke/`。
   - **GameplayLoad**：用 `outbound` 子命令，它最短，在空闲 Host 上即可运行；如果它不经过 register/login，改用 `run`，并把各时长参数调到最小。
     ```
     dotnet run --project Tool/GameplayLoad -- outbound --out <evidence/task-04/gameplayload> --pvf …
     ```
     确认运行中确实经过 gate 的 register/login，并连上了 Game 端口。
   - 端口一律由工具自己选空闲端口。不得使用 18080/18081，不得停止已有的 Host 进程。
   - 运行完成后，在 evidence 中搜索 token 值，确认没有出现。工具日志里不应输出 token，如果出现，就修正工具。
   - 把输出的大文件删减为摘要。只保留以下内容：命令行（token 已脱敏）、退出码，以及 Host 日志中 `/api/gate/v1/*` 请求与 Game 连接成功的几行。大型原始文件不入库。
4. **Result**：写清楚两条运行命令、退出码、关键日志行的位置，以及 `grep` 的结果。

## Blocker

执行轮次：第 1 轮（2026-11-09），服务端 worktree `E:\Project\DNF\DNF-JP-86-Server-gate`，HEAD `2acaa00e3` + 下列未提交改动。证据目录：`evidence/task-04/`（总览见 `runs.md`）。

### 不能完成的部分

Required check "两个工具各跑通一次"中，**WireSmoke 退出码为 1**。失败点不在 gate 迁移，而在 `Tool/WireSmoke/questprobe.py` 的最后一项断言：它要求"重复接取进行中的任务 1016 应幂等成功"，而当前服务端对重复接取返回拒绝 `00 12`（`refused(AlreadyActive)`）。

- 直接证据：`evidence/task-04/wiresmoke/quest-accept-task04.txt`（`accept 1016 a second time -> 00 12`、`RESULT: FAILED`）；`evidence/task-04/wiresmoke/host-accept-key-lines.txt` 原日志第 290 行。
- 属基线问题，理由：
  - 本分支相对 `origin/main`（`a60a0a400`）只改了 `Server/src/Dfo.Server.HttpApi/*` 与 `Server/src/Dfo.Server.GmWeb/{GmServerInfoEndpoints,GmWebModule}.cs`，没有触及任务接取代码。
  - 拒绝来自 `Server/src/Dfo.Server.Application/Quests/QuestAcceptanceDomainService.cs` 第 47–50 行：已携带的任务一律拒绝，源码注释引用 `protocol/game/client-to-server/0x001F.md`。该协议页第 178 行记载 2026-10-20 实机验证：重复请求 `refused(AlreadyActive)`、拒绝布局 `00 12`，客户端不再崩溃。
  - `questprobe.py` 的幂等成功期望来自更早的 `d305fa0dd`（2026-10-16），此后服务端行为已改为拒绝并经实机确认，而探针没有跟进。
- 受影响的验收：AC-011 的实质内容（经 gate 注册、登录并连上 Game 端口）在 WireSmoke 两轮中都已满足，见下文 Checks；受影响的只是"WireSmoke 整体退出码为 0"这一项。
- 需要的决定（二选一，由控制者裁定）：
  1. 作为 task-rework，在本单元内把 `questprobe.py` 的重复接取期望改为协议页记载的拒绝 `00 12`（文件在 Owned boundary 内，但改的是玩法断言语义，超出本单元"只改路径、请求头和就绪探针"的计划范围，所以没有擅自修改）；
  2. 接受 WireSmoke 的 gate 部分已满足 AC-011，把探针过期作为既有问题记入 spec-result 的遗留风险。

### 已完成的部分（供裁定参考）

**Changed**（均未提交）：
- `Tool/GameplayLoad/HostProcess.cs`：每个 Host 用 `RandomNumberGenerator.GetBytes(32)` 生成 base64url token（43 字符），写入子进程环境变量 `LauncherAuth__GateToken`，`HttpClient` 默认带 `Authorization: Bearer`；`WaitForBootstrapAsync` 改名为 `WaitForGateAsync`，轮询 `/api/gate/v1/status`：200 就绪，503 继续等，401/404 立即失败并带状态码，`HttpRequestException` 照旧重试；register/login 改为 `/api/gate/v1/*`，文案改为 "gate login"。
- `Tool/WireSmoke/capture.py`：用 `secrets.token_urlsafe(32)` 生成 token，只放进 Host 子进程的环境（`host_env`），不进 `options`/命令行，也不传给下游探针脚本；`request()` 带 Bearer 头，前缀改为 `/api/gate/v1/`；就绪探针改为 `status`，捕获 `HTTPError`，503 继续等，其他状态码报错退出。另外把第三个 Game 端口也移到空闲端口（见偏离）。
- `Tool/WireSmoke/README.md`：改为 gate 路径，说明 token 由脚本自动生成、经环境变量传入、无需配置；端口说明改为五个空闲端口。
- 同目录其他脚本（`wireclient.py`、`entryprobe.py`、`questprobe.py` 等）经 grep 不引用旧路径，未改动。

**偏离**：
- WireSmoke 原先只覆盖 `GamePorts:0/1`，第三个 Game 端口仍取 appsettings 默认的 10100。本机 10100 已被既有进程（PID 53252）占用，导致首轮运行中 Host 的 Game listener 绑定失败（`SocketException 10048`），三个 Game 端口都没有监听。这也是基线问题，但它挡在 gate 验证之前，而且修法与 GameplayLoad 已有做法完全一致（`GamePorts:2` 与 `Channel:Channels:2:*` 移到空闲端口）。改动在 Owned boundary 内，所以一并修正。如控制者不认可，可单独回退这几行。
- 原始产物放在会话临时目录，没有放进 evidence 下的临时子目录。evidence 只保留摘要，符合"大型原始文件不入库"的要求。
- GameplayLoad 显式传 `--host <Debug dll>`：工具默认找 Release 产物，而计划要求使用本分支的 Debug 构建。

**Checks**：
- `dotnet build Server/86JP.Server.slnx`：0 警告 0 错误。`dotnet build Tool/GameplayLoad`：0 警告 0 错误。
- `grep -rn "api/launcher" Tool/`：无输出（exit 1）。
- GameplayLoad：`dotnet run --project Tool/GameplayLoad --no-build -- outbound --out <scratchpad>/raw/gameplayload --host Server/src/Dfo.Server.Host/bin/Debug/net10.0/Dfo.Server.Host.dll --pvf E:/Project/DNF/DNFClient-A21-protocol/Script.pvf` → **exit 0**。关键行见 `evidence/task-04/gameplayload/host-key-lines.txt`：status 200（原第 122 行）、3 次 register 201（131/146/160）、3 次 login 200（137/152/166）、Game 建角（138/139/153/167）。
- WireSmoke：`python Tool/WireSmoke/capture.py task04 <scratchpad>/raw/wiresmoke --pvf E:/Project/DNF/DNFClient-A21-protocol/Script.pvf` → **exit 1**（原因见上）。entry 轮完整通过；两轮的关键行见 `evidence/task-04/wiresmoke/host-{entry,accept}-key-lines.txt`：status 200（244）、register 201（258）、login 200（270/284）、Game 建角（272）。
- 两条命令都不含 token，无需脱敏。
- token 泄露检查（`evidence/task-04/token-check.md`）：在 evidence 与全部原始产物中搜索 43 字符 base64url 串及 `Bearer|Authorization|GateToken`，均为 0 条。
- 进程：两个工具各自结束了自己启动的 Host。运行后查询命令行含 `Dfo.Server.Host` 的 dotnet 进程，结果为空。没有结束任何既有进程，没有使用 18080/18081。

## Controller Disposition

上面的 Blocker 由控制者裁定为**不阻塞本单元**，按 worker 给出的选项 2 处理：

- **AC-011 的判定依据**：要求两个工具经 gate 端点注册、登录并连上 Game 端口。两个工具的所有轮次都做到了，关键日志行见 `evidence/task-04/`。
- **WireSmoke 退出码为 1 的原因**：`questprobe.py` 仍期望"重复接取任务 1016 幂等成功"，但服务端在 2026-10-20 实机确认后已改为拒绝（`00 12`），探针没有跟着改。这是基线已有的问题，与 gate 无关。修正它等于改动玩法断言，超出本任务范围，不在此修，作为遗留风险记入 spec-result。
- **接受 WireSmoke 第三个 Game 端口改用空闲端口**：这是工具自身的修正，不做这一步工具就跑不起来。

## Result

- Outcome: done
- Changed：服务端提交 `f59643cf0`，改动 `Tool/GameplayLoad/HostProcess.cs`、`Tool/WireSmoke/capture.py`、`Tool/WireSmoke/README.md`。改动内容与偏离理由见上面的 Blocker 一节。
- Checks：
  - 两个工具都已构建，0 警告。
  - `grep -rn "api/launcher" Tool/` 无输出。
  - GameplayLoad 退出码 0；WireSmoke 的 gate 部分在两轮中都成功。
  - token 泄露检查结果为 0，见 `evidence/task-04/token-check.md`。
- Remaining：`Tool/WireSmoke/questprobe.py` 的幂等期望已经过期，需另行修正。
