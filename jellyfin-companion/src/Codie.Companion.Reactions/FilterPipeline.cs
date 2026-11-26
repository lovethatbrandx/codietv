using System.Text;

namespace Codie.Companion.Reactions;

public sealed record FilterOptions
{
    /// <summary>
    /// BlockedWords — matched word-boundary-first, case- and diacritic-insensitive (F10).
    /// Normalization folds accents (café ≡ cafe) and matching requires non-word chars (or
    /// string edges) around the hit, so 'ass' no longer matches inside 'class'. Tradeoff:
    /// substrings inside compound words no longer block (configure the full word when the
    /// compound matters, e.g. block both 'ass' and 'asses'); apostrophes count as word chars
    /// (a blocked single letter won't match inside "don't").
    /// </summary>
    public IReadOnlyList<string> BlockedWords { get; init; } = Array.Empty<string>();

    /// <summary>MaxContextChars (default 4000): the dialog text carried into the prompt.</summary>
    public int MaxContextChars { get; init; } = 4_000;

    public static FilterOptions Default { get; } = new();
}

public sealed record FilterResult
{
    public static FilterResult Pass(IReadOnlyList<DialogLine> lines, string text)
        => new() { Allowed = true, Lines = lines, Text = text };

    public static FilterResult Skip(ReactionSkipReason reason)
        => new() { Allowed = false, Reason = reason };

    public bool Allowed { get; private init; }

    public ReactionSkipReason Reason { get; private init; } = ReactionSkipReason.None;

    /// <summary>Window lines after budget trimming (oldest dropped first).</summary>
    public IReadOnlyList<DialogLine> Lines { get; private init; } = Array.Empty<DialogLine>();

    /// <summary>Joined dialog text within the char budget.</summary>
    public string Text { get; private init; } = string.Empty;
}

/// <summary>
/// Pre-send text filtering — SUBTITLE TEXT ONLY. The frame image reaches the device
/// unfiltered (burned-in subtitle text, on-screen text): the promise in F10 is scoped to
/// text, and nothing here claims to sanitize the image.
/// <para><b>Wave 3 obligation (F10 pin):</b> this pipeline is the enforcement point for
/// recall-tool reads — tool handlers MUST run served text through <see cref="Filter"/>
/// before returning it. The engine filters on write (only passing text enters <see cref="IWatchLog"/>),
/// but filter-at-read in the handlers is the contract of record: it also covers the Codie's
/// own line in moments and any path added later.</para>
/// </summary>
public interface IFilterPipeline
{
    FilterResult Filter(DialogWindow? window);
}

public sealed class FilterPipeline : IFilterPipeline
{
    private readonly FilterOptions _options;
    private readonly string[] _blockedNormalized;

    public FilterPipeline(FilterOptions? options = null)
    {
        _options = options ?? FilterOptions.Default;
        _blockedNormalized = _options.BlockedWords
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => NormalizeForMatch(w.Trim()))
            .Where(w => w.Length > 0)
            .ToArray();
    }

    public FilterResult Filter(DialogWindow? window)
    {
        // Null window = subtitle context off / unavailable: nothing to filter, pass through.
        if (window is null)
        {
            return FilterResult.Pass(Array.Empty<DialogLine>(), string.Empty);
        }

        if (window.Lines.Count == 0)
        {
            // Context is on but the window has no dialog: skip (F10 "skip when no dialog").
            return FilterResult.Skip(ReactionSkipReason.NoDialog);
        }

        foreach (DialogLine line in window.Lines)
        {
            if (IsBlocked(line.Text))
            {
                return FilterResult.Skip(ReactionSkipReason.BlockedContent);
            }
        }

        int budget = Math.Max(1, _options.MaxContextChars);
        var kept = window.Lines.ToList();
        int total = kept.Sum(l => l.Text.Length + 1);
        while (total > budget && kept.Count > 1)
        {
            total -= kept[0].Text.Length + 1;
            kept.RemoveAt(0);
        }

        if (kept.Count == 1 && kept[0].Text.Length > budget)
        {
            DialogLine only = kept[0];
            kept[0] = only with { Text = TruncateToBudget(only.Text, budget) };
        }

        // No re-truncation of the joined text: the drop loop keeps Σlen+1 ≤ budget (join is
        // one char shorter) and the single-line path truncates above — both guarantee ≤ budget.
        string text = string.Join('\n', kept.Select(l => l.Text));

        return FilterResult.Pass(kept, text);
    }

    private bool IsBlocked(string lineText)
    {
        string norm = NormalizeForMatch(lineText);
        foreach (string word in _blockedNormalized)
        {
            int idx = norm.IndexOf(word, StringComparison.Ordinal);
            while (idx >= 0)
            {
                if (IsWordBoundary(norm, idx, idx + word.Length))
                {
                    return true;
                }

                idx = norm.IndexOf(word, idx + 1, StringComparison.Ordinal);
            }
        }

        return false;
    }

    /// <summary>Unicode-normalized match key: FormD, combining marks stripped (café ≡ cafe), lowercased.</summary>
    private static string NormalizeForMatch(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(decomposed.Length);
        foreach (Rune rune in decomposed.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(rune.ToString());
        }

        return sb.ToString().ToLowerInvariant();
    }

    /// <summary>A match counts only at string edges or around non-word chars (letters/digits/apostrophe).</summary>
    private static bool IsWordBoundary(string text, int start, int end)
        => (start == 0 || !IsWordChar(text[start - 1]))
           && (end == text.Length || !IsWordChar(text[end]));

    private static bool IsWordChar(char c)
        => char.IsLetterOrDigit(c) || c == '\'';

    /// <summary>
    /// Truncates to <paramref name="budget"/> UTF-16 units without splitting a surrogate pair,
    /// and backs off to the previous whitespace when the cut lands mid-word. A run of non-space
    /// chars longer than the budget (or no whitespace at all) still truncates at the rune-safe
    /// cut — the budget is a hard cap, word alignment is best-effort.
    /// </summary>
    internal static string TruncateToBudget(string text, int budget)
    {
        if (text.Length <= budget)
        {
            return text;
        }

        int cut = Math.Clamp(budget, 1, text.Length - 1);
        if (char.IsLowSurrogate(text[cut]) && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        if (cut > 0 && cut < text.Length && !char.IsWhiteSpace(text[cut]) && !char.IsWhiteSpace(text[cut - 1]))
        {
            int wordStart = cut;
            while (wordStart > 0 && !char.IsWhiteSpace(text[wordStart - 1]))
            {
                wordStart--;
            }

            if (wordStart > 0)
            {
                cut = wordStart;
            }
        }

        return text[..cut].TrimEnd();
    }
}
