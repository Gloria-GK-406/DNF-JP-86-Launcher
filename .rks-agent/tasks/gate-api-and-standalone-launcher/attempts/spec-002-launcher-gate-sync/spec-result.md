---
kind: rks-spec-result
outcome: completed
terminal_stage: verification
---

# Spec Result：启动器仓同步 gate 约定（spec-002）

## 已交付

启动器仓 `task/gate-api-and-standalone-launcher` 分支上的提交：`b2fe5e0`（实现）、`d18ebee`（评审修正）。具体内容如下：

- `GameServerRoutes.Status` 改为 `api/gate/v1/status`，Contracts 的注释同步改为 gate 口径。
- 网关对服务端 status 的分类：
  - 401、429 判为 token 被拒，原因分别注明；
  - 404 判为未启用 gate 接口或地址不对；
  - 503 判为服务端未就绪，后台绑定时返回新错误码 `server_not_ready`；
  - 其他状态码沿用原来的 `http N`。
- mock 服务端：
  - 路径改为 gate；
  - 新增 `RateLimited`、`NotReady`、`GateDisabled` 三种模式；
  - `NotReady` 与服务端一致，先认证再返回 503。
- 测试同步旧夹具，并新增各分类、超时、5xx、mock 新模式的用例。
- 文档：
  - `Document/GameServer-Interface.md` 改写为 gate 约定；
  - 设计稿（第 3、4.3、11、13、14.1 节相关段落）、e2e 文档、后台原型同步更新；
  - 旧版运行手册标注为已失效。
- `Tool/e2e/lib/E2eApi.ps1` 的 mock 模式集合同步更新。

## 验证

- 完成验证：`verification/completion-evidence.md`。
- 评审：`reviews/change-review.md`，第 2 轮 approved。

## 遗留

- 网关 token 失效、到下次轮询之前，转发的登录可能收到 401 `unauthorized` 或 429。联网版只单独提示 `invalid_credentials`，其他情况玩家看到的是通用错误。这是 Spec 中有意保留的现状。
- mock 的 `RateLimited` 模式对正确 token 也返回 429，而真实服务端会放行正确 token。这是 mock 的简化，用来模拟网关持有旧 token 的情况，不影响网关的分类。

## 仓库结果

- 改动路径：
  - `Launcher/Dfo.Launcher.Contracts`、`Dfo.Launcher.Gateway`、`Dfo.Launcher.Mocks`，以及对应测试；
  - `Tool/e2e/lib/E2eApi.ps1`；
  - `Document/`。
- Spec 基线：`8b53086`（激活本行的 map 提交）。
- 回滚：不适用（completed）。
