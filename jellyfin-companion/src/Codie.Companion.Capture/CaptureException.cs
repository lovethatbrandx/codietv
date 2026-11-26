namespace Codie.Companion.Capture;

/// <summary>Typed failure categories for capture operations (STRUCTURE.md §3.2).</summary>
public enum CaptureErrorKind
{
    Unknown = 0,

    /// <summary>The media file (or an external subtitle file) does not exist / is not readable.</summary>
    FileNotFound,

    /// <summary>No ffmpeg binary could be located (override, Jellyfin config, well-known paths, PATH — all failed).</summary>
    FFmpegMissing,

    /// <summary>ffmpeg exceeded the configured timeout; the child process tree was killed.</summary>
    Timeout,

    /// <summary>The frame still exceeded the 1 MiB upload cap after the full quality ladder.</summary>
    Oversized,

    /// <summary>ffmpeg exited non-zero, produced no/invalid output, or the result was otherwise unusable.</summary>
    ProcessFailed,
}

/// <summary>
/// Typed capture error. Callers switch on <see cref="Kind"/> instead of parsing messages;
/// every grab is one-shot (Q11) — the engine skips on failure, never retries in the same tick.
/// </summary>
public sealed class CaptureException : Exception
{
    public CaptureException(CaptureErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public CaptureErrorKind Kind { get; }
}
