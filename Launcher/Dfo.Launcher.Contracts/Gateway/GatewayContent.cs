namespace Dfo.Launcher.Contracts.Gateway;

/// <summary><c>GET api/launcher/v2/notices</c> 返回的一条公告。</summary>
public sealed record NoticeItem
{
    public required long Id { get; init; }

    public required string Title { get; init; }

    public required string Body { get; init; }

    public required DateTimeOffset PublishedAt { get; init; }
}

/// <summary><c>GET api/launcher/v2/events</c> 返回的一个进行中的活动。</summary>
public sealed record EventItem
{
    public required long Id { get; init; }

    public required string Name { get; init; }

    public required string Summary { get; init; }

    public DateTimeOffset? StartsAt { get; init; }

    public DateTimeOffset? EndsAt { get; init; }

    /// <summary>是否进入首页轮播。</summary>
    public required bool Carousel { get; init; }
}

/// <summary><see cref="ChangelogEntry.Kind"/> 的取值。</summary>
public static class ChangelogKinds
{
    public const string Content = "content";
    public const string Launcher = "launcher";
}

/// <summary><c>GET api/launcher/v2/changelog</c> 的一页，条目新的在前。</summary>
public sealed record ChangelogPage
{
    public required IReadOnlyList<ChangelogEntry> Items { get; init; }

    /// <summary>页码，从 1 开始。</summary>
    public required int Page { get; init; }

    public required int PageSize { get; init; }

    /// <summary>全部条目数。</summary>
    public required int Total { get; init; }
}

public sealed record ChangelogEntry
{
    /// <summary><see cref="ChangelogKinds"/> 之一。</summary>
    public required string Kind { get; init; }

    public required string Version { get; init; }

    public required DateTimeOffset AddedAt { get; init; }

    /// <summary>添加版本时附带的更新内容文本，原样保存。</summary>
    public required string Notes { get; init; }
}
