# TASK-04 运行记录（EV-003）

- 日期：2026-11-09
- 工作区：`E:\Project\DNF\DNF-JP-86-Server-gate`，分支 `feature/304-gate-api`，HEAD `2acaa00e3` + 本单元未提交改动
- Host：`dotnet build Server/86JP.Server.slnx` 的 Debug 产物 `Server/src/Dfo.Server.Host/bin/Debug/net10.0/Dfo.Server.Host.dll`（构建 0 警告 0 错误）
- PVF：`E:/Project/DNF/DNFClient-A21-protocol/Script.pvf`（只读）
- token：两个工具都在运行时为每个 Host 随机生成，只经子进程环境变量 `LauncherAuth__GateToken` 传入；命令行中不出现 token，下列命令无需脱敏。
- 原始产物（Host 全量日志、帧归档、outbound-frames）留在会话临时目录，不入库；这里只保留摘要。

## WireSmoke

```
python Tool/WireSmoke/capture.py task04 <scratchpad>/raw/wiresmoke --pvf E:/Project/DNF/DNFClient-A21-protocol/Script.pvf
```

退出码 **1**（耗时约 60 秒）。

- entry 轮完整通过：gate status 200 → register 201 → login 200 → 建角 → 再次 login 200 → 选角，抓到 201 帧选角批次（`wiresmoke/entry-probe-task04.log`）。
- accept 轮：gate status/register/login 全部成功，连上 Game 端口并建角、接任务 1016 与 101 成功；脚本最后一项断言"重复接 1016 应幂等成功"失败，服务端返回拒绝 `00 12`（refused(AlreadyActive)）。见 `wiresmoke/quest-accept-task04.txt` 与 `wiresmoke/host-accept-key-lines.txt` 第 290 行。
- 该失败与 gate 无关，属基线问题，详见 TASK-04 的 `## Blocker`。

关键日志行：

| 文件 | 内容 |
|---|---|
| `wiresmoke/host-entry-key-lines.txt` | 原日志第 244 行 status 200、258 行 register 201、270/284 行 login 200、272 行 Game 建角 |
| `wiresmoke/host-accept-key-lines.txt` | 原日志第 244 行 status 200、258 行 register 201、270/284 行 login 200、272 行 Game 建角、286/288 行接任务成功、290 行重复接取被拒 |
| `wiresmoke/console.txt` | 工具控制台输出（含失败原因） |
| `wiresmoke/create-*-task04.txt` | Game 登录应答与建角应答 |

本单元第一次运行（修端口前）失败于 Game listener 绑定：WireSmoke 只把三个 Game 端口中的前两个移到空闲端口，第三个仍是 appsettings 的 10100，而该端口已被本机既有进程（PID 53252）占用，Host 的 `IGameTcpService` 报 `SocketException (10048)`，三个 Game 端口都未监听。随后在本单元内让 WireSmoke 把第三个端口也移走（与 GameplayLoad 的做法一致），上面是修正后的运行。

## GameplayLoad

```
dotnet run --project Tool/GameplayLoad --no-build -- outbound --out <scratchpad>/raw/gameplayload --host Server/src/Dfo.Server.Host/bin/Debug/net10.0/Dfo.Server.Host.dll --pvf E:/Project/DNF/DNFClient-A21-protocol/Script.pvf
```

退出码 **0**（耗时约 10 秒），`outbound.md` 无错误条目。

- `outbound` 子命令经过 gate：status 200 后，三个账号各 register 201、login 200，再连 Game 端口建角、选角、组队入地下城。
- `--host` 显式指向 Debug 产物：工具默认找 Release 产物，而计划要求使用本分支的 Debug 构建。

关键日志行：

| 文件 | 内容 |
|---|---|
| `gameplayload/host-key-lines.txt` | 原日志第 122 行 status 200；131/146/160 行 register 201；137/152/166 行 login 200；138/139/153/167 行 Game 建角 |
| `gameplayload/outbound-head.md` | 输出表前 40 行（solo/leader/member 各步骤出站字节） |
| `gameplayload/console.txt` | 工具控制台输出 |

## 进程清理

两个工具在结束时自行结束各自启动的 Host。运行后用 `Get-CimInstance Win32_Process`
查询命令行含 `Dfo.Server.Host` 的 dotnet 进程，结果为空，没有残留；未结束任何既有进程。

## token 泄露检查

见 `token-check.md`。
