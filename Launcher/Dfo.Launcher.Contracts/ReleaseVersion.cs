using System.Diagnostics.CodeAnalysis;

namespace Dfo.Launcher.Contracts;

/// <summary>
/// 由点分隔的 1–4 段非负整数版本号（如 <c>0.2.14</c>）。按段比较，缺失的段视为 0，
/// 所以 <c>1.4</c> 等于 <c>1.4.0</c>。不支持预发布后缀；除 <c>0</c> 外不允许前导零。
/// </summary>
public sealed class ReleaseVersion : IComparable<ReleaseVersion>, IEquatable<ReleaseVersion>
{
    public const int MaxSegments = 4;

    private readonly int[] segments;
    private readonly string text;

    private ReleaseVersion(int[] segments, string text)
    {
        this.segments = segments;
        this.text = text;
    }

    public IReadOnlyList<int> Segments => this.segments;

    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out ReleaseVersion? version)
    {
        version = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var parts = text.Split('.');
        if (parts.Length > MaxSegments)
        {
            return false;
        }

        var values = new int[MaxSegments];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0 || (part.Length > 1 && part[0] == '0'))
            {
                return false;
            }

            var value = 0L;
            foreach (var c in part)
            {
                if (c is < '0' or > '9')
                {
                    return false;
                }

                value = (value * 10) + (c - '0');
                if (value > int.MaxValue)
                {
                    return false;
                }
            }

            values[i] = (int)value;
        }

        version = new ReleaseVersion(values, text);
        return true;
    }

    public static ReleaseVersion Parse(string text) =>
        TryParse(text, out var version)
            ? version
            : throw new FormatException($"'{text}' 不是合法的版本号。");

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        for (var i = 0; i < MaxSegments; i++)
        {
            var result = this.segments[i].CompareTo(other.segments[i]);
            if (result != 0)
            {
                return result;
            }
        }

        return 0;
    }

    public bool Equals(ReleaseVersion? other) => other is not null && this.CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is ReleaseVersion other && this.Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(this.segments[0], this.segments[1], this.segments[2], this.segments[3]);

    /// <summary>返回解析时的原文。</summary>
    public override string ToString() => this.text;

    public static bool operator ==(ReleaseVersion? left, ReleaseVersion? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(ReleaseVersion? left, ReleaseVersion? right) => !(left == right);

    public static bool operator <(ReleaseVersion? left, ReleaseVersion? right) => Compare(left, right) < 0;

    public static bool operator <=(ReleaseVersion? left, ReleaseVersion? right) => Compare(left, right) <= 0;

    public static bool operator >(ReleaseVersion? left, ReleaseVersion? right) => Compare(left, right) > 0;

    public static bool operator >=(ReleaseVersion? left, ReleaseVersion? right) => Compare(left, right) >= 0;

    private static int Compare(ReleaseVersion? left, ReleaseVersion? right) =>
        left is null ? (right is null ? 0 : -1) : left.CompareTo(right);
}
