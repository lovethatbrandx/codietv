namespace Codie.Companion.Capture.Subtitles;

public sealed record SubtitleLine
{
    public required TimeSpan Start { get; init; }

    public required TimeSpan End { get; init; }

    public required string Text { get; init; }
}

/// <summary>How a window query resolved (STRUCTURE.md §3.2 / Q3).</summary>
public enum SubtitleWindowStatus
{
    /// <summary>Usable text cues were parsed and windowed (the window itself may still be empty).</summary>
    Ok = 0,

    /// <summary>No subtitle candidate existed for this media source.</summary>
    NoSubtitleFound,

    /// <summary>Only bitmap codecs (PGS/VobSub/DVB) were available — logged and skipped, never OCR'd.</summary>
    BitmapSkipped,

    /// <summary>An embedded text stream exists but ffmpeg extraction to SRT failed.</summary>
    ExtractionFailed,

    /// <summary>A subtitle file was found but yielded no parseable cues.</summary>
    ParseFailed,
}

/// <summary>
/// Ordered <c>{start, end, text}</c> lines covering
/// <c>[position − lookBehind, position + lookAhead]</c>, with how the query resolved.
/// </summary>
public sealed record SubtitleWindow
{
    public static SubtitleWindow None { get; } = new()
    {
        Lines = Array.Empty<SubtitleLine>(),
        Status = SubtitleWindowStatus.NoSubtitleFound,
    };

    public IReadOnlyList<SubtitleLine> Lines { get; init; } = Array.Empty<SubtitleLine>();

    public SubtitleWindowStatus Status { get; init; }

    /// <summary>Diagnostic detail (codec or file that was skipped/failed).</summary>
    public string? Detail { get; init; }
}

public sealed record SubtitleWindowOptions
{
    public TimeSpan LookBehind { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan LookAhead { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Manual timing compensation (<c>SubtitleOffsetSeconds</c>): added to cue times before
    /// windowing. Jellyfin per-client subtitle delays are invisible to the plugin (§3.2).
    /// </summary>
    public double OffsetSeconds { get; init; }

    /// <summary>Preferred language tag (e.g. "eng"); null/empty = auto (first usable candidate).</summary>
    public string? LanguagePreference { get; init; }

    public static SubtitleWindowOptions Default { get; } = new();
}
