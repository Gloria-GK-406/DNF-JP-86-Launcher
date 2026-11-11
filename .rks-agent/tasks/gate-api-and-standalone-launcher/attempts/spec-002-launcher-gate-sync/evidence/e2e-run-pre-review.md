# spec-002 e2e 实测记录

- 时间：2026-11-09 13:10:53
- 启动器仓 HEAD：6ac9644（含未提交的 spec-002 改动）
- 命令：`Tool\e2e\Start-LocalEnvironment.ps1 -Clean`
- 环境启动：成功
- 网关 status：`ready`
- 后台服务端健康：`healthy`
- 经网关注册 `gate1967`：HTTP 201
- 经网关登录：HTTP 200，票据：有（32 位，已省略）
  - mock 收到 `/api/gate/v1/register`：201，authorizationValid=True
  - mock 收到 `/api/gate/v1/login`：200，authorizationValid=True

## mock 模式与网关判定
- mock `ratelimited`：health=`invalid`，原因=`token 被拒（429，失败次数过多）`
- mock `notready`：health=`invalid`，原因=`服务端未就绪（503）`
- mock `gatedisabled`：health=`invalid`，原因=`未启用 gate 接口或地址不对（404）`
- mock `unauthorized`：health=`invalid`，原因=`token 被拒（401）`
- 恢复 `healthy`：health=`healthy`
- 网关 status：`ready`

结论：通过
- 已运行 `Tool\e2e\Stop-LocalEnvironment.ps1`（只停止本环境记录并核实身份的进程）
