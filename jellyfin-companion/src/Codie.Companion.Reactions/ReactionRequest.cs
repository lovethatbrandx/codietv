namespace Codie.Companion.Reactions;

/// <summary>Reaction angle for rotation (F17): never the last two taken.</summary>
public enum ReactionAngle
{
    Moment = 0,
    World,
    Mood,
    Genre,
}

/// <summary>Turn retention policy (F8/Q13: default none — chat history is not the memory substrate).</summary>
public enum ReactionRetention
{
    None = 0,
    Chat,
    Full,
}

/// <summary>Whether device/external tools are offered on the turn (default none — see §6 decision 4).</summary>
public enum ReactionTools
{
    None = 0,
    All,
}

/// <summary>Neutral framing context the device already has — no persona, no character (F2).</summary>
public sealed record ReactionContext
{
    public required string Title { get; init; }

    public string? SeriesTitle { get; init; }

    public int? Season { get; init; }

    public int? Episode { get; init; }

    public int? Year { get; init; }

    /// <summary>Locale tag for this reaction (e.g. "en").</summary>
    public required string Language { get; init; }

    /// <summary>Last N reaction texts, newest first (N≈5 — F17).</summary>
    public IReadOnlyList<string> LastReactions { get; init; } = Array.Empty<string>();
}

/// <summary>
/// One reaction to submit (§3.3). <c>RequestId</c> is the idempotency key: a retry reuses
/// the same id with byte-identical content; conflicting content is never retried (F13/Q12).
/// </summary>
public sealed record ReactionRequest
{
    /// <summary>Device MAX_TEXT_CHARS (§3.1) — prompt text must fit this budget.</summary>
    public const int TextBudgetChars = 16_000;

    public required Guid RequestId { get; init; }

    public required ReactionFrame FrameGrab { get; init; }

    /// <summary>The assembled prompt text (≤ <see cref="TextBudgetChars"/>).</summary>
    public required string PromptText { get; init; }

    /// <summary>Filtered dialog that accompanied the prompt (context of record for retries).</summary>
    public DialogWindow? SubtitleWindow { get; init; }

    public required ReactionContext Context { get; init; }

    public required ReactionRetention Retention { get; init; }

    public required bool Interrupt { get; init; }

    public required ReactionTools Tools { get; init; }

    public required int TextBudget { get; init; }

    /// <summary>The angle this prompt was built around — recorded into the watch-log only on success (F17).</summary>
    public required ReactionAngle Angle { get; init; }

    public required string ItemId { get; init; }

    public required TimeSpan Position { get; init; }

    public required TriggerKind Trigger { get; init; }
}
