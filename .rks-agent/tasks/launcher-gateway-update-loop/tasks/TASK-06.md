# TASK-06 — 运营后台页面

## Task Unit Contract

- Revision: 1
- Outcome and references：网关在 `/admin/` 提供的后台页面，由定稿原型 `Document/prototype/gateway-admin.html` 移植而来，数据全部来自 TASK-05 的管理 API。覆盖 RQ-017、RQ-061、AC-017；对应 Plan T-005、BD-006。
- Owned boundary：
  - `Launcher/Dfo.Launcher.Gateway/wwwroot/admin/**`
  - `Launcher/Dfo.Launcher.Gateway/` 中托管静态文件所需的少量改动，以及下文"网关小改"一节的几项：`UseDefaultFiles`、`UseStaticFiles`、`/admin` 路由
  - `Launcher/Dfo.Launcher.Gateway.Tests/**`：只加托管静态页的冒烟测试
  - 任务目录 `evidence/admin-ui/**`：截图与检查记录
- Required checks：
  - 解决方案构建通过，全部测试通过。
  - 在内置浏览器中对运行中的网关（配 mock 服务端与 mock CDN）逐项完成 AC-017 列出的操作，记录截图或 DOM 检查结果，控制台无错误。
- Dependencies：TASK-05
- Result review：required。页面交互（二次确认、只增流程、PVF 提示）是否符合定稿原型和第 4.6 节，自动化测试几乎查不出来，只能靠人看；而且用户对这套界面有很多具体要求。

## Detailed Plan

### 移植方式（BD-006）

把原型拆成 `index.html`、`admin.css`、`admin.js`，放在 `wwwroot/admin/` 下。视觉、布局、深浅色、导轨、面板、药丸开关和 tooltip 全部沿用原型。

需要删掉的内容：场景切换条、`SCENES`、全部示例数据、评审用的说明文字。

`admin.js` 用 `fetch` 调用 `/admin/api/*`；所有修改类请求，包括没有请求体的 `refresh`，都发送 `Content-Type: application/json`，没有内容时请求体发 `{}`，请求带 `credentials: 'same-origin'`：
- 返回 401 时切到登录视图；
- 返回 400 时把 `fieldErrors` 或 `message` 显示在对应字段旁边或 toast 里。

### 网关小改（来自 TASK-05 评审，先做）

1. `POST /admin/api/session` 加全局并发上限。用 ASP.NET 的 RateLimiter，并发数取 2，排队上限 8，超出返回 429。另加按远端 IP 的固定窗口，每分钟 10 次。
2. Data Protection 的密钥持久化到数据库同目录下的 `keys/` 目录，网关重启后会话不失效。
3. `reset-admin-password` 拒绝首尾带空白的密码，并给出提示。
4. `AdminVersionApiTests` 中签名无效的几个用例补上 `Assert.Empty(workspace.Cdn.Requests)` 断言。
5. 每项都要补测试或断言。

### 字段上限以规格为准

- 公告标题 ≤40 字、内容 ≤200 字（规格与设计稿），原型里的 60/300 不采用。
- 活动名称 ≤40、简介 ≤80，与 TASK-04 服务层一致。

### 登录视图

- 原型里没有登录页。按原型的视觉做一个最小登录卡片：只有密码输入框和"登录"按钮，不写导语。
- 顶栏的"退出登录"调用 `DELETE session`。
- 收到 `admin_not_initialized` 时显示固定的一行错误。

### 页面与接口对应

| 页面 | 数据来源与交互 |
|---|---|
| 概览 | `GET overview`。维护或 PVF 不一致时显示原型里的横幅，PVF 不一致横幅的数据来自 `GET server` 的 `pvfMatch` |
| 公告 | `GET notices`；"添加新公告"流程用 `POST`；删除先二次确认，再 `DELETE`；第 6 条及以后的行弱化 |
| 活动 | 看板，三列按当前时间与起止时间计算；创建和编辑用对话框，分别调 `POST`、`PUT`；删除先确认再 `DELETE` |
| 版本 | 两个标签，分别是游戏内容和启动器 |
| 服务端 | `GET server` |
| 操作记录 | `GET audit`，分页 |

版本页的添加流程分三步：
1. 选择本地的版本文件（`<input type=file>`，读成文本后调用 preview），展示预检结果与差异；
2. 填写更新内容（一个文本框，右侧预览）；
3. 勾选三项后添加，不在维护中时显示提醒；添加完成后弹出旧对象清单。

启动器版本没有三项勾选，流程与原型一致。

服务端页分两种状态：
- 未绑定：只显示绑定表单，调用 `POST server/bind`，四种结果对应的错误显示在表单内。
- 已绑定：
  - 面板标题为服务器名。
  - 标题旁显示开放或维护的文字；右侧是药丸开关，每次切换都弹出二次确认，确认后才调用 `PUT maintenance`。取消确认时开关保持原状。
  - 只读列表的行序按第 4.6 节。
  - PVF 一行显示 `serverPvf`。不一致时前面加警告图标，悬停提示三行：服务端 sha256、客户端版本号与 sha256、"PVF 不一致，请检查"。
  - 服务端不健康时，其余各项显示最后一次成功的值，并做弱化处理。
  - 底部有"刷新"（`POST server/refresh`）和"更换绑定"（回到绑定表单）。
  - 页面打开期间每 10 秒刷新一次。

### 网关接线

- 让 `/admin` 和 `/admin/` 返回 `index.html`，静态资源从 `wwwroot/admin` 提供。
- 不加 CDN 脚本，全部内联或本地化。原型如果引用了外部字体或脚本，改为本地资源或系统字体。

### 验证

1. 构建网关后，用临时目录作为数据库启动，并设置初始管理员密码（环境变量）；启动 mock 游戏服务端（独立进程）和 mock CDN，用发布工具生成两个内容版本和一个启动器版本。
2. 用内置浏览器（`mcp__Claude_Browser__*`）逐项完成：
   - 登录；
   - 绑定，包括先输错 token 再改对；
   - 维护开关：先取消二次确认，再确认切换；
   - 添加游戏版本（两个）和启动器版本；
   - 添加公告直到超过 5 条，再删除一条；
   - 创建、编辑、删除活动；
   - 把 mock 的 PVF 改成不一致，查看图标与悬停提示，并检查概览横幅；
   - 把 mock 切到 down，查看失联状态与弱化效果；
   - 查看操作记录；
   - 切换深浅色。
3. 每项都截图或做 DOM 检查，结果写入任务目录 `evidence/admin-ui/`，配一份简短记录 `checks.md`。
4. 读取控制台错误，结果应为无。

## Result

- **Outcome**：done。网关小改四项完成并补了测试；运营后台页面移植到 `wwwroot/admin/`，在内置浏览器里对运行中的网关（mock 服务端、mock CDN、发布工具生成的两个游戏版本和一个启动器版本）逐项检查完毕，记录见 `evidence/admin-ui/checks.md`（33 张截图）。
- **Changed**：
  - 网关小改：
    - `Admin/AdminLoginRateLimiting.cs`（新）：只作用于 `POST /admin/api/session` 的全局限流器，先按远端 IP 固定窗口（每分钟 10 次），再过全局并发（2 个、排队 8 个），超出返回 429 `too_many_requests`，有 `Retry-After` 时带上。`AdminErrorCodes` 增加 `TooManyRequests`。
    - `Admin/AdminDataProtection.cs`（新）：Data Protection 密钥存到数据库同目录的 `keys/`，应用名固定为 `Dfo.Launcher.Gateway`。
    - `Admin/AdminPasswordCommand.cs`：首尾带空白（含全角空格）的密码退出码 1，并提示 echo 管道的坑。
    - `GatewayServiceCollectionExtensions.cs`：注册以上两项。`Program.cs`：`UseRateLimiter()`、`UseAdminPage()`。
  - 静态托管：`Admin/AdminPage.cs`（新）：`UseDefaultFiles` + `UseStaticFiles`；`/admin` 由默认文件中间件 301 到 `/admin/`，再返回 `index.html`。静态文件带 `Cache-Control: no-cache`、`X-Frame-Options: DENY`、`nosniff`、`Referrer-Policy: no-referrer`，以及只允许同源脚本的 CSP。
  - 页面（新）：`wwwroot/admin/index.html`、`admin.css`、`admin.js`。
  - 测试（`Dfo.Launcher.Gateway.Tests`，296 → 311）：
    - `AdminHardeningTests.cs`（新）：按 IP 限流、非登录请求不受限、并发超出排队上限返回 429、首尾空白四种输入被拒、中间空格允许、重启后会话仍有效（`AdminSessionKeyPersistenceTests`）。
    - `AdminPageTests.cs`（新）：`/admin` 与 `/admin/` 返回页面和安全头；css、js 可下载且不引用外部地址；管理 API 仍返回 JSON，不存在的静态文件 404。
    - `AdminVersionApiTests.cs`：三个签名无效用例补 `Assert.Empty(workspace.Cdn.Requests)`。
    - `Infrastructure/GatewayTestHost.cs`：请求头 `X-Test-Remote-Ip` 可以覆盖远端 IP；新增 `PersistentDataProtection` 选项。
- **Why**（本地取舍，评审请重点看）：
  - **按用户的界面偏好删掉的原型文字**：各页导语（`.ph p`）；横幅、统计卡和确认框里的后果说明，例如"启动器无法登录""网关拒绝登录""会立即从所有启动器消失""发布后不能修改"；字段提示，例如"只在后台显示""留空表示即日起""轮播最多显示 5 个"；看板列的提示；添加版本第 3 步底部的操作顺序；添加后弹窗里的"接下来……"；示例 placeholder；以及"公告"统计卡下原型写的"启动器全部显示"（这句与规格"只显示最新 5 条"相反）。保留的只有操作、数据、错误信息和第 3 步"当前不是维护状态"的提醒。
  - **绑定只有一个按钮**：原型有"连接并验证"和"绑定"两个按钮，但管理 API 只有一个 `POST server/bind`，验证和绑定在同一次调用里完成。所以只放一个"绑定"按钮，四种结果都显示在表单内：字段校验错误显示在字段旁，`token_rejected`、`not_a_server`、`unreachable` 显示为 ✕ 一行。"更换绑定"不弹解除确认：它只回到预填了名称和地址的表单（可取消），真正替换要等新的绑定成功；API 也没有解除绑定。
  - **原型里有、但 API 不提供的东西不做**：版本详情的"下载版本文件"链接和"签名"一行；服务端页 detail 中"灰色为……最后一次成功时的值"这句解释，改成"最后成功 <时间>"这一数据。
  - **不健康时全部弱化**：原型里失联时 PVF 和在线人数显示"—"，这里按第 4.6 节与计划，显示最后一次成功时的值并弱化。PVF 警告图标仍按 `pvfMatch` 显示。
  - **sha256 显示全长**：原型用的是截断的示例值。PVF 悬停提示的最大宽度从 400px 放宽到 `min(640px, 100vw - 40px)`，否则三行会折成六行。
  - **预检结果的展示**：按网关的校验顺序（签名 → 结构 → 版本号 → CDN 或安装包）展示，通过的步骤打 ✓，失败的一步列出错误信息，后面的不显示，与网关"第一处失败就停止"一致。旧对象清单显示完整地址：上一版的 `objectBase` 加 `<sha 前两位>/<sha>`，可以复制。
  - **原型缺的样式与小功能**：原型的表格只有一行基础样式，补了表头、行、弱化行、选中行的样式；登录卡片沿用导轨的品牌条。另外，当前页记在 URL 的 hash 里（刷新后停在原页面）；外观选择存在 localStorage，读写都包了 try/catch；名称、简介也加了字数计数。字数按字素计数，与服务端按文本元素计数一致。
  - **限流的口径**：每分钟 10 次按所有登录请求计，不只计失败的。并发许可覆盖整个请求，包括 PBKDF2 和 1 秒失败延时，用来限制并发猜密码造成的 CPU 消耗。
  - **密钥不加密存放**：`keys/` 下的密钥没有配置 XML 加密器（启动时 Data Protection 会记一条警告）。它与数据库同目录，数据库里本来就存有服务端 token 和账号哈希，按同一目录权限保护；没有用 DPAPI，以免换运行账号后密钥失效。
- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx`：0 警告 0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：Launcher.Tests 79、Updates.Tests 254、Gateway.Tests 311，全部通过。
  - 变异检查：同时去掉 `AddAdminDataProtection()`、`UseRateLimiter()` 和首尾空白检查，新测试中有 7 个失败（限流 2 个、空白 4 个、会话持久化 1 个）。三处都已恢复，恢复后重新构建并跑全量测试。
  - 浏览器：AC-017 列出的各项都已检查，见 `evidence/admin-ui/checks.md`。新开的标签页正常浏览六个页面，控制台无输出；主检查标签页只有故意触发的 4 条 4xx 资源记录，没有脚本错误。
  - 注意：浏览器检查时网关跑的是变异测试留下的二进制（上面三项被临时关掉，页面不受影响）。恢复后用 curl 对新构建的网关补做了运行时复核：生成 `keys/`、重启后旧 Cookie 仍有效、第 11 次登录返回 429、首尾空白密码退出码 1。
  - 结束时网关、mock 服务端、mock CDN 进程都已停止，临时目录已删除；仓库里搜不到本次用过的密码和 token。
- **Remaining**：
  - 文件选择只验证了 `<input type=file>` 的 change 路径：内置浏览器无法操作系统文件对话框，用脚本放入 `File`。系统对话框和拖放没有在浏览器里实际点过。
  - 服务端失联时的 detail 来自网关（TASK-05），是 .NET 的英文异常信息（"An error occurred while sending the request."）。页面照原样显示，是否改成中文不在本单元范围。
  - 限流按 `RemoteIpAddress` 分区。部署在反向代理后面时，所有请求共用代理的 IP，需要配置 ForwardedHeaders（属于 T-009 的部署事项）。
  - 页面脚本没有自动化测试（仓库里没有 JS 测试设施），只靠这次浏览器检查和 Result review。
  - 需要人工评审的点：二次确认的文字删得是否过多（确认框目前只有标题和对象名）、单个"绑定"按钮、旧对象清单用完整地址。

### 快速评审

- 第 1 轮：approved，没有阻塞问题。核对了原型覆盖、文字删减、用户偏好、网关小改与 XSS。
- 提交前由主代理按评审建议返工，只改了 `admin.js`，`node --check` 通过：
  - 旧对象清单的地址：`objectBase` 缺少末尾 `/` 时也能正确拼接。
  - 概览页的 PVF 不一致横幅改为独立判断，不再被服务端不健康的横幅压住。
  - 更换绑定前弹出二次确认，标题为"更换绑定为 名称（地址）？"，不加说明文字。
- 浏览器复核放到 e2e（后台部分）中进行。
- "失联原因"显示 .NET 英文异常的问题，在 TASK-11 的网关侧修复。
