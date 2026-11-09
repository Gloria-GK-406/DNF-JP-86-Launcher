# TASK-01 — 抽出共享启动库，联网版改为引用

## Task Unit Contract

- Revision: 1
- Outcome and references：新增 `Launcher/Dfo.Launcher.Launching`（类库）和 `Launcher/Dfo.Launcher.Launching.Tests`（测试）。联网版删除 `Launching/GameLauncher.cs`，改为引用共享库，行为与测试结果不变。对应 Plan TASK-01，Spec RQ-001、AC-001。
- Owned boundary：
  - 新建上述两个项目；
  - `Launcher/Dfo.Launcher/Dfo.Launcher.csproj`；
  - 删除 `Launcher/Dfo.Launcher/Launching/GameLauncher.cs`；
  - 迁出 `Launcher/Dfo.Launcher.Tests/Launching/GameLauncherTests.cs`；
  - `DNF-JP-86-Launcher.slnx`。
- Required checks：
  - `dotnet build DNF-JP-86-Launcher.slnx` 零警告；
  - `dotnet test DNF-JP-86-Launcher.slnx` 全部通过。其中 `GameLauncherTests` 的用例数与迁移前一致（8 个 Fact/Theory，按实际计数）；`Dfo.Launcher.Tests` 的测试数减去迁出的用例数后，其余全部通过。
- Dependencies：无。
- Result review：not-required。理由：这是机械搬迁，迁移前后的测试全量覆盖了原行为，任何遗漏或改动都会在编译或测试中暴露；联网版的行为由它自己的全部测试守护。

## Detailed Plan

工作目录 `E:\Project\DNF\DNF-JP-86-Launcher`。

1. **新建共享库 `Launcher/Dfo.Launcher.Launching/Dfo.Launcher.Launching.csproj`**
   - SDK 用 `Microsoft.NET.Sdk`，`TargetFramework` 为 `net10.0`，与 Contracts 一致，可被 Windows TFM 的项目引用。
   - `RootNamespace` 为 `Dfo.Launcher.Launching`。
   - 引用 `..\Dfo.Launcher.Contracts\Dfo.Launcher.Contracts.csproj`。
   - 用 `git mv` 把 `Launcher/Dfo.Launcher/Launching/GameLauncher.cs` 移到 `Launcher/Dfo.Launcher.Launching/GameLauncher.cs`，内容不变，保持原有的编码、BOM 与换行。
   - `System.Diagnostics`、`System.IO` 等 using 照原样保留，确认 ImplicitUsings 下零警告。

2. **新建测试项目 `Launcher/Dfo.Launcher.Launching.Tests/Dfo.Launcher.Launching.Tests.csproj`**
   - `net10.0`，xunit 模板参照 `Dfo.Launcher.Updates.Tests.csproj` 的包与设置。
   - 引用共享库。
   - 用 `git mv` 把 `Dfo.Launcher.Tests/Launching/GameLauncherTests.cs` 移过来，命名空间改为 `Dfo.Launcher.Launching.Tests`。
   - 如果测试依赖 `Usings.cs` 中的 global using，例如 `Xunit`，就在新项目里补一个同样的 `Usings.cs`。

3. **联网版**
   - `Dfo.Launcher.csproj` 增加对共享库的 `ProjectReference`。
   - 其余代码中的 `using Dfo.Launcher.Launching;` 保持不变。
   - `Dfo.Launcher.Tests` 中其他用到这些类型的地方（`ShellTestDoubles`、`LauncherShellTests`）通过传递引用继续可用。
   - 如有 `InternalsVisibleTo` 相关的编译错误，说明原文件中有 internal 类型被测试使用，需要把它们记入 Result 并做最小处理。预计不会出现，因为原类型都是 public。

4. **解决方案**：`slnx` 中加入两个新项目。

5. **检查**：按 Required checks 执行。在 Result 中记录迁移前后的测试数对照。

## Result

- Outcome：done（第 1 轮，基于 HEAD `2573275`，改动未提交）。
- Changed：
  - 新增 `Launcher/Dfo.Launcher.Launching/Dfo.Launcher.Launching.csproj`（`net10.0`，`RootNamespace` 为 `Dfo.Launcher.Launching`，引用 Contracts）。
  - `git mv Launcher/Dfo.Launcher/Launching/GameLauncher.cs → Launcher/Dfo.Launcher.Launching/GameLauncher.cs`，内容零改动（rename 相似度 100%，UTF-8 无 BOM、CRLF 保持）。
  - 新增 `Launcher/Dfo.Launcher.Launching.Tests/Dfo.Launcher.Launching.Tests.csproj`，包与设置照抄 `Dfo.Launcher.Updates.Tests.csproj`，只引用共享库。
  - `git mv Launcher/Dfo.Launcher.Tests/Launching/GameLauncherTests.cs → Launcher/Dfo.Launcher.Launching.Tests/GameLauncherTests.cs`，仅把命名空间从 `Dfo.Launcher.Tests.Launching` 改为 `Dfo.Launcher.Launching.Tests`（1 行，CRLF 保持）。
  - `Launcher/Dfo.Launcher/Dfo.Launcher.csproj` 增加对共享库的 `ProjectReference`；`DNF-JP-86-Launcher.slnx` 加入两个新项目。
  - 原来的 `Launching/` 空目录已删除。联网版其余代码与 `Dfo.Launcher.Tests` 的其他文件未改动，`using Dfo.Launcher.Launching;` 经项目引用继续解析。
- Why：
  - Xunit 的全局 using 用 csproj 的 `<Using Include="Xunit" />`，没有新建 `Usings.cs`。这和计划第 2 步要参照的 `Updates.Tests` 写法一致，效果相同。`System.IO` 由 `Microsoft.NET.Sdk` 的 ImplicitUsings 提供，不需要再补。
  - 没有出现 `InternalsVisibleTo` 相关错误，迁移的类型都是 public。
- Checks：
  - `dotnet build DNF-JP-86-Launcher.slnx --no-incremental`：0 个警告，0 个错误。
  - `dotnet test DNF-JP-86-Launcher.slnx`，迁移前后对照：

    | 测试程序集 | 迁移前 | 迁移后 |
    |---|---|---|
    | Dfo.Launcher.Tests | 163（其中 `GameLauncherTests` 13） | 150（163 − 13） |
    | Dfo.Launcher.Launching.Tests | — | 13 |
    | Dfo.Launcher.Gateway.Tests | 341 | 341 |
    | Dfo.Launcher.Updates.Tests | 692 | 692 |
    | 合计 | 1196 | 1196 |

    全部通过，没有失败或跳过。`GameLauncherTests` 共 8 个测试方法：6 个 Fact，以及 2 个 Theory（分别有 4 组和 3 组数据），合计 13 个用例。迁移前的数字用 `--filter FullyQualifiedName~Dfo.Launcher.Tests.Launching.GameLauncherTests` 实测得到。
  - `git diff HEAD -M --stat`：`GameLauncher.cs` 为纯重命名，0 行变化；`GameLauncherTests.cs` 为重命名加 1 行修改。
