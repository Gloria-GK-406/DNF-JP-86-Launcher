---
kind: rks-task-contract-review
contract_path: E:\Project\DNF\DNF-JP-86-Launcher\.rks-agent\tasks\launcher-gateway-update-loop\TaskContract.md
contract_revision: 2
reviewer: Claude Opus 5.5（claude-opus-5-5），独立评审子代理，未参与本契约的建模、意图对齐与路由选择；revision 1 也是由同一评审者评审
selection_basis: 用户与项目策略未要求最强评审者；按任务风险（新建多个项目、自更新与签名校验、本地 e2e，无生产或外部副作用）选一个称职的独立评审者
verdict: approved
---

# TaskContract 评审：launcher-gateway-update-loop（revision 2）

本文覆盖 revision 1 的评审（当时结论为 `changes_required`，阻塞问题 B1）。revision 2 改了 Scope In、Root Intent Coverage、Constraints、Success Conditions 和 Assumptions，属于实质修订，因此按技能流程从头复审：重新读契约全文，并对照权威来源。

## 权威来源集合

1. 用户原始请求（2026-11-08，控制方逐字提供）。
2. 对齐回答两条："页面也一起做"；"你来先写一个e2e实际验收流程，然后你手动驱动？或者脚本驱动也行。只要能确定功能可用即可。"
3. 背景：用户此前把网关称为"启动器要配一个简单的服务端项目"，第一步的"服务端的代码"指网关。
4. `Document/LauncherV2-Design.md`（第 4–13 节；第 13 节为用户已定决定）。
5. `Document/prototype/gateway-admin.html`。
6. 仓库 `AGENTS.md`、`README.md`，工作区 `E:\Project\DNF\AGENTS.md`。
7. 用户反馈记忆 `ui-no-filler-text.md`。

仓库现状：分支 `claude/project-thread-550fso`，HEAD `2ab06c0`，与契约一致。现有 `LauncherApiClient` 调用 `api/launcher/v1/{bootstrap,register,login}`；界面里已经有"暂停"主按钮状态和"下载限速"设置项的占位。

## 意图处置核对

| 意图 | 处置 | 结论 |
|---|---|---|
| RI-1 网关服务 | in_scope | 成立 |
| RI-2 假定游戏服务端 API 与负载 | in_scope | 成立。SC-4 已写明注册/登录转发沿用现有 v1 的请求与响应形状 |
| RI-3 游戏服务端侧实现留待后续 | not_applicable | 成立，依据是源请求原话 |
| RI-4 运营后台真实页面 | in_scope | 成立 |
| RI-5 游戏文件更新 | in_scope | 成立，下载行为已由 RI-20、SC-6 补全 |
| RI-6 自身更新 | in_scope | 成立 |
| RI-7 pvf 检查 | in_scope | 成立 |
| RI-8 通信闭环 | in_scope | 成立 |
| RI-9 mock CDN、mock 游戏服务端 | in_scope | 成立 |
| RI-10 书面 e2e 并实际驱动 | in_scope | 成立 |
| RI-11 第 13 节已定决定 | in_scope | 成立 |
| RI-12 发布工具 | in_scope | 成立 |
| RI-13 上传真实 CDN | not_applicable | 证据成立 |
| RI-14 tag CI 与生产私钥 | not_applicable | 证据成立；测试密钥被误当信任根的风险已由约束覆盖 |
| RI-15 保存密码方案 | not_applicable | 证据成立 |
| RI-16 二进制差分 | not_applicable | 证据成立 |
| RI-17 资讯区改为"公告 / 活动" | in_scope | 成立 |
| RI-18 仓库政策 | in_scope | 成立 |
| RI-19 界面不放解释文字 | in_scope | 成立 |
| RI-20 下载行为与路径防护 | in_scope | 成立，SC-6 有可观测的验收条件 |

没有重复、缺失或 `unresolved` 的意图行，也没有无效的 `preserved_upstream`。表中 RI-20 排在 RI-19 前面，只是顺序问题，不影响结论。

## Scope Out 交叉核对

Scope Out 共 6 条，每条都有处置和证据：游戏服务端仓实现、真实 CDN、tag CI 与生产私钥、保存密码、二进制差分、推送/PR/合并。没有发现借 Scope Out 排除用户要求的情况。revision 1 的 B1 是 Scope In 里漏写，不是 Scope Out 排除，已通过 RI-20、扩写的 Scope In 启动器条目和 SC-6 解决。

## revision 1 意见的处理情况

- B1（阻塞）：已解决。SC-6 现在覆盖并发下载、断点续传、暂停与继续（接上现有按钮）、限速（接上现有设置）、失败重试、路径防护（拒绝 `..`、绝对路径和落在 protect 内的路径）以及没有 `installed.json` 时提示修复，证据为自动化测试和 e2e 记录。
- R1、R2、R3、R4、R5：都已采纳。R3 写进了 Constraints；R4 写进了 Assumptions，作为测试环境偏差记入设计稿。HTTPS 要求出自第 10 节，不属于第 13 节的已定决定，所以记为偏差即可，不需要先问用户。
- R6：未写进契约，理由是取证方式由下游决定。R6 本来就不阻塞，这个处置可以接受。
- R7：Authorization 保持不变，本地检查点提交属于间接授权，在当前任务分支上可以接受。

## 剩余提醒（不阻塞）

- SC-9、SC-10 需要驱动真实桌面界面时，可能要用户临时批准桌面操作权限。这类需要用户参与的环节应由下游提前识别，避免任务卡在中途。
- 本评审是技术评审，不能替代需要用户做的决定。偏离第 13 节、推送/PR、修改其他仓库仍然要经过用户确认。

## 五维评估

| 维度 | 证据类型 | 证据 | 后果 |
|---|---|---|---|
| quality | proxy | 已对照源请求、对齐回答、设计稿和仓库现状逐条核对：20 条意图处置都成立；每条 SC 都可观测，并写明了证据形态；B1 的空档已补上 | 契约足以约束下游 Spec 的完整性，游戏文件更新与路径安全都有验收 |
| efficiency | proxy | SC 写的是要达到的结果，具体行为细节交给设计稿；revision 2 只改了几处，没有增加多余的机制 | 下游不用重新推导边界，可以直接进入路由 |
| cost | missing | 没有工作量或耗时数据；从范围推断体量大（新建 Bootstrapper、Contracts、Updates、Gateway、ReleaseTool 和后台页面，外加真实进程 e2e） | 本评审无法判断成本；需要在规划阶段估算，并控制 e2e 的取证方式 |
| cognitive burden | proxy | 契约约 125 行，引用设计稿节号而不复述；SC-6 变长了，但仍按功能列出 | 用户核对的负担适中 |
| actual human participation | observed（对齐回答、设计稿第 13 节的已定决定）/ proxy（契约本身） | 用户真实回答了两个对齐问题，并在设计稿中逐条裁定过；这两条回答由控制方逐字提供，评审者没有直接看到原会话。revision 2 本身未见人工审阅 | 偏离第 13 节、推送/PR、修改其他仓库仍须用户确认；需要驱动真实界面时可能要用户临时授权 |

## 结论

`approved`。批准只针对 `contract_revision: 2` 和上面的契约路径；之后再对 Goal、Scope、Root Intent Coverage、Constraints、Success Conditions、Authorization 或 Assumptions 做实质修改，都需要重新评审。
