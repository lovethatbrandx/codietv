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

public readonly record struct CadenceVerdict(bool Allowed, ReactionSkipReason Reason)
{
    public static CadenceVerdict Allow() => new(true, ReactionSkipReason.None);

    public static CadenceVerdict Skip(ReactionSkipReason reason) => new(false, reason);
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
    /// </summary>
    void RecordAttempt(DateTimeOffset now, bool success);
}
