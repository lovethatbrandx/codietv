namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// D3(b): in-memory negative-state bookkeeping for embedded subtitle extraction failures —
/// keyed (source.Path, stream index), the cache's natural key, so a next episode
/// auto-misses (different key = no entry = attempts normally). Per key: attempt count plus
/// a short retry ladder (30 s → 120 s → give-up; internal constants, not config), so a
/// hung/failing ffmpeg is NOT re-run on every 1 s tick while the shared ffmpeg gate stays
/// uncontended. Failure-only: successes never commit here (<see cref="EmbeddedSubtitleCache"/>
/// stays success-only), and a give-up is per-session — in-memory only, never persisted;
/// <see cref="Reset"/> re-arms. Logging via <see cref="ICaptureLogger"/> (Warn-only): first
/// failure loud with full detail, attempts 2..N silent (state only — "quiet" means not
/// logging), exactly ONE give-up line at the transition into given-up.
/// </summary>
internal sealed class SubtitleExtractionBackoff
{
    /// <summary>First retry rung after the first failure.</summary>
    internal static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>Second retry rung after the second failure.</summary>
    internal static readonly TimeSpan SecondRetryDelay = TimeSpan.FromSeconds(120);

    /// <summary>Attempts before give-up: fail 1 → +30 s, fail 2 → +120 s, fail 3 → given up.</summary>
    internal const int MaxAttempts = 3;

    /// <summary>Distinct marker so an empty timeout stderr is diagnosable from the log alone
    /// (an empty string must never read as "no message captured").</summary>
    internal const string NoStderrBeforeTimeout = "no stderr before timeout — ffmpeg may have hung silently";

    private readonly object _sync = new();
    private readonly Dictionary<(string Path, int StreamIndex), Entry> _entries = new();
    private readonly ICaptureLogger _log;
    private readonly Func<DateTimeOffset> _clock;

    /// <param name="log">Warn-only capture seam — never gains a Debug level for this.</param>
    /// <param name="clock">Time seam (defaults to UtcNow) so tests can walk the ladder
    /// without real 30 s/120 s waits.</param>
    internal SubtitleExtractionBackoff(ICaptureLogger log, Func<DateTimeOffset>? clock = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// True when the key is inside its retry ladder or given up: the caller MUST
    /// short-circuit with <c>ExtractionFailed</c> BEFORE acquiring the shared ffmpeg
    /// <c>SemaphoreSlim</c> and before calling the runner (a backing-off stream leaves
    /// the gate free for frame grabs).
    /// </summary>
    internal bool IsBackingOff(string path, int streamIndex)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue((path, streamIndex), out Entry? entry))
            {
                return false;
            }

            return entry.GivenUp || _clock() < entry.NextRetryAt;
        }
    }

    /// <summary>
    /// Records a non-Ok embedded outcome (exit≠0, timeout, I/O failure, post-extract
    /// parse failure). First failure logs loud with the full caller-formatted detail;
    /// rung two is silent (state only); the failure that exhausts the ladder logs
    /// exactly one give-up line (attempt count + first detail, which carries the first
    /// stderr). Never clears an entry — success does not bookkeep here.
    /// </summary>
    internal void RecordFailure(string path, int streamIndex, string detail)
    {
        lock (_sync)
        {
            (string, int) key = (path, streamIndex);
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                entry = new Entry();
                _entries[key] = entry;
            }

            if (entry.GivenUp)
            {
                return; // belt: the short-circuit should have kept the runner away
            }

            entry.Attempts++;
            if (entry.Attempts == 1)
            {
                entry.FirstDetail = detail;
                entry.NextRetryAt = _clock() + FirstRetryDelay;
                _log.Warn(detail);
                return;
            }

            if (entry.Attempts >= MaxAttempts)
            {
                entry.GivenUp = true;
                _log.Warn($"subtitle extraction gave up after {entry.Attempts} attempts (per-session; a playback start re-arms it): {entry.FirstDetail}");
                return;
            }

            // Attempts 2..MaxAttempts-1: silent, state only — the ladder's later rung.
            entry.NextRetryAt = _clock() + SecondRetryDelay;
        }
    }

    /// <summary>Clears every key (ResetBackoff on playback start) — re-arms all streams.</summary>
    internal void Reset()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    private sealed class Entry
    {
        public int Attempts;

        public bool GivenUp;

        public DateTimeOffset NextRetryAt;

        public string? FirstDetail;
    }
}
