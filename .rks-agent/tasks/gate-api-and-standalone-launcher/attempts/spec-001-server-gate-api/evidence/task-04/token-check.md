# TASK-04 token 泄露检查

token 只在工具进程内存与 Host 子进程环境中存在，运行结束后不可再取回，因此按 token 的形状搜索：
两个工具的 token 都是 32 个随机字节的 base64url（无填充），恰为 43 个 `[A-Za-z0-9_-]` 字符
（GameplayLoad：`RandomNumberGenerator.GetBytes(32)` 后去掉 `=` 并替换 `+/`；WireSmoke：`secrets.token_urlsafe(32)`）。
任何一次泄露都会被下面第一条搜索命中。

搜索范围：本目录（入库摘要）与会话临时目录下的全部原始产物（Host 全量日志、帧归档、outbound-frames、控制台输出）。

```
grep -rnoE '(^|[^A-Za-z0-9_-])[A-Za-z0-9_-]{43}([^A-Za-z0-9_-]|$)' <dir> | wc -l
grep -rniE 'Bearer|Authorization|GateToken' <dir>        # 排除 runs.md 与本文件中的说明文字
```

| 范围 | 43 字符 base64url 串 | Bearer / Authorization / GateToken |
|---|---|---|
| `evidence/task-04/` | 0 | 0 |
| 原始产物目录 | 0 | 0 |

辅助核对：原始产物中长度不小于 30 的同字符集串只有类型名（如 `DropDrawMultiplierDomainService`）。

结论：token 未出现在任何日志、产物或 evidence 中；两条运行命令本身也不含 token。
