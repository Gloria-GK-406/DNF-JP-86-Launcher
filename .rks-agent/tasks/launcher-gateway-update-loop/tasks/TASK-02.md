# TASK-02 — 发布工具

## Task Unit Contract

- Revision: 1
- Outcome and references: `Dfo.ReleaseTool` 控制台程序，提供三个命令：生成密钥、发布内容、发布启动器，并附带测试。覆盖 RQ-020、RQ-021、RQ-022 与 AC-002 的发布工具部分；对应 Plan T-002、BD-001、BD-003。
- Owned boundary: `Launcher/Dfo.ReleaseTool/**`、`Launcher/Dfo.Launcher.Updates.Tests/ReleaseTool/**`、`Launcher/Dfo.Launcher.Updates.Tests/Dfo.Launcher.Updates.Tests.csproj`（仅加项目引用）、`Launcher/Directory.Packages.props`（加 ZstdSharp.Port）、`DNF-JP-86-Launcher.slnx`（加项目）。
- Required checks: `dotnet build DNF-JP-86-Launcher.slnx` 通过；`dotnet test DNF-JP-86-Launcher.slnx` 全部通过。
- Dependencies: TASK-01
- Result review: not-required。这个单元的产物格式由 TASK-01 的模型与签名代码决定，测试会用 TASK-01 的校验器直接校验产物；如果产物有错，测试或 e2e 第一步就会失败，不会悄悄传下去。

## Detailed Plan

### 项目

`Launcher/Dfo.ReleaseTool/Dfo.ReleaseTool.csproj`：net10.0 控制台程序，引用 `Dfo.Launcher.Contracts`，包引用 `ZstdSharp.Port`（在 `Directory.Packages.props` 固定为已发布满两周的稳定版）。命令行解析自己写，只支持 `--key value` 的形式，不引入额外的包。核心逻辑放在可测试的类里，例如 `ContentPublisher`、`LauncherPublisher`、`KeyGenerator`；`Program` 只负责解析参数并调用这些类。

### 命令

1. **`keygen --out <目录>`**
   - 写出 `signing.key`（base64 私钥）和 `signing.pub`（base64 公钥）。
   - 目标文件已存在时拒绝覆盖。
   - 输出目录由调用者指定，工具从不往仓库里写私钥。
2. **`content --source <客户端目录> --version <v> --key <私钥文件> --out <CDN 根目录> --object-base <URL> [--base <上一版版本文件>] [--protect <glob>]...`**
   - 扫描 `source` 下的全部文件。相对路径统一用 `/` 分隔，并按序数（ordinal）排序。命中 protect 的文件不纳入版本文件。protect 的默认值采用设计稿第 6.3 节示例：`Launcher.ini`、`launcher/**`、`.dnfupdate/**`、`screenshot/**`、`*.ini.user`。
   - 逐个计算 sha256，按 BD-003 写对象：路径为 `out/objects/<前两位>/<sha256>`；对象已存在就跳过；只有压缩后至少小 5% 才以 zstd 形式写入并记录 `zsize`，否则写原文件。
   - 生成版本文件 `out/manifests/content-<v>.json`：`schema` 为 1，`createdAt` 取 UTC 当前时间，`objectBase` 取参数值，并调用 TASK-01 的 `Ed25519Signer` 签名。
   - 给了 `--base` 时：
     - 读取上一版，先校验它的签名；
     - 在控制台输出：新增或变更的文件数、需下载的字节数（新增和变更文件的 zsize，没有 zsize 就用 size）、不再使用的对象 sha256 清单；
     - 把这份清单同时写到 `out/manifests/unused-<v>.txt`。
   - 路径安全：遇到 `..` 或 reparse point（符号链接）时报错退出。
3. **`launcher --source <启动器发布目录或 zip> --version <v> --key <私钥文件> --out <CDN 根目录> --url-base <URL>`**
   - 如果输入是目录，就打包成 `out/launcher/Dfo.Launcher-<v>-win-x64.zip`；如果输入已经是 zip，就复制过去。
   - 计算 zip 的 sha256 和 size。
   - 生成并签名 `out/manifests/launcher-<v>.json`，内容为 `LauncherManifest{version,url=<url-base>/launcher/<文件名>,sha256,size}`。

版本号用 `ReleaseVersion.TryParse` 校验。所有错误都用中文提示，退出码非 0。

### 测试（`Updates.Tests/ReleaseTool/`）

- 在临时目录造一个小客户端：几个文件、一个子目录、一个可压缩的大文件、一个 `Launcher.ini`。运行 content 发布后断言：
  - 版本文件签名有效；
  - `Launcher.ini` 不在列表里；
  - 对象按 sha256 寻址，可压缩的文件带 `zsize`，解压后 sha256 一致；
  - 再发布一次时不会重写已存在的对象（比较 mtime 或写入计数）。
- 第二版改一个文件、删一个文件、加一个文件，带 `--base` 发布后，断言需下载量与不再使用的清单正确。
- launcher 发布：配置签名有效，sha256 和 size 与 zip 一致，目录输入能被打包。
- keygen：输出的密钥对能签出可校验的签名；目标文件已存在时拒绝。
- 参数错误、版本号非法时退出码非 0。

## Result

- **Outcome**：done。
- **Changed**：
  - `Launcher/Dfo.ReleaseTool/`（net10.0 控制台程序，引用 Contracts 与 ZstdSharp.Port）：
    - `Program`：只做输出编码与调用 `ReleaseToolCli.Run`；
    - `ReleaseToolCli`：命令分派与结果输出，退出码 0 成功、1 发布失败、2 用法错误；
    - `CommandLine`：`--名称 值` 解析，未知选项、缺值、非可重复选项重复出现都报用法错误；
    - `KeyGenerator`（keygen）、`ContentPublisher`（content，含 `Compare` 差异计算）、`LauncherPublisher`（launcher）；
    - `ObjectStore`（BD-003 对象写入）、`SourceScanner`（安全遍历）、`ProtectMatcher`（protect 模式）、`ReleaseOutput`/`PathGuard`（输入校验、不覆盖写入）、`ReleaseToolException`/`UsageException`。
  - `Launcher/Dfo.Launcher.Updates.Tests/ReleaseTool/`：`ReleaseWorkspace`（临时目录、临时密钥、造客户端、读对象）、`ContentPublisherTests`、`LauncherPublisherTests`、`KeyGeneratorTests`、`CliTests`、`ProtectMatcherTests`，共 78 个用例。
  - `Launcher/Dfo.Launcher.Updates.Tests/Dfo.Launcher.Updates.Tests.csproj` 加 ReleaseTool 项目引用；`Launcher/Directory.Packages.props` 加 `ZstdSharp.Port` 0.8.8；`DNF-JP-86-Launcher.slnx` 加 ReleaseTool 项目。
- **Why**：
  - ZstdSharp.Port 选 0.8.8：nuget.org 上最新稳定版，发布于 2026-04-29。
  - protect 匹配语义：
    - 忽略大小写；`**` 跨目录，`*`、`?` 不跨 `/`；
    - 含 `/` 的模式从根匹配；不含 `/` 的模式匹配任意层级的文件名，例如 `*.ini.user` 也排除 `ImagePacks2/deep.ini.user`；
    - 有意取宽：启动器按同一份 protect 拒绝命中的版本文件（RQ-036），发布侧排除得宽，就不会因两端语义不一而产出被拒的版本文件；
    - 以 `/**` 结尾的模式命中的目录整体不遍历，所以 `launcher/` 里有联接点也不报错；
    - 给了 `--protect` 时整体替换默认值，不追加。
  - 对象已存在时判断存放形式，不重新读写：
    - 长度等于原文件，视为原样存放；
    - 长度达到"至少小 5%"且以 zstd 帧头开头，视为压缩存放，`zsize` 取对象长度；
    - 其余情况视为对象损坏，报错。
    - 这样第二次发布能写出正确的 `zsize`，且不重写对象。
  - 对象、版本文件、安装包都先写同目录临时文件再改名，中断不留半个文件。版本文件、`unused-<v>.txt`、安装包、密钥文件已存在时一律拒绝覆盖，与"一个版本号永远对应同一份内容"一致。
  - zstd 压缩级别固定为 9，兼顾压缩率和数 GB 客户端的发布耗时；计划没有规定级别。
  - `--base`：
    - 用 `--key` 私钥推出的公钥校验，即要求上一版由同一把密钥签名；
    - 额外要求新版本号大于上一版，与网关"只增"规则一致，提前拦截。
  - 差异计算：
    - 路径按忽略大小写匹配，与 `ContentManifest.FindFile` 一致；
    - 不再使用的对象按 sha256 集合差计算，所以改名后仍被引用的对象不进清单；
    - 输出里另附"删除 N 个文件"。
  - 计划之外加的几条防护：
    - 输出目录位于源目录内时拒绝，否则上次的产物会被扫进版本文件；
    - `--object-base`、`--url-base` 必须是不带查询串的 http/https 绝对地址；`objectBase` 缺末尾 `/` 时自动补上；
    - 源目录为空时拒绝；
    - zip 输入先校验能打开且非空。
  - `createdAt` 取 UTC 当前时间并截到秒，便于阅读；`TimeProvider` 可注入，供测试使用。
  - 输出被重定向（CI、管道）时用 UTF-8 写中文；直接输出到控制台时不改控制台代码页。
  - 目录输入打包时复用 `SourceScanner`（不套 protect），zip 条目用 `/` 分隔、按序数排序；遇到联接点同样报错。
- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 个警告，0 个错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`：Dfo.Launcher.Tests 79/79 通过；Dfo.Launcher.Updates.Tests 205/205 通过（原 127 + 新增 78），连跑 3 次均通过，临时目录无残留。
  - 手动冒烟：编译后的 exe 依次执行 keygen、content、带 `--base` 的 content，产物与输出正常；缺参时退出码 2。
- **Remaining**：
  - protect 匹配目前只在发布工具内（`ProtectMatcher`）。TASK-06 的启动器路径防护必须采用同一语义，最好把它移进 Contracts 共用。本单元按边界不改 Contracts，留待 TASK-06 处理。
  - 不支持换密钥：`--base` 只认同一把密钥签的上一版。将来轮换密钥时需要加一个公钥参数。
  - 设计稿第 7 节的 `--upload`（直接上传 CDN）不在本计划内，工具只写本地 CDN 根目录，由运营或 CI 同步。
