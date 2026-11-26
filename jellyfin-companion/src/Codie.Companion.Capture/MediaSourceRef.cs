namespace Codie.Companion.Capture;

/// <summary>
/// One candidate subtitle stream of a media source. Resolved by the plugin from the
/// playback session's MediaSourceId (ISO/BDMV/multi-version safe) — Capture never sees
/// a Jellyfin type (STRUCTURE.md §3.2).
/// </summary>
public sealed record SubtitleStreamRef
{
    /// <summary>Codec id as reported by the container (e.g. subrip, ass, hdmv_pgs_subtitle, dvd_subtitle).</summary>
    public required string Codec { get; init; }

    public string? Language { get; init; }

    public bool IsExternal { get; init; }

    /// <summary>Absolute path of the external subtitle file (pre path-substitution).</summary>
    public string? Path { get; init; }

    /// <summary>
    /// Jellyfin <c>MediaStream.Index</c> for an embedded stream — the GLOBAL stream index across
    /// all streams in the container (video + audio + subtitle), NOT the subtitle ordinal.
    /// ffmpeg <c>-map 0:s:N</c> wants the subtitle-stream ORDINAL: SubtitleWindowProvider derives
    /// it by ranking this value against every embedded subtitle stream in
    /// <see cref="MediaSourceRef.SubtitleStreams"/> — that list MUST contain every embedded
    /// subtitle stream of the container (unfiltered) or the ordinal resolves to the wrong stream.
    /// </summary>
    public int? EmbeddedStreamIndex { get; init; }
}

/// <summary>Identity of the media file actually playing, plus its subtitle candidates.</summary>
public sealed record MediaSourceRef
{
    public required string Path { get; init; }

    public string? Container { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>
    /// Every subtitle stream of the source — external AND embedded, unfiltered. The embedded
    /// entries' global indexes are what <c>-map 0:s:N</c> ordinal resolution ranks against
    /// (see <see cref="SubtitleStreamRef.EmbeddedStreamIndex"/>).
    /// </summary>
    public IReadOnlyList<SubtitleStreamRef> SubtitleStreams { get; init; } = Array.Empty<SubtitleStreamRef>();
}
