// 本文件同时编译进 Dfo.Launcher.Updates 与引导器 Dfo.Launcher.Bootstrapper（NativeAOT）：
// 只能用 BCL，不能引用 Contracts，JSON 用 Utf8JsonReader/Utf8JsonWriter 手写，不用反射序列化。
using System.Text.Json;

namespace Dfo.Launcher.Updates.SelfUpdate;

/// <summary><see cref="CurrentPointer.Read"/> 的结果。</summary>
public enum CurrentPointerStatus
{
    Valid,

    /// <summary>文件不存在（含 <c>launcher/</c> 目录不存在）。</summary>
    Missing,

    /// <summary>内容解析不了或不合法：按缺失处理。</summary>
    Corrupt,
}

public sealed record CurrentPointerReadResult(CurrentPointerStatus Status, CurrentPointer? Pointer);

/// <summary>
/// 版本指针 <c>launcher/current.json</c>（BD-007）：<c>{ current, previous, confirmed, attempts }</c>。
/// <list type="bullet">
/// <item><see cref="Current"/>：引导器要启动的版本；</item>
/// <item><see cref="Previous"/>：回退目标，可空；</item>
/// <item><see cref="Confirmed"/>：<see cref="Current"/> 已经成功启动过（窗口显示并完成自检）；</item>
/// <item><see cref="Attempts"/>：未确认时引导器已启动它的次数。</item>
/// </list>
/// 写入是原子的：先写同目录的临时文件并刷到磁盘，再用 <see cref="File.Move(string, string, bool)"/> 覆盖改名
/// （同卷上是一次带 REPLACE_EXISTING 的 MoveFileEx），任何时刻中断，读者看到的要么是旧内容、要么是新内容。
/// </summary>
public sealed record CurrentPointer(string Current, string? Previous, bool Confirmed, int Attempts)
{
    /// <summary>超过这个大小的文件直接视为损坏，不读入内存。</summary>
    public const int MaxFileBytes = 64 * 1024;

    private const string CurrentProperty = "current";
    private const string PreviousProperty = "previous";
    private const string ConfirmedProperty = "confirmed";
    private const string AttemptsProperty = "attempts";

    /// <summary>
    /// 读取指针。文件不存在 → <see cref="CurrentPointerStatus.Missing"/>；内容不合法 → <see cref="CurrentPointerStatus.Corrupt"/>。
    /// 其他读文件错误（被占用、无权限）照常抛出，由调用者决定是否重试。
    /// </summary>
    public static CurrentPointerReadResult Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        byte[] bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxFileBytes)
            {
                return new CurrentPointerReadResult(CurrentPointerStatus.Corrupt, null);
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new CurrentPointerReadResult(CurrentPointerStatus.Missing, null);
        }

        return Parse(bytes) is { } pointer
            ? new CurrentPointerReadResult(CurrentPointerStatus.Valid, pointer)
            : new CurrentPointerReadResult(CurrentPointerStatus.Corrupt, null);
    }

    /// <summary>
    /// 解析 UTF-8 JSON（允许 BOM）。要求顶层是对象、<c>current</c> 为合法版本号、<c>confirmed</c> 为布尔；
    /// <c>previous</c> 可缺省或为 null，否则必须是合法版本号；<c>attempts</c> 可缺省（视为 0），否则为非负整数。
    /// 未知字段忽略；已知字段重复、类型不对或对象后还有内容时返回 null。
    /// </summary>
    public static CurrentPointer? Parse(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            utf8Json = utf8Json[3..];
        }

        try
        {
            var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = 16 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            string? current = null;
            string? previous = null;
            bool? confirmed = null;
            var attempts = 0;
            var seen = 0;
            while (true)
            {
                if (!reader.Read())
                {
                    return null;
                }

                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return null;
                }

                var flag = reader.ValueTextEquals(CurrentProperty) ? 1
                    : reader.ValueTextEquals(PreviousProperty) ? 2
                    : reader.ValueTextEquals(ConfirmedProperty) ? 4
                    : reader.ValueTextEquals(AttemptsProperty) ? 8
                    : 0;
                if (!reader.Read())
                {
                    return null;
                }

                if (flag == 0)
                {
                    reader.Skip();
                    continue;
                }

                if ((seen & flag) != 0)
                {
                    return null;
                }

                seen |= flag;
                switch (flag)
                {
                    case 1 when reader.TokenType == JsonTokenType.String:
                        current = reader.GetString();
                        break;
                    case 2 when reader.TokenType == JsonTokenType.Null:
                        previous = null;
                        break;
                    case 2 when reader.TokenType == JsonTokenType.String:
                        previous = reader.GetString();
                        break;
                    case 4 when reader.TokenType is JsonTokenType.True or JsonTokenType.False:
                        confirmed = reader.GetBoolean();
                        break;
                    case 8 when reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var value) && value >= 0:
                        attempts = value;
                        break;
                    default:
                        return null;
                }
            }

            // 根对象之后不允许再有内容（读到更多 token 或非法字节都会抛 JsonException）。
            if (reader.Read())
            {
                return null;
            }

            if (!LauncherVersion.IsValid(current) || confirmed is null || (previous is not null && !LauncherVersion.IsValid(previous)))
            {
                return null;
            }

            return new CurrentPointer(current!, previous, confirmed.Value, attempts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>缩进的 UTF-8 JSON（无 BOM，LF 换行）。</summary>
    public byte[] ToUtf8Json()
    {
        this.Validate();
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteString(CurrentProperty, this.Current);
            if (this.Previous is null)
            {
                writer.WriteNull(PreviousProperty);
            }
            else
            {
                writer.WriteString(PreviousProperty, this.Previous);
            }

            writer.WriteBoolean(ConfirmedProperty, this.Confirmed);
            writer.WriteNumber(AttemptsProperty, this.Attempts);
            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    /// <summary>
    /// 原子写入（见类注释）。目录不存在时创建。失败时删掉临时文件并抛出，原文件不变。
    /// 内容不合法（版本号不合法、次数为负）时抛 <see cref="ArgumentException"/>，不写任何东西。
    /// </summary>
    public static void Write(string path, CurrentPointer pointer)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(pointer);
        var bytes = pointer.ToUtf8Json();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = $"{path}.{Guid.NewGuid():N}{LauncherLayout.TempSuffix}";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 残留的临时文件不影响读取，确认启动时会清理。
            }

            throw;
        }
    }

    /// <summary>临时文件名形如 <c>current.json.&lt;32 位十六进制&gt;.tmp</c>（清理残留用）。</summary>
    public static bool IsTemporaryFileName(string? name) =>
        name is not null
        && name.Length == LauncherLayout.CurrentFileName.Length + 1 + 32 + LauncherLayout.TempSuffix.Length
        && name.StartsWith(LauncherLayout.CurrentFileName + ".", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(LauncherLayout.TempSuffix, StringComparison.OrdinalIgnoreCase);

    private void Validate()
    {
        if (!LauncherVersion.IsValid(this.Current))
        {
            throw new ArgumentException($"current 不是合法版本号：{this.Current}");
        }

        if (this.Previous is not null && !LauncherVersion.IsValid(this.Previous))
        {
            throw new ArgumentException($"previous 不是合法版本号：{this.Previous}");
        }

        if (this.Attempts < 0)
        {
            throw new ArgumentException("attempts 不能为负。");
        }
    }
}
