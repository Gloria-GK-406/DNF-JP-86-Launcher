# TASK-09 — 启动器自更新与引导器

## Task Unit Contract

- Revision: 1
- Outcome and references：
  - 自更新库部分：检查、下载安装包、校验、解压到版本化目录、改写 `current.json`、确认、清理、替换引导器。
  - NativeAOT 引导器 `DfoLauncher.exe`：启动当前版本；未确认的版本连续失败 2 次后回退。
  - 覆盖 RQ-038、RQ-039，以及 AC-038 的逻辑部分。真实进程的端到端验证放在 TASK-11。
  - 对应 Plan T-007、BD-007。
- Owned boundary：
  - `Launcher/Dfo.Launcher.Updates/SelfUpdate/**`
  - `Launcher/Dfo.Launcher.Bootstrapper/**`（新建）
  - `Launcher/Dfo.Launcher.Updates.Tests/**`
  - `DNF-JP-86-Launcher.slnx`
- Required checks：
  - 解决方案构建与全部测试通过。
  - `dotnet publish Launcher/Dfo.Launcher.Bootstrapper -c Release -r win-x64` 以 NativeAOT 成功，且没有 AOT/裁剪警告。
- Dependencies：TASK-07、TASK-08
- Result review：required。自更新出错会让玩家的启动器无法启动或无法回退，属于最难补救的故障；回退和引导器自替换的路径单靠单测不容易完全暴露。

## Detailed Plan

### 目录布局与指针（BD-007）

- `LauncherLayout`：给定游戏目录，推出以下路径：
  - `launcher/`
  - `launcher/app-<v>/`
  - `launcher/app-<v>/Dfo.Launcher.exe`
  - `launcher/current.json`
  - `launcher/staging/`
  - 引导器 `DfoLauncher.exe`
- `CurrentPointer { current, previous, confirmed, attempts }`：
  - 用 `Utf8JsonReader`/`Utf8JsonWriter` 手写读写，不使用反射，保证 AOT 安全。
  - 这份源文件通过 `<Compile Include=... Link=...>` 同时编译进 Updates 库和引导器，只维护一份代码。
  - 读写要原子：先写临时文件，再 `File.Move(overwrite)`，或者用 `File.Replace`。

### 自更新（`SelfUpdate/LauncherSelfUpdater.cs`）

- **输入**：网关客户端、`UpdateTrust`、游戏目录、当前运行版本（由调用者传入，界面层用程序集 InformationalVersion）。
- **适用前提**：只有当启动器运行在 `launcher/app-<v>/` 下、并且存在 `current.json` 时，才启用自更新。否则（开发运行、`--preview`）状态为 `NotApplicable`。
- **`CheckAsync`**：
  1. 取启动器配置原文，验签。
  2. 比较版本：有效版本大于当前版本时进入 `UpdateRequired`，否则为 `UpToDate`。
  3. 网关返回 `no_version` 时为 `UpToDate`。
  4. 信任根未配置时为 `TrustNotConfigured`。
- **`PrepareAsync(progress, ct)`**：
  1. 把安装包下载到 `launcher/staging/<文件名>.part`，支持 Range 续传，重试 3 次。
  2. 校验 size 与 sha256。不符就删掉，报 `package_invalid`。
  3. 解压到 `launcher/app-<v>.tmp/`，防 zip-slip：任何条目规范化后落到目标目录之外，就整体失败。
  4. 把 `app-<v>.tmp` 改名为 `app-<v>`。目标目录已存在时先删除，前提是它不是当前版本。
  5. 写 `current.json`：`{ current: v, previous: 旧 current, confirmed: false, attempts: 0 }`。
  6. 进入 `ReadyToRestart(v)`。
- **一律强制**：`UpdateRequired`、`Downloading`、`ReadyToRestart` 这三个状态都对外暴露 `BlocksLogin = true`，界面据此禁止登录和内容更新。
- **`RestartIntoBootstrapper()`**：用 `--from-update` 参数启动 `<游戏目录>/DfoLauncher.exe`。进程启动器可以注入，便于测试。调用方随后退出进程。
- **`ConfirmStartup()`**：在新版本窗口显示并完成自检后由界面层调用。
  1. 当 `current` 等于当前运行版本时，写 `confirmed = true`、`attempts = 0`。
  2. 清理 `launcher/` 下除 current 与 previous 之外的 `app-*` 目录，以及 staging 中的残留文件。
  3. 如果当前版本目录里带有 `DfoLauncher.exe`，并且它与游戏目录中的引导器哈希不同，就写临时文件再替换后者。引导器启动启动器后会立即退出，此时通常没有被占用；如果被占用，就跳过，下次启动时再试。

### 引导器（`Launcher/Dfo.Launcher.Bootstrapper`）

项目设置：
- `AssemblyName` 为 `DfoLauncher`
- `OutputType` 为 `WinExe`
- `PublishAot`、`InvariantGlobalization` 为 true
- 目标框架 net10.0，不引用 Contracts，避免把 BouncyCastle 带进 AOT

决策逻辑放在可测试的 `BootstrapDecision` 类中，执行逻辑放在 `Program` 里。

1. 游戏目录取 `AppContext.BaseDirectory`。
2. 读取 `current.json`：
   - 文件缺失或损坏时，在 `launcher/app-*` 中选出版本最高的目录（目录名按点分数字比较），写入 `{ current: 它, confirmed: true, attempts: 0 }`。
   - 找不到任何版本目录时，用 `MessageBoxW`（P/Invoke）提示"启动器文件缺失，请重新安装"，然后退出。
3. 如果 `confirmed` 为 false：
   - `attempts` 已经 ≥ 2，且 `previous` 指向的目录存在时，回退：`current = previous`，`previous = null`，`confirmed = true`，`attempts = 0`。
   - 否则把 `attempts` 加 1 并写回。
4. 目标 exe 不存在、且有可回退的版本时，同样执行回退。
5. 启动 `launcher/app-<current>/Dfo.Launcher.exe --game-dir "<游戏目录>"`，原样追加用户传入的参数，工作目录设为游戏目录，然后立即退出。

### 测试（`Updates.Tests/SelfUpdate/`）

准备工作：用 TASK-02 的 `launcher` 发布命令生成安装包和配置，用 `MockCdn` 提供下载，网关一侧用 stub。

**自更新库**
- 有新版本时，`PrepareAsync` 产出 `app-<v>/`，并且 `current.json` 正确。
- 以下情况都报 `package_invalid`，且 `current.json` 保持不变：sha 不符；size 不符；zip 中含有 `../evil.txt`（zip-slip）。
- 签名无效时为 `InvalidManifest`；信任根未配置时为 `TrustNotConfigured`。
- 非版本化目录运行时为 `NotApplicable`。
- `ConfirmStartup`：只保留 current 与 previous 两个目录；当前版本目录里的引导器与游戏目录中的不同时，会替换后者。

**引导器决策（直接引用引导器项目，按 JIT 方式测试 `BootstrapDecision`）**
- 新版本未确认：第 1、2 次启动时 `attempts` 依次变为 1、2，仍启动新版本；第 3 次启动时回退到 previous。
- 已确认的版本直接启动。
- 没有 `current.json` 时选出最高版本。
- exe 缺失时回退。
- 指针损坏时按缺失处理。

**AOT**：在 Required checks 中执行一次 AOT 发布，把发布输出中的警告数记入 Result。

## Result

- **Outcome**：done

- **Changed**（均在 Owned boundary 内）：
  - `Launcher/Dfo.Launcher.Updates/SelfUpdate/`（新）：
    - `LauncherLayout.cs`：BD-007 目录布局（`launcher/`、`app-<v>/`、`app-<v>.tmp/`、`current.json`、`staging/`、`DfoLauncher.exe`），以及不依赖 Contracts 的版本号规则 `LauncherVersion`。与引导器共用。
    - `CurrentPointer.cs`：`{ current, previous, confirmed, attempts }`，用 `Utf8JsonReader`/`Utf8JsonWriter` 手写读写，原子写入。与引导器共用。
    - `SelfUpdateModels.cs`：状态 `LauncherSelfUpdateState`、快照（含 `BlocksLogin`）、错误码 `LauncherSelfUpdateErrors`、确认结果、`LauncherSelfUpdaterOptions`。
    - `LauncherSelfUpdater.cs`：`CheckAsync`、`PrepareAsync`、`RestartIntoBootstrapper`、`ConfirmStartup`、`Changed` 事件。
    - `LauncherPackageDownloader.cs`（internal）：安装包下载，Range 续传、重试、校验。
    - `LauncherPackageExtractor.cs`（internal）：先检查全部条目再解压，防 zip-slip。
  - `Launcher/Dfo.Launcher.Bootstrapper/`（新）：
    - `Dfo.Launcher.Bootstrapper.csproj`：`AssemblyName=DfoLauncher`、`WinExe`、net10.0、`PublishAot`、`InvariantGlobalization`、`UseSystemResourceKeys`、`OptimizationPreference=Size`。不引用任何项目，上面两个共用源文件用 `<Compile Include Link>` 链接进来。ILCompiler 版本覆盖见 Why。
    - `BootstrapDecision.cs`：可测试的决策，包括读写 `current.json`、选版本、回退、拼参数。
    - `Program.cs`：执行决策，`Process.Start` 后立即退出。没有可启动的版本或启动失败时弹窗，并以 1 退出。
    - `NativeMethods.cs`：`MessageBoxW`（`LibraryImport`）。
  - `Launcher/Dfo.Launcher.Updates.Tests/`：
    - `Dfo.Launcher.Updates.Tests.csproj`：引用引导器项目，加 `Aliases="bootstrapper"`。
    - `SelfUpdate/`（新）：
      - `SelfUpdateScenario.cs`：用真实发布工具 `LauncherPublisher` 生成安装包与签名配置，`MockCdn` 提供下载，网关用 stub，复用 TASK-08 的 `CdnHandler` 注入断线与卡住；
      - `LauncherSelfUpdaterTests.cs`、`ConfirmStartupTests.cs`、`CurrentPointerTests.cs`、`BootstrapDecisionTests.cs`、`SelfUpdateFlowTests.cs`。
  - `DNF-JP-86-Launcher.slnx`：加入 `Dfo.Launcher.Bootstrapper`。
  - 新文件一律 LF、无 BOM。`git diff --stat` 只有 slnx +1 行、测试 csproj +2 行。

- **Why**（实质性的本地选择）：
  - **中断恢复的顺序**：
    1. 下载只写 `staging/<sha256>.zip.part`，校验通过后刷盘，再改名为成品；
    2. 解压到 `app-<v>.tmp/`，每个文件写完都 `Flush(true)`；
    3. 改名为 `app-<v>`；
    4. 最后一步才原子地写 `current.json`。

    任何一步中断，指针都仍指向旧版本。下次准备时 `.part` 续传；残留的 `.tmp`、未被指针引用的 `app-<v>` 先删再重来（有测试）。指针已指向目标、且目录里有程序时，不再解压，直接进入 `ReadyToRestart`。
  - **`current.json` 的原子写**：与 TASK-07 的 `installed.json` 一致，用"临时文件 → `Flush(true)` → `File.Move(overwrite)`"，不用 `File.Replace`，因为后者内部分多步完成。失败时删掉临时文件，原文件不变。
  - **指针的解析规则**：
    - `current`、`confirmed` 必填；
    - `attempts` 可缺省，视为 0，兼容设计稿 5.2 节没有 `attempts` 的形状；
    - `previous` 可缺省或为 null；
    - 未知字段忽略，允许 BOM；
    - 以下情况按损坏处理：已知字段重复、类型不对、版本号不合法、根对象后还有内容、文件超过 64 KiB。版本号不合法时拼不出 `app-` 之外的目录，`../x` 之类一律视为损坏。
  - **正在运行的版本取自所在目录名**（对任务文件的偏差）：
    - 任务文件写的是"由调用者传入，界面层用 InformationalVersion"。我改为从 `launcher/app-<v>/` 的目录名取版本，构造参数换成可注入的 `AppDirectory`（默认 `AppContext.BaseDirectory`）。
    - 原因：目录名来自签名的启动器配置，`current.json` 也按目录名记录。如果某次发布时 `-p:Version` 与发布工具的 `--version` 不一致，用程序集版本比较就会陷入"更新 → 重启 → 认为自己仍是旧版本 → 再更新"的循环；用目录名比较不会。
    - TASK-10 仍可以用 InformationalVersion 做界面显示。预览模式传 `Options.Disabled = true`，得到 `NotApplicable`。
  - **`previous` 写的是正在运行的版本**，而不是"旧 current"。正常情况下两者相同；不同的情况是用户绕过引导器直接打开了旧目录，或者旧 current 本身尚未确认。正在运行的版本至少已经证明能运行到自更新这一步，作为回退目标更可靠，目录也一定存在。
  - **`BlocksLogin` 也包括 `Failed`**：
    - `Failed` 只来自 `PrepareAsync`，表示"已知有新版本但还没准备好"。按"一律强制"，此时同样禁止登录；否则一次下载失败就能绕过强制更新。
    - 检查阶段的失败（网关错误、签名无效、信任根未配置）没有已知的新版本，不阻塞。
    - `Failed` 后可以直接再调 `PrepareAsync` 重试。有测试覆盖：CDN 恢复后重试成功。
  - **下载**：做法照搬 `ObjectDownloader`，但没有直接复用它。原因是它固定写 `.dnfupdate/staging/`，而内容更新提交后会清空那个目录；这里的目标是 `launcher/staging/`。
    - 响应处理：206 且起点相符才追加；200 从头写；416 且长度等于安装包大小时直接校验。
    - 每次读取单独计时 30 秒。
    - 断线时如果 `.part` 比历史最长更长，不计失败。
    - 内容不符（超长、416 但长度不符、sha 不符）时删掉 `.part` 并计一次失败。
    - 重试 3 次，退避 1s、2s、4s。
    - 404 按传输失败重试，不像内容对象那样立即报 `object_missing`：安装包地址是签名配置里的固定地址，没有"重新检查"可做。
    - 重试用尽时：期间出现过内容不符，就报 `package_invalid` 并删掉 `.part`；否则报 `download_failed` 并保留 `.part`。这样当配置里的大小比实际大时，即使最后一次失败表现为"下载不完整"，也能正确报 `package_invalid`。
    - 暂存文件以 sha256 命名，同一版本换了安装包内容时，不会续传到旧的 `.part` 上。
  - **启动器配置的内容校验**：签名有效之后，按网关 `ValidateLauncher` 的规则检查：版本合法、sha256 合法、size > 0。地址规则更严：用 `ContentManifestRules.IsAllowedObjectBase`，只允许 https，http 只限本机，不能带用户信息和查询串。不合法时报 `invalid_manifest`。
  - **解压防护**：先检查全部条目，再写任何文件。以下任一情况整体失败，报 `package_invalid`，并删掉 `.tmp` 与暂存包：
    - 条目名含 `:` 或 NUL，或以 `/`、`\` 开头；
    - 规范化后不在目标目录下（另有长度检查兜底：规范化后等于或短于根目录的文件条目同样拒绝）；
    - 同一路径重复（忽略大小写）；
    - 根目录下没有 `Dfo.Launcher.exe`。
  - **`ConfirmStartup` 的并发与保护**：
    - 读改写指针、清理、替换引导器都在同一把锁内，`PrepareAsync` 的改名和写指针也用这把锁。
    - 正在准备时（`Downloading` 或 `ReadyToRestart`）只确认、不清理，避免删掉正在写的 `.part` 或 `.tmp`。
    - 指针指向别的版本时返回 `NotCurrent`，什么也不做。这样，旧版本在新版本准备好之后才完成自检时，不会把从未启动过的新版本标成已确认（有测试）。
    - 指针缺失或损坏时，以正在运行的版本重建为已确认。
    - 写指针失败时返回 `WriteFailed`，不做清理，下次由引导器继续计数。
    - 清理保留 current、previous 和正在运行的版本，删除其余所有 `app-*` 目录，包括 `app-*.tmp` 和名字不是合法版本的 `app-x`。同时删除 `current.json.*.tmp` 残留和 staging 顶层文件，但待准备新版本的 `.part` 保留以便续传，staging 下的子目录不动。删除前先清除只读属性；目录本身是链接时只删链接。
    - 引导器比较 sha256，不同或游戏目录中缺失时才替换：写临时文件、刷盘、覆盖改名。被占用就跳过并删掉临时文件，下次确认再试（有测试）。
  - **`RestartIntoBootstrapper`**：游戏目录中的引导器缺失时，先从新版本目录复制一份再启动。进程启动可通过 `Func<ProcessStartInfo, bool>` 注入。没能启动时返回 false，不抛异常。
  - **引导器的细节**：
    - "可回退"指：`previous` 非空、与 `current` 不是同一目录，且目录里有 `Dfo.Launcher.exe`。
    - `current` 的 exe 缺失且不能回退时，按"选最高版本"恢复，不直接报缺失。
    - `current.json` 被占用读不了时，重试 5 次、间隔 100ms；仍读不了就按最高版本启动，但不改写指针。
    - 写指针失败不阻止启动：能启动比计数重要，代价是这一次失败没有计入。
    - 一直没有可回退版本时，`attempts` 会持续累加，上限设为 1000，防止溢出。
    - 参数用 `ProcessStartInfo.ArgumentList` 传递，含空格或引号的路径和参数都能正确转义。真实 exe 冒烟验证过含空格的游戏目录。
  - **ILCompiler 版本覆盖**（新增的依赖处理）：
    - SDK 10.0.302 自带的 ILCompiler 和 NativeAOT 运行时包是 10.0.10。NuGet 审计因 GHSA-p3jp-9v83-76w9 报 NU1903：这是 .NET Brotli 解码越界写，高危，10.0.14 修复。在 `TreatWarningsAsErrors` 下，连 `dotnet build` 都会失败。
    - 引导器会把运行时静态链接进 exe，所以我没有压掉审计，而是在引导器 csproj 里对 `KnownILCompilerPack` 做 `Update`，改用 10.0.14。
    - 已从 `link.rsp` 和 `ilc.rsp` 核实：ILCompiler 和 `Microsoft.NETCore.App.Runtime.NativeAOT.win-x64` 都是 10.0.14。
    - `Directory.Packages.props` 未改。SDK 升级到自带 10.0.14 或更高版本后，可以删掉这一段。
  - **测试怎么引用引导器**：引导器和 Updates 编译的是同一份 `CurrentPointer`、`LauncherLayout` 源文件，测试项目同时引用两者会产生类型冲突，所以给引导器的引用加了外部别名 `bootstrapper`。测试一律用 Updates 的类型读写 `current.json`，顺带验证两边对同一个文件的理解一致。

- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 警告，0 错误。
  - `dotnet test DNF-JP-86-Launcher.slnx` 连跑两次，全部通过，结果一致：79 + 321 + 605。Updates.Tests 原为 465，新增 140。
  - `dotnet publish Launcher/Dfo.Launcher.Bootstrapper -c Release -r win-x64`：
    - 先清掉 `obj/Release`、`bin/Release` 再发布；NativeAOT 成功（输出 "Generating native code"），0 警告。
    - `publish/` 下只有 `DfoLauncher.exe`（1,626,112 字节，约 1.55 MiB）和 pdb。
    - **本机环境注意**：本机 PATH 里没有 `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer`。VS2022 装在 `E:\VisualStudio2022`，它的 `vcvarsall` 按名字调用 `vswhere.exe`；找不到时，报错文字会混进链接器路径，表现为 MSB3073（退出码 123）。把该目录加进 PATH 后即可发布，上面的结果就是这样得到的。这是机器环境问题，不是项目问题，但一键环境脚本（RQ-053）发布引导器时需要处理。
  - **真实 exe 冒烟**：
    - 准备：在路径含空格的临时游戏目录放入 AOT 版 `DfoLauncher.exe`；`app-1.0.0`、`app-1.1.0` 各放一份假游戏程序（会记录启动参数），改名为 `Dfo.Launcher.exe`；`current.json` 写为 `{1.1.0, 1.0.0, false, 0}`。
    - 操作：带 `--from-update "a b"` 运行引导器。
    - 结果：退出码 0；启动的是 `app-1.1.0`；参数为 `--game-dir <游戏目录> --from-update "a b"`；工作目录为游戏目录；`attempts` 变为 1。
  - **测试覆盖**（任务文件列出的项都有）：
    - **准备新版本**：
      - `app-1.1.0/` 的内容与发布源逐文件相同；
      - 指针为 `{1.1.0, 1.0.0, false, 0}`；staging 已清空；进度最终等于总字节数；
      - 状态序列为 `Checking → UpdateRequired → Downloading → ReadyToRestart`，后三个状态的 `BlocksLogin` 都为 true，`Checking` 为 false。
    - **报 `package_invalid`，且指针字节不变、没有新目录、staging 为空**：
      - sha 不符；
      - size 大 1 或小 1；
      - 7 种越界条目：`../`、`sub/../../`、反斜杠、前导 `/`、`C:/`、前缀相同的兄弟目录 `../app-1.1.0.tmp2/`、长路径逃逸；
      - 包内根目录下没有 `Dfo.Launcher.exe`。
    - **检查阶段**：
      - 换钥签名、篡改已签字段：`InvalidManifest` + `invalid_signature`，且没有请求安装包；
      - 签名有效但内容不合法（非本机 http、带用户信息、带查询串、ftp、坏 sha、size 为 0、带 `-beta` 的版本号）：`invalid_manifest`；
      - 信任根未配置：`TrustNotConfigured`，网关请求数为 0；
      - 同版本、`1.0` 对 `1.0.0`、更旧版本：`UpToDate`；
      - `no_version`：`UpToDate`；
      - 网关返回 500：`GatewayError`，不阻塞登录。
    - **不适用**：以下情况都是 `NotApplicable`，网关请求数为 0，确认也返回 `NotApplicable`：
      - 程序目录在 `launcher/` 之外；
      - 程序目录是 `launcher/tools`、`app-1.0.0.tmp` 或游戏目录本身；
      - 设置了 `Disabled`；
      - 没有 `current.json`。
    - **续传、重试与取消**：
      - 预置一半的 `.part`：只请求一次，带 `Range: bytes=<一半>-`，返回 206；
      - 两次断线（每次 8 KB 后断）：共 3 次请求，Range 依次为无、`8192-`、`16384-`；
      - 安装包 404：4 次请求后报 `download_failed`，`BlocksLogin` 为 true；恢复文件后重试成功；
      - 下载卡住时调用者取消：回到 `UpdateRequired`，`.part` 恰为 8192 字节，再次准备时从 8192 续传；
      - 下载中再调 `CheckAsync`：抛异常；
      - 中断残留（旧的 `app-1.1.0` 含只读文件、半截的 `.tmp`）被替换为干净目录；
      - 指针已指向目标时不再解压。
    - **`RestartIntoBootstrapper`**：
      - 未就绪时抛异常；
      - 就绪后以 `--from-update` 启动游戏目录中的引导器，工作目录为游戏目录，`UseShellExecute=false`；
      - 引导器缺失时，从新版本补上后再启动；
      - 新版本也不带引导器时返回 false。
    - **`ConfirmStartup`**：
      - 清理后只剩 current、previous 和非 `app-*` 目录，删除列表精确；staging 顶层清空、子目录保留；指针的临时文件被清除；
      - 无改动时不重写指针，字节与修改时间都不变；
      - 引导器：不同时替换，相同时不替换，缺失时补上，版本目录不带引导器时不动；被占用时跳过且不留临时文件，解除占用后下次确认时替换；
      - 指针指向别的版本：`NotCurrent`，指针与目录都不变；
      - 损坏的指针（空、`{`、`../x`）按正在运行的版本重建；
      - 指针被占用：`WriteFailed`，且不清理；
      - 待准备新版本的 `.part` 被保留；
      - 准备过程中确认：不清理，准备照常完成。
    - **引导器决策**：
      - 未确认版本：第 1、2 次启动时 `attempts` 依次变为 1、2，仍启动新版本；第 3 次回退为 `{1.0.0, null, true, 0}`；第 4 次按已确认启动；
      - 已确认的版本直接启动，指针的字节与修改时间不变；
      - 没有指针时，从 `1.2`、`1.9.0`、`1.10.0`、无 exe 的 `2.0.0`、`3.0.0.tmp`、`app-x` 中选出 `1.10.0` 并写入；
      - 5 种损坏的指针都按缺失处理；
      - exe 缺失时回退；exe 缺失且没有 previous 时选最高版本；
      - 什么都没安装：`Missing`，不写指针；
      - 没有回退目标时继续计数（2 → 3）；`previous` 等于 `current` 时不算回退目标；
      - 参数为 `--game-dir <规范化目录>`，后面原样追加用户参数（含空格、引号）；
      - 指针读不了时按最高版本启动、不改写；指针写不了时仍然启动，并报告 `PointerWritten=false`。
    - **完整流程**（AC-038 的逻辑部分）：
      - 准备 → 引导器启动 1.1.0（未确认）→ 1.1.0 检查为 `UpToDate` 并确认 → 删掉 `app-0.9.0`，引导器替换为新版本附带的 → 下次按已确认启动。
      - 新版本始终不确认 → 第 3 次启动时回退 → 旧版本确认后删掉 `app-1.1.0`，只剩 `app-1.0.0`；旧版本再检查时仍是 `UpdateRequired`（一律强制）。
    - **共用代码与规则一致性**：
      - `LauncherVersion` 与 `ReleaseVersion` 在 23 个样例（合法与非法都有）上的判定和比较结果完全一致；
      - 24 种损坏的指针内容都判为 `Corrupt`；
      - 文件被占用时写入失败，原内容不变，不留临时文件。
  - **变异检查**（临时改动代码，确认测试确实能拦住，之后已还原）：
    - 去掉解压时的根目录前缀检查：兄弟目录、长路径两个 zip-slip 用例失败；
    - 回退条件改为 `attempts > 2`：回退测试和流程测试失败；
    - 去掉 `NotCurrent` 判断：对应测试失败。

- **Remaining**：
  - **TASK-10 接线要点**：
    - 构造时 `gameDirectory` 取 `--game-dir`，`AppDirectory` 用默认值即可；预览模式传 `Disabled = true`。
    - `Changed` 在锁内同步触发，需要异步投递到界面线程。
    - `BlocksLogin` 为 true 时，禁止登录、开始游戏和内容更新。
    - 窗口显示并完成首次检查后，调用 `ConfirmStartup`。
    - "立即重启"调用 `RestartIntoBootstrapper()`：返回 true 后退出进程；返回 false 时提示玩家手动重新打开。
    - 新进程启动时旧进程可能还没退出。如果界面有单实例互斥，需要让带 `--from-update` 的实例等待旧实例退出。
  - **一律强制与坏版本的循环（需要用户裁定）**：
    - 新版本启动即崩溃时，第 3 次启动会回退到旧版本；但网关上的有效版本仍是新版本，旧版本又会被强制更新，如此循环。
    - 每一轮玩家都无法登录，直到运营发布修复版本或撤下该版本。
    - 这是"一律强制"与"失败回退"叠加的必然结果，已有测试固定了这一行为。
    - 如果希望回退后不再自动更新到同一版本（例如记录"已回退的版本"），需要用户决定，本单元没有做。
  - **并发保护只在进程内**：同时打开两个启动器实例、各自准备或确认时，没有跨进程互斥。
  - **交给 TASK-11（e2e）与一键环境脚本**：
    - 真实进程的端到端验证（AC-038）；
    - 启动器发布目录要放入 AOT 版 `DfoLauncher.exe`，新版本确认后才能替换引导器；
    - 发布引导器时处理上面提到的 `vswhere` PATH 问题。
  - **交给文档单元补进设计稿第 5 节**：
    - `current.json` 增加 `attempts`；
    - `previous` 取正在运行的版本；
    - 当前版本以目录名为准；
    - `Failed` 同样阻塞登录；
    - staging 文件以 sha256 命名；
    - ILCompiler 版本覆盖。

### 快速评审

- 第 1 轮：approved，没有阻塞问题。中断恢复、回退、解压安全、引导器自替换都核对过；两处偏离计划也合理：运行版本以目录名为准，previous 指正在运行的版本。
- 非阻塞建议的去向：
  - 并入 TASK-12：建议 1（指针损坏后恢复时，有多个版本就写 `confirmed: false`）、建议 3（解压总大小加上限；文件与目录同名时归为 `package_invalid`）、建议 4（只在 SDK 自带的 ILCompiler 版本低于 10.0.14 时才覆盖）、建议 5（清理引导器替换留下的临时文件）。
  - 建议 2（新引导器本身有逻辑错误时没有兜底）：在 e2e 中用新版本附带的引导器实际启动一次，并在设计稿中记录这项残留风险。
  - 交给 TASK-10：确认启动不能依赖网关是否可达；带 `--from-update` 启动的实例要先等旧实例退出。
- 等用户裁定：在"一律强制"之下，坏版本会触发"回退 → 再次强制更新"的循环。
