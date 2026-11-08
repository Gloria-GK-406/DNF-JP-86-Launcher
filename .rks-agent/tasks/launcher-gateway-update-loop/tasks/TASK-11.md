# TASK-11 — 网关跟进：服务端失联与无效原因改为中文分类

## Task Unit Contract

- Revision: 1
- Outcome and references：服务端探测（绑定与轮询）失败时，原因改为固定的中文分类短句，不再直接显示 .NET 的英文异常文本。来源是 TASK-06 评审的非阻塞建议 1。覆盖 RQ-012（健康状况及原因）和 RQ-061。
- Owned boundary：`Launcher/Dfo.Launcher.Gateway/Servers/GameServerClient.cs`，以及 `Launcher/Dfo.Launcher.Gateway.Tests/**`。
- Required checks：解决方案构建通过，全部测试通过。
- Dependencies：TASK-06
- Result review：not-required。改动只涉及一个方法的文本映射，分类本身不变（无效、失联的判定沿用 TASK-05）。新增的单测逐项断言映射结果，写错会直接失败。

## Detailed Plan

把 `GameServerClient` 中三处用到 `exception.Message` 的地方，改为调用一个 `DescribeFailure(HttpRequestError)` 映射：

| 错误 | 显示文字 |
|---|---|
| `ConnectionError` | 无法连接 |
| `NameResolutionError` | 域名解析失败 |
| `ResponseEnded` | 对方未返回响应就断开 |
| `InvalidResponse` / `HttpProtocolError` | 对方回应的不是 HTTP |
| `SecureConnectionError` | TLS 握手失败 |
| `VersionNegotiationError` | HTTP 版本协商失败 |
| `ConfigurationLimitExceeded` | 响应超出限制 |
| 其他错误或 IOException | 网络错误 |

超时的文字不变。补一个对 `DescribeFailure` 的理论测试，覆盖上表每一项，并确认现有断言 detail 的测试仍然通过。

## Result

- **Outcome**：done
- **Changed**：
  - `GameServerClient.DescribeFailure`：把失败分类映射为中文短句。
  - 原先探测失败时直接返回 `exception.Message`，三处都改为调用这个映射。其中 IOException 单独 catch，映射为"网络错误"。
  - 新增测试 `ProbeFailureTextTests`。
- **Checks**：
  - `dotnet build DNF-JP-86-Launcher.slnx` 通过，0 警告。
  - `dotnet test Launcher/Dfo.Launcher.Gateway.Tests`：321/321 通过（原 311 个，新增 10 个），原有断言 detail 的测试没有受影响。
