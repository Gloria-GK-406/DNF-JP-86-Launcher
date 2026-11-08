# 启动器 V2 设计方案：热更新、更新日志与新界面

> 状态：**已定稿**（2026-11-08）。界面布局以原型为准；UI 技术定为 Blazor Hybrid（见第 8.1 节）。
> 关联：服务端仓库 issue [#291](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/291)（CDN 热更新占位）。
> 界面原型：[prototype/launcher-v2.html](prototype/launcher-v2.html)（单文件，浏览器直接打开，顶部可切换各状态）。

## 1. 目标

1. **启动器自更新**：启动器能更新自己，且不再因"自身文件被占用"而失败。
2. **游戏内容热更新**：客户端资源（`ImagePacks2/*.NPK`、`Script.pvf`、补丁 DLL 等）从 CDN 增量下载、校验、应用。
3. **版本协调**：服务端知道自己需要哪个客户端内容版本，启动器在版本不符时阻止进入游戏，避免 PVF 不一致。
4. **更新日志与公告**：启动器内展示版本更新日志和活动公告，内容随发布一起上 CDN，不需要改启动器代码。
5. **新界面**：参考近年主流游戏启动器（米哈游 HoYoPlay、暴雪 Battle.net、Riot Client、WeGame 等）的布局，重做主界面。

不在本期范围：P2P 分发、二进制差分补丁（列为二期）、多游戏/多区服切换、启动器内商城。

## 2. 现状（main @ 91e0981）

| 项目 | 现状 |
|---|---|
| 技术栈 | .NET 10 WPF，framework-dependent 发布，需要 .NET 10 Desktop Runtime |
| 窗口 | 1120×630 无边框；左 2/3 主视觉图，右 1/3 登录表单 |
| 配置 | 同目录 `Launcher.ini`，只允许 `[Launcher] BaseUrl` |
| 服务端交互 | `GET api/launcher/v1/bootstrap`、`POST register`、`POST login`，拿到 mId+ticket 后拼 A21 35 槽参数启动 `DNF.exe` |
| 部署 | 启动器文件直接复制进游戏客户端目录，与 `DNF.exe` 同目录 |
| 状态机 | `ConfigError / Checking / Ready / Busy / Error / Launched` |
| 更新能力 | **无**。没有版本号概念、没有 manifest、没有自更新 |
| 已知遗留 | "保存密码"明文写在 `%LOCALAPPDATA%\DfoLauncher\preferences.json`，Runbook 已标注正式版须改 |

结论：没有可复用的更新逻辑，认证、A21 参数、配置解析和测试可以原样保留；窗口与 ViewModel 需要重做，并新增"更新"子系统。

## 3. 总体架构

```
游戏目录/
├─ DNF Launcher.exe          ← 引导器（Bootstrapper），极薄，几乎不更新
├─ launcher/
│  ├─ current.json           ← 指向当前启用的启动器版本
│  ├─ app-1.3.0/             ← 启动器主体（旧版本，保留一个用于回滚）
│  ├─ app-1.4.0/             ← 启动器主体（当前版本）
│  └─ staging/               ← 下载中的启动器包
├─ .dnfupdate/               ← 内容更新的暂存区、日志、本地文件索引
├─ DNF.exe / ImagePacks2/ / Script.pvf / ...   ← 游戏内容，由内容更新管理
└─ Launcher.ini
```

组件：

| 组件 | 职责 | 更新频率 |
|---|---|---|
| **引导器** `DNF Launcher.exe` | 读 `current.json`，启动对应 `app-x.y.z\Dfo.Launcher.exe` 后立即退出；检测 .NET 运行时缺失并提示。NativeAOT 发布，不依赖 .NET 运行时，约 2–3 MB | 极少 |
| **启动器主体** `Dfo.Launcher.exe` | UI、登录、内容更新、自更新下载、启动游戏 | 常规 |
| **发布工具** `Dfo.ReleaseTool`（新） | 从一个客户端目录生成 manifest、上传对象、签名 | CI 使用 |
| **CDN / 对象存储** | 托管 manifest、内容对象、启动器包、更新日志、公告 | — |
| **服务端 bootstrap**（服务端仓库改动） | 告诉启动器所需内容版本、最低启动器版本、manifest 地址 | 随服务端发布 |

## 4. 启动器自更新

### 4.1 方案选择

issue #291 提出的思路是"下载更新包 → 关闭启动器 → 由脚本替换文件 → 重新拉起"。它能用，但替换过程中途失败（杀毒软件锁文件、断电）会留下新旧混合的半成品，且需要额外的更新脚本进程。

本方案采用**版本化目录 + 引导器**（Squirrel / Velopack、Discord、VS Code 同类做法）：

- 新版本解压到**新的目录** `launcher/app-1.4.0/`，从不覆盖正在运行的文件，所以不存在占用问题。
- 切换版本只是原子地改写 `current.json`（写临时文件后 `File.Replace`）。
- 引导器在拉起主体后立即退出，所以主体可以随时更新引导器本身（引导器此时没有运行）。
- 旧版本目录保留一个，新版本启动失败时可回滚。

| 对比 | 脚本替换（#291 原思路） | 版本化目录（本方案） |
|---|---|---|
| 文件占用 | 需等进程退出 | 不涉及，不覆盖运行中文件 |
| 中途失败 | 可能半新半旧 | 指针没改就仍是旧版本 |
| 回滚 | 需额外备份 | 旧目录还在，改指针即可 |
| 额外进程 | 需要更新脚本/更新器 | 只需引导器（本来就要有一个固定入口） |
| 磁盘占用 | 1 份 | 2 份启动器（约 2×几十 MB，可接受） |

也评估过直接用 Velopack 库：它默认安装到 `%LocalAppData%`，而我们的启动器必须和 `DNF.exe` 在同一目录（A21 工作目录约束），定制成本不比自写低，所以只借鉴其目录模型，不引入依赖。

### 4.2 流程

```
启动器启动
  → 读 CDN launcher/stable.json（最新版本号、包地址、sha256、签名、最低版本）
  → 本地版本 ≥ 最新：结束
  → 后台下载 zip 到 launcher/staging/，校验 sha256 与签名
  → 解压到 launcher/app-1.4.0/（先解到 app-1.4.0.tmp 再改名）
  → 改写 current.json
  → UI 顶部提示"启动器 1.4.0 已就绪，重启完成更新"
      · 普通更新：用户点击或下次启动时生效，不打断正在进行的内容下载
      · 强制更新（本地版本 < minVersion）：阻止登录，只显示"立即重启"
  → 重启：主体退出前拉起引导器，引导器启动新版本
新版本首次启动成功（窗口显示 + 自检通过）后写 current.json 的 confirmed=true；
引导器发现上次启动的版本未 confirmed 且已连续失败 2 次，自动回退到 previous。
清理：保留 current 和 previous 两个目录，其余删除。
```

`current.json` 形状：

```json
{ "current": "1.4.0", "previous": "1.3.0", "confirmed": true }
```

## 5. 游戏内容热更新

### 5.1 CDN 目录结构

```
/{channel}/                       channel = stable | test
  release.json                    ← 唯一需要短缓存（≤60s）的文件，指向当前 manifest
  manifests/content-0.2.13.json   ← 不可变
  manifests/content-0.2.13.json.sig
  changelog.json                  ← 更新日志（见第 7 节）
  news.json                       ← 公告与活动
/objects/ab/cdef0123...           ← 内容寻址：按文件 sha256 存放，不可变，永久缓存
/launcher/stable.json
/launcher/Dfo.Launcher-1.4.0-win-x64.zip
```

内容寻址的好处：同一文件在多个版本间只存一份；对象地址不变，可以设置永久缓存；发布新版本只需上传变化的对象和一份新 manifest。

### 5.2 manifest 格式

```json
{
  "schema": 1,
  "version": "0.2.13",
  "channel": "stable",
  "createdAt": "2026-11-12T03:00:00Z",
  "minLauncher": "1.4.0",
  "objectBase": "../objects/",
  "files": [
    { "path": "Script.pvf", "size": 58312704, "sha256": "ab12…", "zsize": 21004311 },
    { "path": "ImagePacks2/sprite_character_swordman.NPK", "size": 412233101, "sha256": "9f0e…", "zsize": 401002233 },
    { "path": "DNF.exe", "size": 22118400, "sha256": "77c3…", "zsize": 9120044 }
  ],
  "deletes": ["ImagePacks2/old_unused.NPK"],
  "protect": ["Launcher.ini", "launcher/**", "screenshot/**", "*.ini.user"]
}
```

- `zsize` 表示对象以 zstd 压缩存放；DNF 的 NPK 已压缩，压缩率低时发布工具直接存原文件（不写 `zsize`）。
- `protect`：用户配置、截图、启动器目录永远不被内容更新覆盖或删除。
- `.sig` 为 Ed25519 签名，公钥编译进启动器。签名不过直接拒绝更新。

### 5.3 本地比对

- 本地索引 `.dnfupdate/index.json` 记录每个受管文件的 `size + mtime + sha256`。
- 启动时只比对 `size + mtime`，命中则复用索引中的 sha256，不重新计算（NPK 总量数 GB，全量哈希要几分钟）。
- 用户主动"校验并修复"时才全量计算 sha256。

### 5.4 下载与应用

1. 计算差异 → UI 显示"需下载 412 MB / 共 37 个文件"。
2. 4 路并发下载到 `.dnfupdate/staging/`，HTTP Range 断点续传，支持限速与暂停。
3. 每个文件下载完立即解压并校验 sha256，失败重试 3 次后报错。
4. 全部就绪后进入**应用阶段**：
   - 确认 `DNF.exe` 未运行（运行中则提示先关闭游戏）。
   - 写日志 `.dnfupdate/apply.journal`，逐个文件 `File.Move(staging → 目标, overwrite)`；同一卷上是改名操作，速度快。
   - 全部完成后更新 `index.json` 和 `.dnfupdate/version`，删除 journal。
5. 崩溃恢复：启动时发现 journal 存在 → 按 journal 继续完成剩余移动（staging 中文件都已校验过），而不是回滚。

### 5.5 版本协调（与服务端的约定）

服务端 PVF 必须和客户端 `Script.pvf` 一致，所以由服务端声明它需要的内容版本。扩展现有 bootstrap 响应（服务端仓库单独开 issue 实现）：

```json
{
  "status": "ready",
  "registrationEnabled": true,
  "content": { "channel": "stable", "required": "0.2.13" },
  "launcher": { "min": "1.4.0" }
}
```

- 本地内容版本 ≠ `required` → 必须先更新，"开始游戏"按钮变为"更新"。
- 发布顺序固定：**先上传 CDN（新 manifest 可被下载）→ 再发布服务端（required 切到新版本）**。反过来会出现"服务端要求的版本 CDN 上还没有"。
- 服务器维护时 bootstrap 返回 `maintenance`，启动器仍可下载更新，只是不能登录。这让玩家在维护期间预下载。

## 6. 发布流程

```
dotnet run --project Tool/Dfo.ReleaseTool -- content \
    --source D:\DNF\Client-0.2.13 --version 0.2.13 --channel test --upload
```

发布工具：扫描目录 → 计算 sha256 → 与已存在对象比对，只上传新对象 → 生成 manifest → 签名 → 上传 manifest → 最后更新 `release.json`。启动器发布走 launcher 仓库的 tag CI，产出 zip 与 `launcher/stable.json`。

签名私钥放 GitHub Actions secret，本地不保存。test 通道先验证，再用 `promote` 子命令把同一份 manifest 指向 stable，不重新打包。

## 7. 更新日志与公告

`changelog.json`（随内容/服务端/启动器发布追加，启动器只读）：

```json
{
  "entries": [
    {
      "version": "0.2.13",
      "date": "2026-11-12",
      "kind": "server",
      "title": "组队修正与掉落活动",
      "sections": [
        { "type": "new",   "items": ["掉落活动支持按地下城配置倍率"] },
        { "type": "fix",   "items": ["循环任务队员无法绑定任务进度", "队长离开后队伍状态未刷新"] }
      ]
    }
  ]
}
```

- `kind`：`client`（内容）/ `launcher` / `server`，界面上用标签区分。
- 文本支持有限 Markdown（粗体、链接），启动器渲染时不执行任何脚本。
- `news.json`：轮播图（图片走 objects 内容寻址）、公告列表、活动起止时间。过期条目启动器自动隐藏。
- 更新日志可以由服务端仓库 release 流程自动生成（从合并的 PR 标题），手工润色后发布，避免两处维护。

## 8. 界面设计

参考 HoYoPlay / Battle.net / Riot Client 的共同模式：

- **整窗主视觉**：主视觉图铺满整个窗口作为背景，不再左右分栏。
- **顶栏**：Logo（只显示"DNF"）、导航（首页 / 更新日志 / 设置）、服务器状态胶囊（只显示"服务器正常 / 维护中"，不显示在线人数）、窗口按钮。
- **左下资讯区**：轮播 + 公告/活动/更新三个标签的列表。两张卡片都用毛玻璃，轮播卡不放图片，只有标签、标题和摘要。
- **右侧账号卡**：未登录时为登录表单；登录后收起为头像卡片（账号名、上次登录时间、切换账号），不显示角色信息。
- **底部操作栏**：左侧是更新进度（进度条只在检查更新 / 下载中 / 安装中显示，其他状态隐藏）：版本、已下载/总量、速度、剩余时间、暂停。右侧是一个大主按钮，按钮文案随状态变化：`检查中…` / `更新` / `暂停` / `开始游戏` / `游戏运行中`。旁边小齿轮按钮放"校验并修复 / 打开游戏目录 / 查看日志"。
- **启动器自更新**以顶部横幅提示，不弹窗打断。
- **设置页**：下载限速、游戏启动后行为、校验并修复、版本信息。不提供游戏目录和更新通道设置（游戏目录固定为启动器所在目录；通道只由 `Launcher.ini` 配置，面向开发者）。
- 窗口尺寸 1280×720（16:9），支持系统 DPI 缩放。
- 背景图：原型使用 Neople 官方宣传图（放大 116% 并对齐左下，裁掉右上角官方 Logo）。该图有版权，对外发布前须替换为自有素材。

状态与主按钮对应：

| 状态 | 进度区 | 主按钮 |
|---|---|---|
| 检查更新 | 不确定进度条 | 检查中…（禁用） |
| 内容有更新 | 显示需下载大小 | 更新 |
| 下载中 | 进度、速度、剩余时间 | 暂停 |
| 应用中 | 不确定进度条 | 安装中…（禁用） |
| 就绪 + 未登录 | 版本号 | 开始游戏（禁用，提示先登录） |
| 就绪 + 已登录 | 版本号 | 开始游戏 |
| 游戏运行中 | — | 游戏运行中（禁用） |
| 维护 / 离线 | 维护公告 | 开始游戏（禁用），可继续预下载 |

原型见 [prototype/launcher-v2.html](prototype/launcher-v2.html)（顶部的状态切换条只用于评审，不属于启动器界面）。

### 8.1 UI 技术：Blazor Hybrid

- WPF 只负责宿主：无边框窗口、拖动、最小化/关闭、托盘图标、单实例。窗口内放一个 `BlazorWebView`（`Microsoft.AspNetCore.Components.WebView.Wpf`），全部界面用 Razor 组件 + CSS 实现，样式直接从原型迁移（毛玻璃用 `backdrop-filter`）。
- 界面逻辑是 C#，跑在启动器进程内。Razor 组件通过 DI 直接使用登录 API 客户端、更新服务和游戏启动器，没有 JS↔C# 通信桥；只在必要处（窗口拖动区域等）用极少量 JS 互操作。
- 只加载打包在程序集内的本地静态资源（`wwwroot`），不导航到任何远程页面；公告图片走 CDN 对象，经 C# 下载校验后以本地 URL 提供。
- 运行时依赖 WebView2 Evergreen Runtime。.NET 10 本身已不支持 Win7/8，Win10/11 基本自带 WebView2；引导器启动时检测，缺失则提示安装（或随包附带 bootstrapper 安装器）。
- 内存：游戏启动后关闭主窗口并释放 WebView（只留托盘与进程监视），游戏退出后重建窗口，避免游戏运行期间多占一两百 MB。
- 测试：Razor 组件用 bUnit 写单测；状态机（检查/下载/安装/就绪…）放在不依赖 UI 的服务里，用普通单测覆盖。
- 未选方案：纯 WPF（毛玻璃需用预模糊背景模拟，还原原型成本高）；WebView2 + JS（需维护 JS↔C# 通信桥，攻击面大）；Electron/Tauri（体积大且丢弃现有 C# 代码）。

## 9. 安全

- CDN 一律 HTTPS；manifest 与启动器包 Ed25519 签名，公钥内置；每个对象 sha256 校验。
- 内容更新路径做规范化，拒绝 `..`、绝对路径和 `protect` 列表内的路径，防止 manifest 写出游戏目录。
- 保存密码改为 Windows DPAPI（`ProtectedData`，CurrentUser 范围）加密，或只记住账号不记密码。重写时一并处理。
- 公告/更新日志只做纯文本 + 受限 Markdown 渲染，不加载远程脚本。

## 10. 代码拆分（launcher 仓库）

| 项目 | 内容 |
|---|---|
| `Dfo.Launcher.Bootstrapper`（新） | NativeAOT 引导器 |
| `Dfo.Launcher.Updates`（新，类库） | manifest 模型、签名校验、差异计算、下载器、应用与恢复。无 UI 依赖，可完整单测 |
| `Dfo.Launcher`（重做） | WPF 宿主 + BlazorWebView；`Components/` 下为 Razor 界面组件，`wwwroot/` 为样式与静态资源；保留现有 Api / Configuration / Launching |
| `Tool/Dfo.ReleaseTool`（新） | 发布与签名 CLI |
| `Dfo.Launcher.Tests` | 扩展：更新子系统的单测（差异、断点续传、journal 恢复、路径防护）；Razor 组件 bUnit 测试 |

`Launcher.ini` 增加可选 `UpdateBaseUrl`（CDN 根，必须 HTTPS）与 `Channel`（默认 `stable`，界面不暴露）。

## 11. 里程碑

| 阶段 | 内容 | 依赖 |
|---|---|---|
| M1 | 引导器 + 版本化目录 + 启动器自更新 | CDN 选型 |
| M2 | 内容更新：manifest、下载、校验、应用、修复 | M1 |
| M3 | 服务端 bootstrap 增加 `content` / `launcher` 字段（服务端仓库 issue） | 可与 M2 并行 |
| M4 | 新界面 + 更新日志/公告 | M2 |
| M5 | 发布工具与 CI（test → stable 推广） | M2 |
| 二期 | 大文件二进制差分（zstd `--patch-from`）、预下载 | — |

## 12. 决定记录与未决项

已定（2026-11-08）：
- 界面布局按原型定稿。
- UI 技术：Blazor Hybrid（第 8.1 节）。
- 更新通道不在界面暴露；发布侧保留 test → stable 流程，玩家默认 stable。

仍待决定（实现时再定，不阻塞 M1）：

1. **CDN 选型**：Cloudflare R2（无流量费，海外快，国内一般）还是阿里云 OSS + CDN（国内快，按流量计费）？取决于玩家主要在哪。
2. **保存密码**：改 DPAPI 加密保存，还是只记住账号？
