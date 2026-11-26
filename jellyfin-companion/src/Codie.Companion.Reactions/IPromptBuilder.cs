namespace Codie.Companion.Reactions;

public sealed record PromptRequest
{
    public required PlaybackSignal Signal { get; init; }

    /// <summary>Filtered dialog lines (already budget-trimmed by the pipeline).</summary>
    public IReadOnlyList<DialogLine> Dialog { get; init; } = Array.Empty<DialogLine>();

    /// <summary>Last reaction texts, newest first — trimmed by the engine to
    /// ReactionEngineOptions.RecentReactionCount (the single quote-count knob) before building;
    /// the builder quotes exactly what it receives.</summary>
    public IReadOnlyList<string> RecentReactions { get; init; } = Array.Empty<string>();

    /// <summary>Angles actually spoken, newest first — rotation avoids the last two (F17).</summary>
    public IReadOnlyList<ReactionAngle> RecentAngles { get; init; } = Array.Empty<ReactionAngle>();

    /// <summary>
    /// Locale tag driving the Speak-only instruction and the locale length cap — set from
    /// ReactionEngineOptions.Locale (the single source of truth, so the instruction and
    /// ReactionContext.Language can never disagree).
    /// </summary>
    public string Locale { get; init; } = "en";
}

public sealed record PromptResult(string Text, ReactionAngle Angle);

public sealed record PromptOptions
{
    /// <summary>ReactionStyleHints free text (≤ ~500 chars from config), injected as a rule line.</summary>
    public string? StyleHints { get; init; }

    /// <summary>Device MAX_TEXT_CHARS — the prompt must never exceed this.</summary>
    public int MaxChars { get; init; } = ReactionRequest.TextBudgetChars;

    public static PromptOptions Default { get; } = new();
}

/// <summary>
/// Assembles the neutral framing prompt (§3.3): what is playing, recent dialog verbatim,
/// optional style hints, one-sentence output instruction with a locale-aware length cap —
/// and the F17 anti-repetition machinery: last-5 quotes (newest first, <c>&lt;&gt;</c>-stripped),
/// angle rotation avoiding the last two, worn-words blacklist derived from recent reactions,
/// and explicit permission to answer with nothing. No persona/character directives — the
/// Codie is the performer.
/// </summary>
public interface IPromptBuilder
{
    PromptResult Build(PromptRequest request);
}
