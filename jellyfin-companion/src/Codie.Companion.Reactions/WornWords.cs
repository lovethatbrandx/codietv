using System.Text;

namespace Codie.Companion.Reactions;

/// <summary>
/// The wording a run of reactions keeps coming back to (prompt.mjs / worn.mjs): Latin words
/// of five letters or more, and runs of two to eight runes in scripts written without spaces,
/// found in at least <c>min</c> of the recent reactions. Overlapping phrases collapse to one;
/// at most <c>max</c> survive.
/// </summary>
internal static class WornWords
{
    private const int LatinMinLength = 5;
    private const int MaxRunChars = 8;

    public static IReadOnlyList<string> Derive(IReadOnlyList<string> remarks, int min = 2, int max = 6)
    {
        if (remarks.Count < min || min < 1)
        {
            return Array.Empty<string>();
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string remark in remarks)
        {
            foreach (string phrase in PhrasesOf(remark))
            {
                counts[phrase] = counts.TryGetValue(phrase, out int n) ? n + 1 : 1;
            }
        }

        var ranked = counts
            .Where(kv => kv.Value >= min)
            .Select(kv => (Phrase: kv.Key, Count: kv.Value))
            .OrderByDescending(p => p.Count)
            .ThenByDescending(p => p.Phrase.Length)
            .ThenBy(p => p.Phrase, StringComparer.Ordinal)
            .Select(p => p.Phrase)
            .ToList();

        var kept = new List<string>();
        foreach (string phrase in ranked)
        {
            if (kept.Any(k => Overlap(k, phrase)))
            {
                continue;
            }

            kept.Add(phrase);
            if (kept.Count >= max)
            {
                break;
            }
        }

        return kept;
    }

    private static IEnumerable<string> PhrasesOf(string remark)
    {
        string lower = remark.ToLowerInvariant();
        var phrases = new HashSet<string>(StringComparer.Ordinal);

        // Rune-based runs: UTF-16 char walks split astral code points into surrogate halves
        // (both as run members and as n-gram slices), which reference [...run] never does.
        var run = new List<Rune>();
        bool runLatin = false;

        foreach (Rune rune in lower.EnumerateRunes())
        {
            bool latin = IsLatinOrDigit(rune);
            if (run.Count == 0)
            {
                if (latin || IsLetterLike(rune))
                {
                    runLatin = latin;
                    run.Add(rune);
                }

                continue;
            }

            if (latin == runLatin && (runLatin || IsLetterLike(rune)))
            {
                run.Add(rune);
                continue;
            }

            AddRun(phrases, run, runLatin);
            run.Clear();
            if (latin || IsLetterLike(rune))
            {
                runLatin = latin;
                run.Add(rune);
            }
        }

        AddRun(phrases, run, runLatin);
        return phrases;
    }

    private static void AddRun(HashSet<string> phrases, List<Rune> run, bool latin)
    {
        if (run.Count == 0)
        {
            return;
        }

        if (latin)
        {
            // worn.mjs keeps any run ≥ LATIN_MIN — digit-only runs included (no letter check).
            if (run.Count >= LatinMinLength)
            {
                phrases.Add(ToString(run, 0, run.Count));
            }

            return;
        }

        // Non-Latin script: every run of 2..MaxRunChars runes is a candidate phrase.
        for (int n = 2; n <= Math.Min(MaxRunChars, run.Count); n++)
        {
            for (int offset = 0; offset + n <= run.Count; offset++)
            {
                phrases.Add(ToString(run, offset, n));
            }
        }
    }

    private static string ToString(IReadOnlyList<Rune> runes, int offset, int length)
    {
        var sb = new StringBuilder();
        for (int i = offset; i < offset + length; i++)
        {
            sb.Append(runes[i].ToString());
        }

        return sb.ToString();
    }

    /// <summary>
    /// Latin approximation: Basic Latin + Latin-1 Supplement + Latin Extended-B + Latin
    /// Extended Additional (no BCL script API). 1E00–1EFF must be Latin: Vietnamese text
    /// (ế, ạ …) otherwise shatters into non-Latin n-gram fragments (worn.mjs \p{Script=Latin}).
    /// </summary>
    private static bool IsLatinOrDigit(Rune rune)
    {
        int value = rune.Value;
        return value is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9')
            or (>= 0x00C0 and <= 0x024F)
            or (>= 0x1E00 and <= 0x1EFF);
    }

    private static bool IsLetterLike(Rune rune) => Rune.IsLetter(rune) || Rune.IsDigit(rune);

    /// <summary>Two phrases are one piece of wording when one holds the other or one's end is the other's start.</summary>
    private static bool Overlap(string a, string b)
        => a.Contains(b, StringComparison.Ordinal)
           || b.Contains(a, StringComparison.Ordinal)
           || Joins(a, b)
           || Joins(b, a);

    /// <summary>Rune-based (worn.mjs <c>[...a].some(... b.startsWith(suffix))</c>) — char-index suffixes could split astral pairs.</summary>
    private static bool Joins(string a, string b)
    {
        Rune[] runes = a.EnumerateRunes().ToArray();
        for (int i = 1; i < runes.Length; i++)
        {
            if (b.AsSpan().StartsWith(ToString(runes, i, runes.Length - i), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
