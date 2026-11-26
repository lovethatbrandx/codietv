namespace Codie.Companion.Reactions;

public enum PlaybackState
{
    Playing = 0,
    Paused,
    Stopped,
}

/// <summary>Identity of what is playing (STRUCTURE.md F4).</summary>
public sealed record MediaItemInfo
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public string? SeriesTitle { get; init; }

    public int? Season { get; init; }

    public int? Episode { get; init; }

    public int? Year { get; init; }

    public string? Synopsis { get; init; }

    /// <summary>
    /// Series continuity key for the 15 s stop→start hold (null for movies — a movie stop
    /// clears the log immediately; Q5).
    /// </summary>
    public string? SeriesKey { get; init; }
}

/// <summary>What the plugin observed at a playback event. No Jellyfin types (§3.3).</summary>
public sealed record PlaybackSignal
{
    public required string SessionId { get; init; }

    public required string UserId { get; init; }

    /// <summary>Display name when known — lets tools say who is watching (Q5).</summary>
    public string? UserName { get; init; }

    public required MediaItemInfo Item { get; init; }

    public required TimeSpan Position { get; init; }

    public required PlaybackState State { get; init; }
}
