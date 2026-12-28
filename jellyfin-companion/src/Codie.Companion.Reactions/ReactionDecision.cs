namespace Codie.Companion.Reactions;

/// <summary>What caused a reaction attempt (§3.3).</summary>
public enum TriggerKind
{
    /// <summary>The regular cadence tick — subject to every cadence rule.</summary>
    AmbientTick = 0,

    /// <summary>Config-page TestReaction — immediate, diagnostic policy (F16).</summary>
    OnDemand,

    /// <summary>The undocumented debug endpoint — immediate, diagnostic policy (F16).</summary>
    Diagnostic,
}

/// <summary>
/// Why a tick produced no reaction. Surfaced verbatim by the status panel, so every value
/// is a documented, user-explainable state (never a bare false).
/// </summary>
public enum ReactionSkipReason
{
    /// <summary>No skip — a reaction request was produced.</summary>
    None = 0,

    /// <summary>Playback is paused; reactions suspend on pause (F15).</summary>
    Paused,

    /// <summary>Playback stopped.</summary>
    Stopped,

    /// <summary>The jittered ambient interval has not elapsed yet.</summary>
    NotDue,

    /// <summary>MaxReactionsPerHour reached in the rolling hour (hard rate cap).</summary>
    HourCapReached,

    /// <summary>Subtitle dialog within the quiet window, on either side of the position (don't talk over dialog).</summary>
    DialogQuiet,

    /// <summary>Subtitle context is on but no dialog falls in the window — nothing to anchor a reaction to (F10).
    /// Applies to every trigger, including Diagnostic/OnDemand (pinned: the empty-window rule is
    /// part of the filter contract §3.3, not a cadence rule — a debug/TestReaction tick with
    /// context enabled but no in-window dialog skips the same way).</summary>
    NoDialog,

    /// <summary>The window contains a blocked word — filtered text never leaves the server (F10).</summary>
    BlockedContent,

    /// <summary>Device pre-check says the Codie is unavailable — the skipped reaction cost nothing (§3.3).</summary>
    DeviceUnavailable,

    /// <summary>
    /// The device turn lock is held (F9/Q4: the device runs ONE turn at a time) — an ambient
    /// reaction skips while busy and never queues. Distinct from <see cref="DeviceUnavailable"/>:
    /// the device is reachable and healthy, another turn is simply in flight. Wave 3's turn-lock
    /// gate reports this so the status panel shows "device busy" rather than "unavailable".
    /// </summary>
    DeviceBusy,

    /// <summary>Frame extraction failed (timeout, ffmpeg missing, oversized…) — one-shot, no retry this tick (Q11).</summary>
    FrameUnavailable,
}

/// <summary>Engine outcome: a built request, or the documented reason it was skipped.</summary>
public sealed record ReactionDecision
{
    private ReactionDecision(ReactionRequest? request, ReactionSkipReason skipReason, CadenceDiagnostic? diagnostic)
    {
        Request = request;
        SkipReason = skipReason;
        Diagnostic = diagnostic;
    }

    public ReactionRequest? Request { get; }

    public ReactionSkipReason SkipReason { get; }

    /// <summary>D1: the cadence verdict's diagnostic, copied through so a seek event
    /// survives later filter/gate/frame skips and reaches the logger (WatchCoordinator —
    /// this project stays logger-free). Null on engine-origin skips and pre-cadence returns.</summary>
    public CadenceDiagnostic? Diagnostic { get; }

    public bool IsReaction => Request is not null;

    public static ReactionDecision Built(ReactionRequest request, CadenceDiagnostic? diagnostic = null)
        => new(request ?? throw new ArgumentNullException(nameof(request)), ReactionSkipReason.None, diagnostic);

    public static ReactionDecision Skipped(ReactionSkipReason reason, CadenceDiagnostic? diagnostic = null)
        => reason == ReactionSkipReason.None
            ? throw new ArgumentOutOfRangeException(nameof(reason), "a skip must carry a reason")
            : new(null, reason, diagnostic);
}
