using Codie.Companion.Reactions;
using Xunit;

namespace Codie.Companion.Reactions.Tests;

public class FilterPipelineTests
{
    [Fact]
    public void NullWindow_PassesWithEmptyText()
    {
        var pipeline = new FilterPipeline();

        FilterResult result = pipeline.Filter(null);

        Assert.True(result.Allowed);
        Assert.Equal(ReactionSkipReason.None, result.Reason);
        Assert.Empty(result.Lines);
        Assert.Equal(string.Empty, result.Text);
    }

    [Fact]
    public void EmptyWindow_SkipsAsNoDialog()
    {
        var pipeline = new FilterPipeline();

        FilterResult result = pipeline.Filter(DialogWindow.Empty);

        Assert.False(result.Allowed);
        Assert.Equal(ReactionSkipReason.NoDialog, result.Reason);
    }

    [Fact]
    public void BlockedWord_Skips_CaseInsensitiveSubstring()
    {
        var pipeline = new FilterPipeline(new FilterOptions { BlockedWords = new[] { "violence" } });
        var window = TestData.Window((0, 5, "Total VIOLENCE on screen"));

        FilterResult result = pipeline.Filter(window);

        Assert.False(result.Allowed);
        Assert.Equal(ReactionSkipReason.BlockedContent, result.Reason);
    }

    [Fact]
    public void BlockedWord_MatchesAnyLine_AndTrimsConfigWhitespace()
    {
        var pipeline = new FilterPipeline(new FilterOptions { BlockedWords = new[] { "  spoil  " } });
        var window = TestData.Window((0, 5, "clean line"), (5, 10, "a spoil ahead"));

        FilterResult result = pipeline.Filter(window);

        Assert.Equal(ReactionSkipReason.BlockedContent, result.Reason);
    }

    [Fact]
    public void CleanWindow_PassesWithJoinedText()
    {
        var pipeline = new FilterPipeline();
        var window = TestData.Window((0, 5, "first"), (5, 10, "second"));

        FilterResult result = pipeline.Filter(window);

        Assert.True(result.Allowed);
        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("first\nsecond", result.Text);
    }

    [Fact]
    public void CharBudget_DropsOldestLinesFirst()
    {
        var pipeline = new FilterPipeline(new FilterOptions { MaxContextChars = 70 });
        var window = TestData.Window(
            (0, 5, new string('a', 30)),
            (5, 10, new string('b', 30)),
            (10, 15, new string('c', 30)));

        FilterResult result = pipeline.Filter(window);

        Assert.True(result.Allowed);
        Assert.Equal(2, result.Lines.Count); // 63 + separators ≤ 70 after dropping the oldest
        Assert.Equal(new string('b', 30), result.Lines[0].Text);
        Assert.Equal(new string('c', 30), result.Lines[1].Text);
        Assert.True(result.Text.Length <= 70);
    }

    [Fact]
    public void CharBudget_TruncatesOversizedSingleLine()
    {
        var pipeline = new FilterPipeline(new FilterOptions { MaxContextChars = 10 });
        var window = TestData.Window((0, 5, new string('x', 100)));

        FilterResult result = pipeline.Filter(window);

        Assert.True(result.Allowed);
        Assert.Equal(10, result.Lines[0].Text.Length);
        Assert.True(result.Text.Length <= 10);
    }

    [Fact]
    public void ZeroOrNegativeBudget_ClampsToAtLeastOneChar()
    {
        var pipeline = new FilterPipeline(new FilterOptions { MaxContextChars = 0 });
        var window = TestData.Window((0, 5, "hello"));

        FilterResult result = pipeline.Filter(window);

        Assert.True(result.Allowed);
        Assert.True(result.Text.Length >= 1);
    }

    [Fact]
    public void BlockedWord_SubstringInsideWord_DoesNotBlock_WordBoundary()
    {
        // 'ass' in 'class'/'assessment' is over-blocking — word-boundary match (review item 7).
        var pipeline = new FilterPipeline(new FilterOptions { BlockedWords = new[] { "ass" } });

        Assert.True(pipeline.Filter(TestData.Window((0, 5, "a class act"))).Allowed);
        Assert.True(pipeline.Filter(TestData.Window((0, 5, "an assessment follows"))).Allowed);
    }

    [Fact]
    public void BlockedWord_WholeWord_MatchesAtEdgesAndAfterPunctuation()
    {
        var pipeline = new FilterPipeline(new FilterOptions { BlockedWords = new[] { "ass" } });

        Assert.Equal(ReactionSkipReason.BlockedContent, pipeline.Filter(TestData.Window((0, 5, "what an ass"))).Reason);
        Assert.Equal(ReactionSkipReason.BlockedContent, pipeline.Filter(TestData.Window((0, 5, "ass."))).Reason);
        Assert.Equal(ReactionSkipReason.BlockedContent, pipeline.Filter(TestData.Window((0, 5, "the ass, clearly"))).Reason);
    }

    [Fact]
    public void BlockedWord_DiacriticsFolded_CafeBlocksCafe_CafeBlocksCafe()
    {
        var withAccent = new FilterPipeline(new FilterOptions { BlockedWords = new[] { "café" } });
        var withoutAccent = new FilterPipeline(new FilterOptions { BlockedWords = new[] { "cafe" } });

        Assert.Equal(ReactionSkipReason.BlockedContent, withAccent.Filter(TestData.Window((0, 5, "nice cafe here"))).Reason);
        Assert.Equal(ReactionSkipReason.BlockedContent, withoutAccent.Filter(TestData.Window((0, 5, "un café rapide"))).Reason);
        // Same fold applies to case: CAFE with accents.
        Assert.Equal(ReactionSkipReason.BlockedContent, withAccent.Filter(TestData.Window((0, 5, "CAFÉ alert"))).Reason);
    }

    [Fact]
    public void TruncateToBudget_DoesNotSplitSurrogatePairs()
    {
        string text = string.Concat(Enumerable.Repeat("👍", 10)); // 20 UTF-16 units

        string cut = FilterPipeline.TruncateToBudget(text, 7); // 7 lands inside the 4th pair

        Assert.Equal("👍👍👍", cut); // pair-safe cut at 6 units
        Assert.True(cut.Length <= 7);
        Assert.Equal(text[..cut.Length], cut); // round-trips: no lone surrogate
    }

    [Fact]
    public void TruncateToBudget_BacksOffToWordBoundary_WhenCutIsMidWord()
    {
        string cut = FilterPipeline.TruncateToBudget("hello world foo", 13); // lands inside 'foo'

        Assert.Equal("hello world", cut); // cut back to the completed word, no partial 'fo'
    }

    [Fact]
    public void TruncateToBudget_KeepsHardCap_WhenNoWhitespaceExists()
    {
        string cut = FilterPipeline.TruncateToBudget(new string('x', 100), 10);

        Assert.Equal(10, cut.Length); // budget is a hard cap; word alignment is best-effort
    }

    [Fact]
    public void SingleOversizedLine_TruncatedAtWordBoundary_NotMidWord()
    {
        var pipeline = new FilterPipeline(new FilterOptions { MaxContextChars = 13 });
        var window = TestData.Window((0, 5, "hello world foo"));

        FilterResult result = pipeline.Filter(window);

        Assert.True(result.Allowed);
        Assert.Equal("hello world", result.Lines[0].Text);
        Assert.True(result.Text.Length <= 13);
    }
}
