# 发布工具（release-web）

在本机把游戏内容或启动器上传到腾讯云 COS（含轻量对象存储 Lighthouse 版），生成并签名版本文件或启动器配置。

- 代码：`Tool/release-web/`
- 设计背景：[LauncherV2-COS-Distribution.md](LauncherV2-COS-Distribution.md) 第 5 节

## 运行

- 需要 Node.js 22.15 或更高版本（要用 Node 自带的 zstd）。
- 不依赖任何 npm 包，不需要 `npm install`。

使用步骤：

1. 双击启动脚本。它会在本机 `127.0.0.1` 起一个服务，并用默认浏览器打开页面。
   - **Windows：** `Tool/release-web/启动发布工具.cmd`
   - **macOS：** `Tool/release-web/启动发布工具.command`，在访达里双击，会打开"终端"运行。第一次如果提示无法打开，在访达里右键 → 打开。
2. 关掉这个页面，服务约 10 秒后自动退出。
   - 刷新页面不会触发退出。
   - 上传进行中关掉页面不会中断上传，传完再退出；进度在命令行窗口里能看到。

命令行参数：`node server.js [--port <端口>] [--no-open]`，端口默认随机；启动脚本会把参数原样转给它。

### 启动脚本怎么找 Node

从资源管理器或访达双击启动时，拿到的 PATH 往往和终端里不一样，所以启动脚本会自己查找 node：

| 平台 | 查找顺序 |
|---|---|
| Windows | `启动发布工具.cmd` 只负责调用 `start-windows.ps1`（双击 `.ps1` 默认是用记事本打开，所以入口用 `.cmd`）。<ol><li>当前 PATH；</li><li>展开注册表里用户和系统 PATH 中的 `%变量%`，逐项查找；</li><li>常见安装位置：nvm-windows 的 `C:\nvm4w\nodejs`、`Program Files\nodejs`、Volta、Scoop。</li></ol> |
| macOS | <ol><li>当前 PATH；</li><li>加载 `~/.nvm/nvm.sh`；</li><li>Homebrew（`/opt/homebrew/bin`、`/usr/local/bin`）、Volta、fnm、nvm 的版本目录。</li></ol> |

找到后检查版本是否不低于 22.15，然后启动 `server.js`。出错时窗口会停住，方便看清提示。

**踩过的坑：**
- nvm-windows 把 `%NVM_SYMLINK%` 写进了用户 PATH，而用户 PATH 的注册表类型是普通字符串（REG_SZ），里面的变量不会展开，所以双击时 cmd 找不到 node。
- `.cmd` 文件只能含 ASCII 字符：cmd 解析含中文的批处理不可靠，曾因此在启动 Node 之前就报语法错误退出。中文提示都放在 `start-windows.ps1` 里，这个文件保存为带 BOM 的 UTF-8，否则 PowerShell 5.1 会读错中文。
- `.command` 必须用 LF 换行，并带可执行权限。`.gitattributes` 已约束换行；提交时要执行 `git update-index --chmod=+x`。

### macOS 上的差别

| 项 | 做法 |
|---|---|
| 记住密钥 | 存进登录钥匙串，服务名 `DfoReleaseWeb` |
| 设置目录 | `~/Library/Application Support/DfoReleaseWeb` |
| 版本文件里的路径 | 统一转成 Unicode NFC。macOS 可能给出分解形式，例如「デ」变成「テ」加浊点，不转换的话在 Windows 上会写成另一个文件名 |
| macOS 元数据文件 | 跳过 `.DS_Store` 与 `._*`。Windows 上发布时也跳过它们 |

其他平台不支持"记住密钥"，页面上不显示这个选项。macOS 版本目前**只做了语法检查，没有在 Mac 上实际跑过**。

## 页面

1. **连接存储桶**：填 SecretId、SecretKey、存储桶（带 APPID）、地域。
   - 连接时会先列目录，再写入并删除一个临时对象，确认读写权限都没问题。
   - 勾选"记住密钥"后，Windows 用 DPAPI（当前用户）加密保存在本机，macOS 存进钥匙串。
2. **首页是版本列表**，分「游戏内容」「启动器」两类，用列表左上角的标签切换；添加、续传、删除都作用于当前分类。
   - 游戏内容：存储桶根目录下，名字是合法版本号的文件夹就是一个版本。
   - 启动器：`launcher/` 下名字是合法版本号的文件夹，见下面的「启动器版本」。
   - 有版本文件的显示"已完成"，可以下载版本文件。
   - 没有版本文件的显示"未完成"（上传中断过），可以续传：会打开向导，并预先填好版本号。
   - 两种状态的版本都能删除。
   - 上传进度显示在列表上方的卡片里。
3. **添加新版本**（右上角按钮）：分三步的向导。
   1. **客户端目录**：点"选择文件夹…"会弹出系统的文件夹选择窗口，也可以直接粘贴路径。
      - 选好后会立即扫描目录（不读文件内容），显示文件数和总大小。
      - 有不能发布的路径时直接列出来，不能进入下一步。
   2. **版本号**：默认填"最新已完成版本的最后一段加 1"。
      - 格式不对，或者版本已存在时，不能进入下一步。
      - 填的是未完成的版本时，按续传处理。
   3. **签名私钥**：点"选择私钥文件…"会弹出系统的文件选择窗口，也可以直接粘贴路径。私钥就是 `releasetool keygen` 生成的 `signing.key`。
      - 选好后显示对应的公钥，用来核对。
      - 下方列出目录、内容和版本号，确认后点"上传"。

   objectBase 固定为 `https://<桶>.cos.<地域>.myqcloud.com/<版本>/objects/`。上传完成后，下载版本文件，到网关后台"添加版本"中提交。
4. **设置**（顶栏）：网关地址，用于删除版本前核对网关当前版本（游戏内容读 `/api/launcher/v2/content`，启动器读 `/api/launcher/v2/launcher`）；留空则不核对。

## 启动器版本

在「启动器」分类下添加版本，向导同样是三步：启动器发布目录、版本号、签名私钥。

- **发布目录**：`dotnet publish Launcher/Dfo.Launcher -c Release -r win-x64 --self-contained false -p:Version=<版本> -p:LauncherSigningPublicKey=<公钥>` 的输出，再放进一份同版本的引导器 `DfoLauncher.exe`（`dotnet publish Launcher/Dfo.Launcher.Bootstrapper -c Release -r win-x64 -p:Version=<版本>`）。根下缺 `Dfo.Launcher.exe` 或 `DfoLauncher.exe` 时不能进入下一步。与游戏内容不同，扫描不跳过启动器保留区。
- **存储桶布局**：
  - `launcher/x.y.z/Dfo.Launcher-x.y.z-win-x64.zip`：安装包，由发布目录打包（Node 自带 zlib，deflate，UTF-8 文件名）；
  - `launcher/x.y.z/launcher-x.y.z.json`：签名的启动器配置 `{version, url, sha256, size, signature}`，最后写入，有它才算"已完成"。
- 安装包地址固定为 `https://<桶>.cos.<地域>.myqcloud.com/launcher/x.y.z/Dfo.Launcher-x.y.z-win-x64.zip`。上传前检查解压总大小不超过启动器的上限（安装包的 20 倍且不超过 2 GiB）。
- 上传完成后点「下载启动器配置」，到网关后台启动器版本页提交。
- 同一目录打出的 zip 逐字节相同（文件按路径排序、时间取文件的修改时间），重传得到同样的 sha256。
- 对拍：`node test/launcher-crosscheck.mjs <Dfo.ReleaseTool.exe> <启动器发布目录>`，Node 打包的安装包交给 C# `releasetool launcher`，sha256、size 与签名必须与 Node 一致，并用 .NET 解包逐文件比对。

**私有桶上的自更新**（2026-11-12 补上）：存储桶是私有的，直接 GET 启动器配置里的 `url` 得 403。启动器 1.0.1 起下载安装包前先向网关 `POST /api/launcher/v2/launcher/download` 申请签名链接，网关只为当前有效启动器配置里的 `url` 签名（见设计稿第 14.1、14.4 节）；启动器配置的内容与签名方式都不变。要点：

- 网关要先部署带这个接口的版本，再登记需要玩家自更新的启动器版本；旧网关对新接口回 404，启动器会改用直链，私有桶上仍是 403。
- 网关添加版本时的预检用网关自己的只读权限签名访问，预检通过不代表玩家能下载；玩家能否下载要看上面这个接口。
- 启动器 1.0.0 没有这段逻辑，在私有桶上无法自更新，只能手动换成新版本。

**系统选择窗口**由本机服务调起，网页本身拿不到本地路径：
- **Windows：** 用 PowerShell 打开资源管理器样式的选择框，挂在一个置顶的隐藏窗口下，避免弹在浏览器后面。
- **macOS：** 用 `osascript` 的 `choose folder` / `choose file`。
- **其他系统：** 有 zenity 时用 zenity，没有就只能手动粘贴路径。

如果选择窗口没弹到最前面，到任务栏里找一下。

## 存储桶目录

```
1.0.1/objects/ab/<sha256>     该版本的全部对象
1.0.1/content-1.0.1.json      已签名的版本文件，最后写入
```

**每个版本全量上传，版本之间不共享对象。** 好处是删除版本时直接删掉整个文件夹，不用计算哪些对象还被别的版本引用。代价是存储空间：一般同时只保留两三个版本，客户端约 8.6 GB，空间够用。

**对象规则与 C# 发布工具（`Launcher/Dfo.ReleaseTool`）一致：**
- 对象按文件 sha256 内容寻址；
- 用 zstd 9 级压缩，压缩后至少小 5% 才存压缩版本，并写入 `zsize`；
- 跳过 protect 列表和启动器保留区里的文件。

**续传：** 同一版本文件夹里已经存在、且大小相同的对象直接跳过。上传中断后，用同一个版本号重新上传即可。

**删除：** 先删版本文件，再删对象。中途中断时，该版本显示为"未完成"，不会出现"显示已完成、实际缺对象"的情况。如果填了网关地址，删除前会读取网关当前对外的版本：
- 要删的正是这个版本时，拒绝删除；
- 网关连不上时，也拒绝删除；不想核对就清空网关地址。

## 本机文件

Windows 在 `%LOCALAPPDATA%\DfoReleaseWeb\`，macOS 在 `~/Library/Application Support/DfoReleaseWeb/`。下表中 `credentials.dpapi` 只在 Windows 上使用，macOS 改存钥匙串：

| 文件 | 内容 |
|---|---|
| `settings.json` | 存储桶、地域、私钥路径、上次用的客户端目录、网关地址；不含密钥 |
| `credentials.dpapi` | DPAPI 加密的 SecretId 与 SecretKey，只有勾选"记住密钥"时才写 |
| `manifests/<桶>/content-<版本>.json` | 上传成功后的版本文件副本，删除版本时一并删除 |

## 安全

- **服务只监听 `127.0.0.1`，每次启动生成一次性令牌。**
  - 令牌放在打开页面的地址里（`?token=…`），页面读取后会从地址栏去掉。
  - 接口只接受带令牌、且 Host 为 `127.0.0.1:<端口>` 的请求，这样其他网页无法借你的浏览器调用它（包括 DNS 重绑定）。
- **签名私钥只在本机读取。** 用它签名版本文件，私钥不上传、不保存内容，`settings.json` 里只记它的路径。
- **COS 请求由服务端签名：** 按 COS 文档实现 `q-sign-algorithm=sha1`，没有用 SDK。

## 测试

```
cd Tool/release-web
node --test test/*.test.js
node test/crosscheck.mjs <Dfo.ReleaseTool.exe 路径>
```

- `rules.test.js`：转义、版本号、protect、路径、objectBase 等规则的单元测试。
- `crosscheck.mjs`：与 C# 发布工具对拍。
  - 样例目录里有日文文件名，以及 `+ & ' \`` 等需要转义的字符。
  - Node 签名的版本文件交给 C# `releasetool content --base` 验签并解析；C# 生成的版本文件由 Node 验签。
  - 比较两边的文件列表和 `zsize`。
  - **签名规则或清单结构改动后必须重跑。** 签名输入必须与 .NET 的 `ManifestCanonicalizer` 逐字节一致：.NET 默认编码器会把非 ASCII 字符和 `" & ' < > + \`` 转义成 `\uXXXX`，JS 的 `JSON.stringify` 不会。所以 `lib/canonical-json.js` 复刻了 .NET 的规则，例如 `createdAt` 的 `+00:00` 要写成 `+00:00`。

2026-11-11 在存储桶 `personal-1313870488` 上实测了以下各项，均正常：

- 连接；错误密钥时被拒；
- 上传：样例 4 个文件，其中 2 个按 zstd 压缩存放；
- 拒绝重复上传已完成的版本；
- 续传：删掉版本文件后重新上传，4 个对象全部跳过；
- 把对象逐个下载、解压后，sha256 与大小全部一致；
- 网关连不上时拒绝删除；
- 删除后存储桶里没有残留；
- 关闭页面后服务自动退出。
