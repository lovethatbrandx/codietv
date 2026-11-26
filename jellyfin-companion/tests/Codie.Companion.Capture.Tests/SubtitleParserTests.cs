using System.Text;
using Codie.Companion.Capture.Subtitles;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class SubtitleParserTests
{
    // --- SRT ---

    [Fact]
    public void Srt_ParsesCuesAndJoinsMultilineText()
    {
        const string srt = """
            1
            00:00:01,000 --> 00:00:04,000
            First line
            second line

            2
            00:00:05,500 --> 00:00:07,200
            Second cue
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Srt(srt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(4), cues[0].End);
        Assert.Equal("First line second line", cues[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(5.5), cues[1].Start);
        Assert.Equal("Second cue", cues[1].Text);
    }

    [Fact]
    public void Srt_StripsMarkup_TagsOverridesAndEntities()
    {
        const string srt = """
            1
            00:00:01,000 --> 00:00:02,000
            <i>Italic</i> and {\an8}positioned &amp; entity
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Srt(srt);

        Assert.Equal("Italic and positioned & entity", cues.Single().Text);
    }

    [Fact]
    public void Srt_ToleratesMissingIndex_GarbageAndDotMillis()
    {
        const string srt = """
            garbage line before anything
            00:00:01.500 --> 00:00:03.250
            Parsed anyway

            not an index, just junk
            00:00:99,000 --> broken
            dropped cue

            3
            00:01:00,000 --> 00:01:02,000
            Still fine
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Srt(srt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), cues[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(3250), cues[0].End);
        Assert.Equal("Still fine", cues[1].Text);
    }

    [Fact]
    public void Srt_CrlfAndBom_DoNotBreakParsing()
    {
        byte[] bytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("1\r\n00:00:01,000 --> 00:00:02,000\r\nHello\r\n\r\n"))
            .ToArray();
        string content = SubtitleEncoding.Decode(bytes);

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Srt(content);

        Assert.Single(cues);
        Assert.Equal("Hello", cues[0].Text);
    }

    [Fact]
    public void Srt_EmptyInput_ReturnsNoCues()
    {
        Assert.Empty(SubtitleParsers.Srt(string.Empty));
        Assert.Empty(SubtitleParsers.Srt("just some text"));
    }

    // --- WebVTT ---

    [Fact]
    public void WebVtt_ParsesHeaderNotesSettingsAndTags()
    {
        const string vtt = """
            WEBVTT - some file header metadata

            NOTE this is a comment
            spanning lines

            intro
            00:01.000 --> 00:04.000 align:start line:90%
            <v Roger>Hello there</v>

            00:00:05.000 --> 00:00:07.500
            <c.color>Colored</c> &amp; plain
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.WebVtt(vtt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start);
        Assert.Equal("Hello there", cues[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(5), cues[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(7.5), cues[1].End);
        Assert.Equal("Colored & plain", cues[1].Text);
    }

    [Fact]
    public void WebVtt_ToleratesMalformedCues()
    {
        const string vtt = """
            WEBVTT

            00:01.000 --> not-a-time
            dropped

            broken --> also broken
            dropped too

            00:02.000 --> 00:03.000
            Kept
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.WebVtt(vtt);

        Assert.Single(cues);
        Assert.Equal("Kept", cues[0].Text);
    }

    [Fact]
    public void WebVtt_WithoutHeader_StillParses()
    {
        const string vtt = """
            00:01.000 --> 00:02.000
            No header here
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.WebVtt(vtt);

        Assert.Single(cues);
    }

    // --- ASS / SSA ---

    [Fact]
    public void Ass_ParsesEvents_WithFormatLine_CommasOverridesAndLineBreaks()
    {
        const string ass = """
            [Script Info]
            Title: Test

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:01.00,0:00:04.00,Default,,0,0,0,,Hello there, my friend
            Dialogue: 0,0:00:05.50,0:00:07.00,Default,,0,0,0,,Line one {\i1}and more\Nsecond part
            Comment: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,ignored
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Ass(ass);

        Assert.Equal(2, cues.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(4), cues[0].End);
        Assert.Equal("Hello there, my friend", cues[0].Text);
        Assert.Equal(TimeSpan.FromMilliseconds(5500), cues[1].Start);
        Assert.Equal("Line one and more second part", cues[1].Text);
    }

    [Fact]
    public void Ass_WithoutFormatLine_UsesDefaultFieldOrder()
    {
        const string ass = """
            [Events]
            Dialogue: 0,0:00:02.00,0:00:03.50,Default,,0,0,0,,No format line
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Ass(ass);

        Assert.Single(cues);
        Assert.Equal(TimeSpan.FromSeconds(2), cues[0].Start);
        Assert.Equal("No format line", cues[0].Text);
    }

    [Fact]
    public void Ass_IgnoresSectionsOtherThanEvents_AndMalformedLines()
    {
        const string ass = """
            [Script Info]
            Dialogue: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,not in events

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,bad-time,0:00:02.00,Default,,0,0,0,,dropped
            Dialogue: garbage line
            Dialogue: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,kept
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Ass(ass);

        Assert.Single(cues);
        Assert.Equal("kept", cues[0].Text);
    }

    [Fact]
    public void Ass_SsaCentisecondTimes_Parse()
    {
        // SSA (older) files use the same H:MM:SS.cc shape.
        const string ssa = """
            [Events]
            Format: Marked, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: Marked,0:00:01.10,0:00:02.20,Default,,0,0,0,,SSA cue
            """;

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Ass(ssa);

        Assert.Single(cues);
        Assert.Equal(TimeSpan.FromMilliseconds(1100), cues[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(2200), cues[0].End);
    }

    // --- dispatch ---

    [Fact]
    public void Dispatch_RoutesByFormat()
    {
        Assert.Single(SubtitleParsers.Parse(SubtitleFormat.Srt, "1\n00:00:01,000 --> 00:00:02,000\nOne"));
        Assert.Single(SubtitleParsers.Parse(SubtitleFormat.WebVtt, "WEBVTT\n\n00:01.000 --> 00:02.000\nTwo"));
        Assert.Single(SubtitleParsers.Parse(SubtitleFormat.Ass, "[Events]\nDialogue: 0,0:00:01.00,0:00:02.00,D,,0,0,0,,Three"));
        Assert.Single(SubtitleParsers.Parse(SubtitleFormat.MicroDvd, "{25}{50}Four"));
        Assert.Single(SubtitleParsers.Parse(SubtitleFormat.SubViewer, "0:00:01.00,0:00:02.00\nFive"));
    }

    // --- MicroDVD / SubViewer (review item 13: .sub text formats) ---

    [Fact]
    public void MicroDvd_ParsesFrameRanges_DefaultFps25()
    {
        const string content = "{25}{50}Hello there\n{75}{100}Second cue";

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.MicroDvd(content);

        Assert.Equal(2, cues.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start); // 25/25
        Assert.Equal(TimeSpan.FromSeconds(2), cues[0].End);   // 50/25
        Assert.Equal("Hello there", cues[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(3), cues[1].Start); // 75/25
    }

    [Fact]
    public void MicroDvd_FpsDeclarationLine_IsHonored_NotACue()
    {
        const string content = "{1}{1}23.976\n{24}{48}Timed at 23.976";

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.MicroDvd(content);

        Assert.Single(cues); // the declaration produced no cue
        Assert.Equal(TimeSpan.FromSeconds(24 / 23.976), cues[0].Start); // same expression as the parser → ms-identical
        Assert.Equal("Timed at 23.976", cues[0].Text);
    }

    [Fact]
    public void MicroDvd_ToleratesGarbageLines_PipeBreaksAndOverrides()
    {
        const string content = "not microdvd at all\n{5}{10}First|second and {\\an8}override\n{20}{15}backwards";

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.MicroDvd(content);

        Assert.Single(cues); // garbage skipped, end<start skipped
        Assert.Equal("First second and override", cues[0].Text); // | → space, {\...} stripped by CleanText
    }

    [Fact]
    public void SubViewer_ParsesTimePairs_WithHeadersAndBlankSeparatedText()
    {
        const string content = "[INFORMATION]\n\n[SUBTITLE]\n0:00:20.00,0:00:30.00\nLine one\nline two\n\n0:00:40.00,0:00:45.00\nSecond";

        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.SubViewer(content);

        Assert.Equal(2, cues.Count);
        Assert.Equal(TimeSpan.FromSeconds(20), cues[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(30), cues[0].End);
        Assert.Equal("Line one line two", cues[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(40), cues[1].Start);
        Assert.Equal("Second", cues[1].Text);
    }

    // --- content sniff (unhelpful extensions, notably .sub) ---

    [Fact]
    public void SniffFormat_DetectsMicroDvdAndSubViewer_AndKeepsSrt()
    {
        Assert.Equal(SubtitleFormat.MicroDvd, SubtitleCodecs.SniffFormat("{1}{1}25\n{25}{50}Hello"));
        Assert.Equal(SubtitleFormat.SubViewer, SubtitleCodecs.SniffFormat("[SUBTITLE]\n0:00:20.00,0:00:30.00\nText"));
        Assert.Equal(SubtitleFormat.Srt, SubtitleCodecs.SniffFormat("1\n00:00:01,000 --> 00:00:02,000\nCue"));
        Assert.Equal(SubtitleFormat.Srt, SubtitleCodecs.SniffFormat("no cues in here at all"));
    }

    [Fact]
    public void IsBitmapBytes_SeparatesBinaryVobSubFromTextAndUtf16Bom()
    {
        Assert.True(SubtitleCodecs.IsBitmapBytes(new byte[] { 0x00, 0x00, 0x01, 0xBA, 0x00, 0x44, 0x00, 0x01, 0x99, 0x00, 0x77, 0x00 }));
        Assert.False(SubtitleCodecs.IsBitmapBytes("{25}{50}plain microdvd text"u8.ToArray()));
        // UTF-16 BOM: NULs are legitimate text here, never bitmap.
        Assert.False(SubtitleCodecs.IsBitmapBytes(new byte[] { 0xFF, 0xFE, 0x61, 0x00, 0x62, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }));
    }
}
