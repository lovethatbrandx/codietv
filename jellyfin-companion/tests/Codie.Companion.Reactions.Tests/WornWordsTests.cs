using Codie.Companion.Reactions;
using Xunit;

namespace Codie.Companion.Reactions.Tests;

public class WornWordsTests
{
    [Fact]
    public void SharedLatinPhrase_IsKept()
    {
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "I absolutely love this shot",
            "this take is absolutely great",
        });

        Assert.Contains("absolutely", worn);
    }

    [Fact]
    public void SingleOccurrence_IsDropped()
    {
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "genuinely curious what happens",
            "a completely different thought",
        });

        Assert.Empty(worn);
    }

    [Fact]
    public void ShortWords_AreNeverPhrases()
    {
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "the end is near",
            "the ship is sinking",
        });

        Assert.DoesNotContain("the", worn);
        Assert.Empty(worn); // shared run "the" is under the five-letter minimum
    }

    [Fact]
    public void OverlappingPhrases_CollapseToTheStrongerOne()
    {
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "what a wonderful day",
            "wonderfully done",
            "wonderful timing",
            "wonderfully played",
        });

        // "wonderfully" (longer, same count) survives; "wonderful" overlaps it and is dropped.
        Assert.Contains("wonderfully", worn);
        Assert.DoesNotContain("wonderful", worn);
    }

    [Fact]
    public void CapsAtMaxPhrases()
    {
        string[] remarks =
        {
            "alpha bravo charlie delta echo foxtrot golf hotel india juliet",
            "alpha bravo charlie delta echo foxtrot golf hotel india juliet",
            "alpha bravo charlie delta echo foxtrot golf hotel india juliet",
        };

        IReadOnlyList<string> worn = WornWords.Derive(remarks);

        Assert.True(worn.Count <= 6, $"expected ≤6, got {worn.Count}: {string.Join(", ", worn)}");
        Assert.NotEmpty(worn);
    }

    [Fact]
    public void FewerThanMinRemarks_ReturnsEmpty()
    {
        Assert.Empty(WornWords.Derive(new[] { "only one remark here" }));
        Assert.Empty(WornWords.Derive(Array.Empty<string>()));
    }

    [Fact]
    public void NonLatinScripts_ProduceBoundedRuns()
    {
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "今日はありがとうです",
            "明日もありがとうね",
        });

        Assert.NotEmpty(worn);
        Assert.All(worn, p => Assert.InRange(p.Length, 2, 8));
    }

    [Fact]
    public void CaseInsensitive_Derivation()
    {
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "Absolutely stunning",
            "what an ABSOLUTELY view",
        });

        Assert.Contains("absolutely", worn);
    }

    [Fact]
    public void Vietnamese_LatinExtendedAdditional_TreatedAsLatin_NotNgramSpam()
    {
        // Ệ (U+1EC7, Latin Extended Additional 1E00–1EFF) is missing from the old Latin range:
        // Vietnamese words shattered into non-Latin fragments and vanished from the worn list.
        // \u escapes pin the exact code points (typographic input mangles Vietnamese diacritics).
        const string chuyen = "chuy\u1EC7n";     // chuyện — 6 Latin runes
        const string tuyet = "tuy\u1EC7t";       // tuyệt — 5 Latin runes
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            $"phim hay {chuyen} {tuyet} qua",
            $"trong {chuyen} {tuyet} nay",
        });

        Assert.Contains(chuyen, worn); // whole word kept (old code: shattered → absent)
        Assert.Contains(tuyet, worn);
        Assert.DoesNotContain("tuy", worn); // no 3-rune fragments of Latin words (n-gram spam)
        Assert.DoesNotContain("chuy", worn);
    }

    [Fact]
    public void DigitOnlyRun_Kept_WhenLongEnough_ReferenceBehavior()
    {
        // worn.mjs keeps [\p{Script=Latin}\p{N}]+ runs ≥5 without requiring a letter.
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "ended in 12345678 honestly",
            "count 12345678 again",
        });

        Assert.Contains("12345678", worn);
    }

    [Fact]
    public void AstralLetters_NgramRunsAreRuneBased_NotSurrogateHalves()
    {
        // CJK Ext-B (U+20000+) lives on the astral plane: UTF-16 char[] slicing splits pairs.
        const string run = "𠀀𠀁𠀂";
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            $"{run} one",
            $"{run} two",
        });

        Assert.Contains(run, worn); // the 3-rune phrase survived as whole code points
        Assert.All(worn, p =>
        {
            // Every phrase must be well-formed UTF-16 (lone surrogates fail the round-trip).
            Assert.Equal(p, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(p)));
        });
    }

    [Fact]
    public void Overlap_Joins_RuneAligned_ForAstralPhrases()
    {
        // Joins walks suffixes of a: rune-based so a suffix never starts mid-pair.
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "qui spiega 𠀀𠀁",
            "spiega 𠀀𠀂 molto",
        });

        // "spiega" (6 letters, appears in both) survives; astral fragments collapse via Overlap.
        Assert.Contains("spiega", worn);
        Assert.All(worn, p => Assert.Equal(p, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(p))));
    }

    [Fact]
    public void Overlap_Joins_RuneAligned_ShiftedAstralSuffix()
    {
        // Shifted astral n-grams: neither contains the other, so survival hinges on Joins
        // finding the rune-aligned suffix. Char-index suffixes start mid-pair and miss it.
        IReadOnlyList<string> worn = WornWords.Derive(new[]
        {
            "𠀀𠀁 one",
            "𠀀𠀁𠀂 two",
            "𠀁𠀂 three",
        });

        Assert.Equal("𠀀𠀁", Assert.Single(worn)); // 𠀁𠀂 collapsed into it via rune-aligned join
        Assert.All(worn, p => Assert.Equal(p, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(p))));
    }
}
