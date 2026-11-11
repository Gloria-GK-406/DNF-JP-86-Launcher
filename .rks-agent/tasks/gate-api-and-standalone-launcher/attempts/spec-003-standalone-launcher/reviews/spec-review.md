---
kind: rks-review
gate: spec-review
target: ../spec.md
target_revision: "第 2 版（针对挑战集修正后；frontmatter 绑定 TaskContract revision 2；未提交，sha256 2407e427…d231cba，mtime 2026-11-09 13:36；启动器仓 task/gate-api-and-standalone-launcher @32e6865）"
reviewer: 独立评审 subagent（Opus 5.5），未参与 Spec 写作与挑战生成
criteria: reviewing-work / references/spec.md
verdict: approved
---

# Spec 评审：spec-003 共享启动库与单机启动器（第 2 版）

```yaml
kind: rks-review
verdict: approved
```

## 依据与核对范围

- **治理依据**：
  - 同目录 `TaskContract.md`（revision 2）及 `task-contract-review.md`（approved）；
  - 根 `TaskContract.md`（revision 4）中的 SC-7、SC-8、Constraints、Assumptions；
  - 根 `multi-spec-map.md` 中的 Overall Direction（401、429 视为 token 错误，404 视为未启用，503 视为暂不可用）。
- **挑战集**：`reviews/spec-challenges.md`，共 CH-1～CH-5，针对第 1 版生成。
- **实际代码与资料**（直接读过）：
  - 联网版：
    - `Launching/GameLauncher.cs`：9 个类型，只依赖 `Contracts.Gateway`，与 RQ-001 所列一致；
    - `App.xaml.cs`：WebView2 目录在其中内联拼接为 `DfoLauncher\WebView2`；
    - `Hosting/SingleInstance.cs`：互斥体为 `Local\DfoLauncher-` 加 SHA256 前 32 位；激活已有窗口时按进程名查找，exe 改名后不会误激活联网版；
    - `Preferences/LauncherPreferencesStore.cs`：`Launcher.preferences.json`；
    - `Components/TopBar.razor`：`title="@Shell.ServerMessage"`；
    - `Components/ActionBar.razor`：齿轮菜单、"打开游戏目录"，以及服务器状态的标题、详情、重试格式；
    - `Shell/LauncherShell.cs`：`StatusRefreshInterval` 为 60 秒；`两次输入的密码不一致。`、`账号注册成功，请登录。`、`操作失败，请重试。` 都是现有文案；偏好在网络登录成功时写入 `Empty`。
  - Contracts：`GameServerRoutes.Status/RegisterPath/LoginPath`、`CredentialsRequest`、`LoginResponse`、`ApiError`、`ContractJson`、`GameServerStatusValidator` 都存在。
  - `Dfo.Launcher.Mocks/MockGameServer.cs`：具备 Unauthorized、RateLimited（429）、GateDisabled（404）、NotReady（503）、Down、Invalid 模式，也有 registration 开关。`Dfo.Launcher.FakeGame` 和 `Tool/e2e/launcher_cdp.py` 都存在。测试项目已有 bUnit 组件测试。
  - `Document/GameServer-Interface.md`：第 2、3.3、4 节。
  - `.gitignore`：只有 `Launcher.ini`、`preferences.json`。
  - 旧版单机（`git show main:`）：
    - `LauncherConfiguration.cs`：按第一个 `=` 分割；https 任意，http 仅 `localhost` 或回环 IP；拒绝 userinfo、query、fragment；
    - `LauncherViewModel.cs`：网络登录成功时按勾选保存或清空偏好；成功启动后进入 Launched 状态；旧版也有可视预览模式；
    - `MainWindow.xaml.cs`：`IsLaunched` 时关闭窗口。
  - 部署现场：
    - `DNFClient-OneKey`：304 个条目，带自包含运行时（`hostfxr.dll`、`coreclr.dll` 等）；
    - 其他客户端目录：框架依赖的旧启动器；
    - 用 OneKey 的 `Dfo.Launcher.deps.json` 解析出 240 个运行时、原生与资源文件名，与不含启动器运行时的游戏目录（`DNFClient-A21-upstream`）对比，除旧启动器自身的 `Dfo.Launcher.dll` 外没有同名文件。

## 结论摘要

第 2 版完整承接了子契约 SC-1～SC-8 与 Scope In/Out。每条 RQ 都有对应的 AC，SC 的证据要求都能在 AC 中找到落点：

| 子契约 SC | 对应 AC |
|---|---|
| SC-1 | AC-001 |
| SC-2 | AC-003 |
| SC-3 | AC-004、AC-005 |
| SC-4 | AC-005、AC-007 |
| SC-5 | AC-002、AC-006 |
| SC-6 | AC-002、AC-008 与 RQ-011 |
| SC-7 | AC-007 |
| SC-8 | AC-008 |

两条高风险挑战的修正都直接针对失败路径，而且没有过度扩张：

- CH-1：禁止代理；
- CH-2：自包含发布、删除旧文件、覆盖部署实测。

没有发现阻断性缺陷。下面的非阻断意见交给 Plan 阶段落实，其中 N-1 关系到 CH-1 的验收能否真正区分实现对错，Plan 评审时应核对。

## 挑战逐条判定

| ID | 原风险 | 本评审判定 | 修正是否充分、适度 |
|---|---|---|---|
| CH-1 | high | **confirmed**（原问题成立），已由第 2 版解决 | **充分、适度**。RQ-005 写定 `UseProxy = false`，同时覆盖环境变量代理和系统代理两条路径，是最小的修正。AC-004 增加了代理断言。断言方法本身有缺陷，可能空转，见 N-1，属于 Plan 层可以修正的验收手段问题，不影响要求本身。 |
| CH-2 | high | **confirmed**（OneKey 目录现状已核实），已由第 2 版解决 | **充分、适度**。<br>- 自包含发布消除了"同目录残留 `hostfxr.dll` 导致框架依赖程序找不到 .NET"的失败路径，与旧版单机的部署形态一致，不算新增负担。<br>- RQ-011 要求先删除旧文件，并列出文件名。本评审核对过：旧启动器文件与游戏文件没有重名，按 deps.json 列出的删除清单不会误删游戏文件。<br>- AC-007 的覆盖部署实测补上了原来在结构上发现不了问题的缺口。<br>- 没有要求单文件发布，也没有要求子目录部署，没有过度设计。 |
| CH-3 | low | **confirmed**，已解决 | **充分**。<br>- RQ-005 把 `ToString()` 列入禁止范围；AC-003 断言配置对象的 `ToString()` 不含 token。<br>- AC-004 覆盖"Shell 暴露给界面的全部文字属性"，`TopBar` 的 `title` 属性取自 `ServerMessage`，因此也在覆盖之内。<br>- RQ-011 写明了分发 token 的含义，与 gate 约定第 4 节（网关只在 ready 时转发，直连则绕过维护与 PVF 校验）一致。 |
| CH-4 | low | **confirmed**，已解决 | **基本充分**。<br>- RQ-006 新增"服务器异常"，"响应无效"与"不可达"在顶栏也能区分了。<br>- RQ-007 补齐了 404、500、3xx、网络失败、非 JSON 错误体的处理，并写明对注册同样适用；AC-005 也覆盖了注册遇到 token 错误、404、连接失败、500 的情况。<br>- 进度区的格式写明为"标题用胶囊文字，详情用提示"。<br>- 剩余的小歧义见 N-2、N-4。 |
| CH-5 | low | **confirmed**，大部分已解决；预览模式一条 **rejected** | **充分**。<br>- RQ-003 引入标识类型；AC-002 断言的就是组装点实际使用的那个类型，并要求代码检查确认没有内联拼接。<br>- AC-005 补上了配置错误时零请求、重试会重读配置、60 秒刷新（可控时钟）。<br>- AC-006 与 RQ-009 的排除清单逐项对应。<br>- 偏好清除时机写定为"网络登录成功时"，与新版、旧版都一致（旧版 `SubmitAsync` 也在登录成功后按勾选写入）。挑战中提到"取消勾选后直接关窗，密码仍留在磁盘"，这是新旧两版共有的既有行为，Spec 没有让它变得更糟。<br>- 关于"预览模式没有依据"：旧版单机本身就有可视预览（`ApplyVisualPreview`），新版也有 `--preview`，保留预览有功能对等的依据，所以这一点不成立。RQ-010 已补上"不读写真实文件、不取锁"。 |

## 非阻断意见（交给 Plan 落实）

### N-1：AC-004 的代理断言方法可能空转（关系到 CH-1）

`HttpClient.DefaultProxy` 在每个进程中只从环境变量初始化一次，第一次有 handler 用到默认代理时就固定下来。在同一个测试进程里，只要先有别的测试发过 HTTP 请求（例如 mock 服务端的测试），之后再设置 `HTTP_PROXY` 就不会生效。这时即使实现漏掉了 `UseProxy = false`，"代理收不到请求"的断言照样成立。

Plan 必须选用能区分实现对错的方法，任选其一：

- 对生产代码的 handler 工厂断言 `UseProxy == false`；
- 在测试中显式设置 `HttpClient.DefaultProxy = new WebProxy(记录用监听)`，结束后恢复；
- 在独立的子进程中设置环境变量后再运行。

AC-004 的主句"handler 配置为不使用代理"本身就可以判定，括号里的做法只是示例，所以本条不阻断。但 Plan 评审时应核对这一点。

### N-2：RQ-006 进度区的两处小歧义

- "并带重试"是否也适用于"就绪"状态？按联网版的格式，就绪状态没有重试。建议 Plan 按"非就绪状态才带重试"实现。
- 没有列出"检查中"状态。联网版的胶囊为 `正在连接服务器…`，进度区为 `正在连接服务器` 加不定进度条，按"格式沿用联网版"处理即可。
- 另外，联网版 ActionBar 中配置错误与不可达的标题分别是 `启动器配置有误`、`无法连接服务器`，而 Spec 明确规定"标题用胶囊文字"。实现应以 Spec 为准，不要照抄联网版的标题。

### N-3：AC-003 有几项小遗漏

RQ-004 中以下各项在 AC-003 里没有点名：

- fragment 被拒；
- 缺 `BaseUrl`、空值；
- 非 http(s) 的 scheme；
- 错误提示指出的是哪个键。

另外建议补一个"token 中含 `=`"的用例。服务端文档用 Base64 生成 token，可能以 `=` 结尾；键值应按第一个 `=` 分割，与旧版解析一致。这些都是测试清单层面的补充，Plan 中写入即可。

### N-4：RQ-007 对少数情况的处理与新版、gate 约定略有出入

- 400 `invalid_request` 而且不带 fieldErrors 时，按规则落入"其他"，显示通用文案。
- 500 `internal_error` 带 JSON 消息时，Spec 显示 `操作失败，请重试。`。新版对非凭据类失败显示的是 `login.Message ?? GenericFailure`，gate 约定第 4 节写的是"其他错误显示服务端给出的消息"。

Spec 的规则明确，也可以判定，不会导致泄露或误导，属于有意的取舍。但 RQ-007 开头写的是"沿用新版界面的流程与文案"，与这里的规定并不完全一致。如果作者希望与新版保持一致，可以改成"有消息就显示服务端消息，否则显示通用文案"。不阻断。

### N-5：RQ-011 的删除清单来源

建议文档的删除清单直接以旧版的 `Dfo.Launcher.deps.json` 为准，再加上 `Dfo.Launcher.*` 这 5 个文件和各语言资源子目录。本评审已核实，这份清单与游戏文件没有重名。还要写明，旧版的 `Launcher.ini` 需要改写为新格式（加 `Token`），不能原样保留。

## 文案与编造检查

- 新增文案共 5 条：
  - `token 错误`；
  - `Launcher.ini 中的 Token 与服务端不一致`；
  - `服务端未启用 gate 接口或地址不对`；
  - `服务器异常`；
  - `服务器响应无法识别`。

  这些都是子契约 SC-3 要求"各自显示不同"时必须定下的状态或错误文字，含义分别对应 gate 约定第 3.3 节的判定行。其中 404 那条的措辞直接取自约定。它们是可操作的错误详情，不属于页面导语或"状态旁解释"这类噪音。
- 其余文案都能在联网版 `LauncherShell` 中找到原文。
- `Launcher.ini.example` 不含 token 值，与约束一致。
- 没有发现编造的示例值。

## 安全、隔离、功能对齐

- **安全**：
  - Bearer 认证；不跟随 3xx；禁止代理；http 只允许回环。https 使用默认证书校验，Spec 没有放宽，也不需要另写。
  - token 不进入日志、异常、界面、`ToString`；示例文件和测试中的 token 都在运行时生成。
- **隔离**：
  - exe 名、互斥体、WebView2 目录、偏好文件名四项都与联网版不同，而且由同一个标识类型提供；
  - 引用只有 Contracts 和共享库；
  - `.gitignore` 加上 `*.preferences.json` 后，顺带补上了联网版 `Launcher.preferences.json` 原本没被忽略的缺口，仍在子契约 Scope In 之内；
  - 部署边界已写入文档要求。
- **功能对齐**：旧版的服务器状态、注册（确认密码）、登录、记住账号和密码、同目录 `DNF.exe`、启动后关窗、ini 地址规则，在 RQ-004、RQ-006～RQ-008 中都有对应。两步登录流程已按子契约的 Assumptions 留到联调时请用户确认。

## 残留风险（不阻断）

- 自包含发布会把运行时文件散放进游戏目录。这与旧版单机的部署形态相同，用户已经接受过。
- 两步登录流程改变了旧版用户的操作习惯，需要在联调时由用户确认（子契约已登记）。
