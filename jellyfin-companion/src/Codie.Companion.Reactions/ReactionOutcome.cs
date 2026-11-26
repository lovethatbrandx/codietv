namespace Codie.Companion.Reactions;

/// <summary>Terminal state of a submitted reaction turn.</summary>
public enum ReactionTurnState
{
    /// <summary>Completed; <see cref="ReactionOutcome.AssistantText"/> carries what the Codie said (may be empty — silence is a valid answer).</summary>
    Completed = 0,

    /// <summary>Poll timed out — treated as heard, never resent (§3.1).</summary>
    TimedOut,

    /// <summary>Device rejected/failed the turn.</summary>
    Failed,

    /// <summary>DEVICE_BUSY / DEVICE_INTERRUPTED / DEVICE_BLOCKED / AMBIENT_MODE_BLOCKED — one full cooldown backoff (Q4).</summary>
    Busy,

    /// <summary>Rejected as invalid (shape, capability) — not retried.</summary>
    Rejected,
}

/// <summary>Result of submitting a reaction to the sink; fed back to the engine for pacing (Q4/F17).</summary>
public sealed record ReactionOutcome
{
    public required Guid RequestId { get; init; }

    public string? TurnId { get; init; }

    public required ReactionTurnState State { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>What the Codie said, when the device reported it.</summary>
    public string? AssistantText { get; init; }

    /// <summary>
    /// True when the turn consumed the device: Completed, or TimedOut (a timed-out turn is
    /// treated as heard — §3.1). Busy/Failed/Rejected are failures for pacing: one full
    /// cooldown, scene state untouched (trigger.mjs).
    /// </summary>
    public bool IsSuccess => State is ReactionTurnState.Completed or ReactionTurnState.TimedOut;
}
