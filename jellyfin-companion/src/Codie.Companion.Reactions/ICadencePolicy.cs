namespace Codie.Companion.Reactions;

public sealed record CadenceOptions
{
    /// <summary>Base ambient interval (AmbientIntervalSeconds, default 90).</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>± jitter drawn per scheduling decision (AmbientJitterSeconds, default 30).</summary>
    public TimeSpan Jitter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Hard reaction cap in the rolling hour (MaxReactionsPerHour, default 40). Counts attempts — it protects the device.</summary>
    public int MaxReactionsPerHour { get; init; } = 40;

    /// <summary>Skip when recent dialog sits inside the quiet window (SkipWhenDialogRecent, default on).</summary>
    public bool SkipWhenDialogRecent { get; init; } = true;

    /// <summary>DialogQuietWindowSeconds (default 15) — applied to BOTH sides of the position (§3.2 offset-drift note).</summary>
    public TimeSpan DialogQuietWindow { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Position-vs-wall-clock mismatch that counts as a seek (cadence reset, F15).</summary>
    public TimeSpan SeekTolerance { get; init; } = TimeSpan.FromSeconds(5);

    public static CadenceOptions Default { get; } = new();
}

/// <summary>
/// D1 verdict diagnostics: the numbers behind a skip, carried as DATA (this project stays
/// logger-free — the operator log line is Core's, WatchCoordinator). Exactly one facet is
/// populated per verdict: the seek facet on a <see cref="SeekReset"/>, the quiet facet on a
/// DialogQuiet; every other field stays at its zero value.
/// </summary>
public sealed record CadenceDiagnostic(
    bool SeekReset,
    double SeekDriftSeconds,
    double SeekDeltaPositionSeconds,
    double SeekElapsedSeconds,
    int QuietLineCount,
    double? QuietNearestOffsetSeconds);

public readonly record struct CadenceVerdict(bool Allowed, ReactionSkipReason Reason, CadenceDiagnostic? Diagnostic = null)
{
    public static CadenceVerdict Allow() => new(true, ReactionSkipReason.None);

    public static CadenceVerdict Skip(ReactionSkipReason reason) => new(false, reason);

    public static CadenceVerdict Skip(ReactionSkipReason reason, CadenceDiagnostic diagnostic)
        => new(false, reason, diagnostic ?? throw new ArgumentNullException(nameof(diagnostic)));
}

/// <summary>
/// Ambient pacing: jittered interval, per-hour cap, seek/pause/play resets (F15),
/// dialog-quiet on both sides of the position, and failure pacing — one full cooldown
/// after a failed/busy turn while scene state stays untouched (trigger.mjs: cooldown
/// advances on failure, the change-check does not).
/// </summary>
/// <remarks>
/// <b>Thread safety (Wave 3):</b> implementations MUST be safe for concurrent use —
/// ambient <see cref="Evaluate"/> ticks run on the cadence loop while
/// <see cref="RecordAttempt"/> is reached from sink-completion tasks
/// (IReactionEngine.RecordOutcome) on another task. The shipped <see cref="CadencePolicy"/>
/// guards all mutable state with a private lock (WatchLog pattern).
/// </remarks>
public interface ICadencePolicy
{
    /// <summary>Evaluate whether an ambient tick may react now. Non-ambient triggers bypass this entirely.</summary>
    CadenceVerdict Evaluate(PlaybackSignal signal, DialogWindow? window, DateTimeOffset now);

    /// <summary>
    /// Records that a turn was attempted at <paramref name="now"/>: success schedules the
    /// next jittered interval; failure schedules one full cooldown (no jitter reduction).
    /// Scene state (watch-log moments, angle history) is the engine's to advance — not here.
    /// Returns the resulting next-due (Seam 2: the outcome seam makes the cooldown visible
    /// in the operator log — failure = exactly <paramref name="now"/> + Interval, no jitter).
    /// </summary>
    DateTimeOffset RecordAttempt(DateTimeOffset now, bool success);

    /// <summary>
    /// Resume seam (bounce round 1): restarts the cadence at a pause→resume edge —
    /// <c>Schedule(now)</c> plus a position re-anchor to <c>(position, now)</c> — so a
    /// pause past the next-due time cannot fire an OVERDUE attempt at resume. Production
    /// never reaches the in-policy resume branch (ticks return while suspended; the
    /// engine short-circuits Paused), and D2's Δpos==0 skip means nothing else resets
    /// cadence at resume.
    /// </summary>
    void OnResume(DateTimeOffset now, TimeSpan position);
}
