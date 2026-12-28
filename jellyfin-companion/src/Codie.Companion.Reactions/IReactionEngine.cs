namespace Codie.Companion.Reactions;

public sealed record ReactionInput
{
    public required PlaybackSignal Signal { get; init; }

    public required TriggerKind Trigger { get; init; }

    /// <summary>Subtitle window at the position (mapped from Capture). Null = no subtitle context.</summary>
    public DialogWindow? Window { get; init; }
}

public sealed record ReactionEngineOptions
{
    /// <summary>F8/Q13: ambient turns pollute nothing by default.</summary>
    public ReactionRetention AmbientRetention { get; init; } = ReactionRetention.None;

    /// <summary>F8: TestReaction/debug turns are diagnostics — same clean default.</summary>
    public ReactionRetention DiagnosticRetention { get; init; } = ReactionRetention.None;

    /// <summary>F9: ambient never hijacks the device (busy = silent drop + cooldown).</summary>
    public bool AmbientInterrupt { get; init; }

    /// <summary>F9: diagnostic turns may interrupt.</summary>
    public bool DiagnosticInterrupt { get; init; } = true;

    /// <summary>§6 decision 4: tools off on reaction turns by default.</summary>
    public ReactionTools Tools { get; init; } = ReactionTools.None;

    /// <summary>Locale tag — the single source of truth for BOTH <see cref="ReactionContext.Language"/>
    /// and the prompt's Speak-only instruction (carried to the builder via PromptRequest.Locale,
    /// so instruction text and device context can never disagree).</summary>
    public string Locale { get; init; } = "en";

    /// <summary>F17: how many recent reactions are quoted into the prompt (N≈5).</summary>
    public int RecentReactionCount { get; init; } = 5;

    public static ReactionEngineOptions Default { get; } = new();
}

/// <summary>
/// The decision engine (§3.3): PlaybackSignal + TriggerKind → a ReactionRequest or a
/// documented skip reason. Everything behind injected seams — no Jellyfin, ffmpeg, or HTTP
/// in this assembly. After a sink outcome, call <see cref="RecordOutcome"/> so failure
/// pacing and watch-log scene state stay correct (one full cooldown on failure; scene
/// state only advances on success — trigger.mjs).
/// </summary>
public interface IReactionEngine
{
    Task<ReactionDecision> DecideAsync(ReactionInput input, CancellationToken cancellationToken);

    /// <summary>Records the sink outcome and returns the resulting next-due (Seam 2 —
    /// failure = exactly now + Interval, no jitter draw).</summary>
    DateTimeOffset RecordOutcome(ReactionRequest request, ReactionOutcome outcome);

    /// <summary>Resume seam (bounce round 1): forwards to the cadence policy — fresh
    /// interval + position re-anchor at a pause→resume edge, so an overdue cadence
    /// cannot fire an immediate attempt at resume.</summary>
    void OnResume(DateTimeOffset now, TimeSpan position);
}
