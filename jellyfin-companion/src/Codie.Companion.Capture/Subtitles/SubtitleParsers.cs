using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// SRT / WebVTT / ASS(SSA) → plain-text cues. Tolerant of malformed input: bad timestamps
/// and stray lines are skipped, never thrown (Q3). Markup, styling tags and ASS overrides
/// are stripped — only plain dialog text leaves this layer.
/// </summary>
internal static partial class SubtitleParsers
{
    private static readonly string[] DefaultEventFields =
        { "Layer", "Start", "End", "Style", "Name", "MarginL", "MarginR", "MarginV", "Effect", "Text" };

    public static IReadOnlyList<SubtitleLine> Parse(SubtitleFormat format, string content) => format switch
    {
        SubtitleFormat.WebVtt => WebVtt(content),
        SubtitleFormat.Ass => Ass(content),
        SubtitleFormat.MicroDvd => MicroDvd(content),
        SubtitleFormat.SubViewer => SubViewer(content),
        _ => Srt(content),
    };

    /// <summary>
    /// One MicroDVD cue line: <c>{startFrame}{endFrame}text</c> (digits only, trimmed text).
    /// The single brace-frame scan — the parser and the content sniff both route through it
    /// so their notions of "looks like MicroDVD" cannot drift apart.
    /// </summary>
    internal static bool TryParseMicroDvdLine(string line, out long startFrame, out long endFrame, out string text)
    {
        startFrame = 0;
        endFrame = 0;
        text = string.Empty;
        if (line.Length < 5 || line[0] != '{')
        {
            return false;
        }

        int close1 = line.IndexOf('}', 1);
        if (close1 <= 1 || close1 + 2 >= line.Length || line[close1 + 1] != '{')
        {
            return false;
        }

        int close2 = line.IndexOf('}', close1 + 2);
        if (close2 <= close1 + 2)
        {
            return false;
        }

        if (!long.TryParse(line.AsSpan(1, close1 - 1), NumberStyles.None, CultureInfo.InvariantCulture, out startFrame)
            || !long.TryParse(line.AsSpan(close1 + 2, close2 - close1 - 2), NumberStyles.None, CultureInfo.InvariantCulture, out endFrame))
        {
            return false;
        }

        text = line[(close2 + 1)..].Trim();
        return true;
    }

    /// <summary>
    /// MicroDVD: <c>{startFrame}{endFrame}text</c> per line, frame-based. A first line of the
    /// form <c>{1}{1}NNN</c> declares the fps (default 25 when absent — documented choice).
    /// </summary>
    public static IReadOnlyList<SubtitleLine> MicroDvd(string content)
    {
        var cues = new List<SubtitleLine>();
        double fps = 25.0;

        foreach (string raw in SplitLines(content))
        {
            string line = raw.Trim();
            if (!TryParseMicroDvdLine(line, out long startFrame, out long endFrame, out string text))
            {
                continue;
            }

            // fps declaration: first line with equal frame markers and a bare number in (0,120].
            if (cues.Count == 0 && startFrame == endFrame && text.Length > 0
                && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double declaredFps)
                && declaredFps > 0 && declaredFps <= 120)
            {
                fps = declaredFps;
                continue;
            }

            if (endFrame < startFrame || text.Length == 0)
            {
                continue;
            }

            AddCue(cues, FrameTime(startFrame, fps), FrameTime(endFrame, fps), text.Replace('|', ' '));
        }

        return cues;
    }

    private static TimeSpan FrameTime(long frame, double fps)
        => TimeSpan.FromSeconds(Math.Max(0, frame / fps));

    /// <summary>SubViewer 1/2: <c>h:mm:ss.cc,h:mm:ss.cc</c> line followed by its text until a blank line.</summary>
    public static IReadOnlyList<SubtitleLine> SubViewer(string content)
    {
        var cues = new List<SubtitleLine>();
        string[] lines = SplitLines(content);
        int i = 0;

        while (i < lines.Length)
        {
            string line = lines[i].Trim();
            i++;
            if (line.Length == 0 || line.StartsWith("[", StringComparison.Ordinal))
            {
                continue;
            }

            int comma = line.IndexOf(',');
            if (comma <= 0)
            {
                continue;
            }

            if (!TryParseTime(line[..comma].Trim(), out TimeSpan start)
                || !TryParseTime(line[(comma + 1)..].Trim(), out TimeSpan end))
            {
                continue;
            }

            var text = new StringBuilder();
            while (i < lines.Length && lines[i].Trim().Length > 0)
            {
                if (text.Length > 0)
                {
                    text.Append(' ');
                }

                text.Append(lines[i].Trim());
                i++;
            }

            AddCue(cues, start, end, text.ToString());
        }

        return cues;
    }

    public static IReadOnlyList<SubtitleLine> Srt(string content)
    {
        var cues = new List<SubtitleLine>();
        var text = new StringBuilder();
        TimeSpan start = default;
        TimeSpan end = default;
        bool inCue = false;

        foreach (string raw in SplitLines(content))
        {
            string line = raw.Trim();
            if (TryParseArrowLine(line, out TimeSpan s, out TimeSpan e))
            {
                FlushSrtCue(cues, text, start, end, inCue);
                start = s;
                end = e;
                inCue = true;
                text.Clear();
                continue;
            }

            if (!inCue)
            {
                continue;
            }

            if (line.Length == 0)
            {
                FlushSrtCue(cues, text, start, end, inCue);
                inCue = false;
                text.Clear();
                continue;
            }

            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(line);
        }

        FlushSrtCue(cues, text, start, end, inCue);
        return cues;
    }

    public static IReadOnlyList<SubtitleLine> WebVtt(string content)
    {
        var cues = new List<SubtitleLine>();
        string[] lines = SplitLines(content);
        int i = 0;

        if (i < lines.Length && lines[i].TrimStart().StartsWith("WEBVTT", StringComparison.Ordinal))
        {
            while (i < lines.Length && lines[i].Trim().Length > 0)
            {
                i++;
            }
        }

        while (i < lines.Length)
        {
            string line = lines[i].Trim();
            if (line.Length == 0)
            {
                i++;
                continue;
            }

            if (IsBlockKeyword(line, "NOTE") || IsBlockKeyword(line, "STYLE") || IsBlockKeyword(line, "REGION"))
            {
                while (i < lines.Length && lines[i].Trim().Length > 0)
                {
                    i++;
                }

                continue;
            }

            if (!TryParseArrowLine(line, out TimeSpan start, out TimeSpan end))
            {
                i++;
                continue;
            }

            i++;
            var text = new StringBuilder();
            while (i < lines.Length && lines[i].Trim().Length > 0)
            {
                if (text.Length > 0)
                {
                    text.Append(' ');
                }

                text.Append(lines[i].Trim());
                i++;
            }

            AddCue(cues, start, end, text.ToString());
        }

        return cues;
    }

    public static IReadOnlyList<SubtitleLine> Ass(string content)
    {
        var cues = new List<SubtitleLine>();
        string[] lines = SplitLines(content);
        bool inEvents = false;
        string[] fields = DefaultEventFields;

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                inEvents = line.Equals("[Events]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inEvents || line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                string[] parsed = line[7..].Split(',').Select(static f => f.Trim()).ToArray();
                if (parsed.Length >= 3)
                {
                    fields = parsed;
                }

                continue;
            }

            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int startIndex = Array.FindIndex(fields, static f => f.Equals("Start", StringComparison.OrdinalIgnoreCase));
            int endIndex = Array.FindIndex(fields, static f => f.Equals("End", StringComparison.OrdinalIgnoreCase));
            int textIndex = Array.FindIndex(fields, static f => f.Equals("Text", StringComparison.OrdinalIgnoreCase));
            if (startIndex < 0 || endIndex < 0)
            {
                continue;
            }

            if (textIndex < 0)
            {
                textIndex = fields.Length - 1;
            }

            string[] parts = line[9..].Split(',', textIndex + 1);
            if (parts.Length <= textIndex
                || !TryParseTime(parts[startIndex], out TimeSpan start)
                || !TryParseTime(parts[endIndex], out TimeSpan end))
            {
                continue;
            }

            AddCue(cues, start, end, CleanAssText(parts[textIndex]));
        }

        return cues;
    }

    private static void FlushSrtCue(List<SubtitleLine> cues, StringBuilder text, TimeSpan start, TimeSpan end, bool inCue)
    {
        if (!inCue)
        {
            return;
        }

        AddCue(cues, start, end, text.ToString());
    }

    private static void AddCue(List<SubtitleLine> cues, TimeSpan start, TimeSpan end, string rawText)
    {
        string cleaned = CleanText(rawText);
        if (cleaned.Length == 0)
        {
            return;
        }

        cues.Add(new SubtitleLine { Start = start, End = end, Text = cleaned });
    }

    private static string[] SplitLines(string content) => content.Split('\n');

    private static bool IsBlockKeyword(string line, string keyword)
        => line.Equals(keyword, StringComparison.Ordinal)
           || line.StartsWith(keyword + ' ', StringComparison.Ordinal)
           || line.StartsWith(keyword + '\t', StringComparison.Ordinal);

    /// <summary>
    /// <c>start --&gt; end [settings]</c>: both times must parse (accepts <c>,</c>/<c>.</c>
    /// millisecond separators, 1–3 time parts, and trailing cue settings).
    /// </summary>
    private static bool TryParseArrowLine(string line, out TimeSpan start, out TimeSpan end)
    {
        start = default;
        end = default;
        int arrow = line.IndexOf("-->", StringComparison.Ordinal);
        if (arrow < 0)
        {
            return false;
        }

        string left = line[..arrow].Trim();
        string right = line[(arrow + 3)..].Trim();
        int space = right.IndexOfAny(new[] { ' ', '\t' });
        if (space >= 0)
        {
            right = right[..space];
        }

        return TryParseTime(left, out start) && TryParseTime(right, out end);
    }

    /// <summary>Parses <c>H:MM:SS</c>, <c>MM:SS</c> or <c>SS</c> with <c>,</c>/<c>.</c> fractions.</summary>
    private static bool TryParseTime(string token, out TimeSpan result)
    {
        result = default;
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        string[] parts = token.Split(':');
        if (parts.Length is < 1 or > 3)
        {
            return false;
        }

        long hours = 0;
        long minutes = 0;
        string secondsPart;
        if (parts.Length == 3)
        {
            if (!TryParseCount(parts[0], out hours) || !TryParseCount(parts[1], out minutes))
            {
                return false;
            }

            secondsPart = parts[2];
        }
        else if (parts.Length == 2)
        {
            if (!TryParseCount(parts[0], out minutes))
            {
                return false;
            }

            secondsPart = parts[1];
        }
        else
        {
            secondsPart = parts[0];
        }

        int fractionMark = secondsPart.IndexOfAny(new[] { ',', '.' });
        string secondsText = fractionMark >= 0 ? secondsPart[..fractionMark] : secondsPart;
        if (!TryParseCount(secondsText, out long seconds) || minutes > 59 || seconds > 59)
        {
            return false;
        }

        long millis = 0;
        if (fractionMark >= 0)
        {
            string fraction = secondsPart[(fractionMark + 1)..];
            if (fraction.Length > 3)
            {
                fraction = fraction[..3];
            }

            if (!long.TryParse(fraction, NumberStyles.None, CultureInfo.InvariantCulture, out millis))
            {
                return false;
            }

            millis *= fraction.Length switch
            {
                1 => 100,
                2 => 10,
                _ => 1,
            };
        }

        result = TimeSpan.FromMilliseconds((((hours * 60) + minutes) * 60 + seconds) * 1000 + millis);
        return true;
    }

    private static bool TryParseCount(string text, out long value)
        => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static string CleanAssText(string text)
        => text
            .Replace("\\N", " ", StringComparison.Ordinal)
            .Replace("\\n", " ", StringComparison.Ordinal)
            .Replace("\\h", " ", StringComparison.Ordinal);

    private static string CleanText(string text)
    {
        string noOverrides = OverrideRegex().Replace(text, string.Empty);
        string noTags = TagRegex().Replace(noOverrides, string.Empty);
        string decoded = DecodeEntities(noTags);
        var words = decoded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }

    private static string DecodeEntities(string text)
    {
        if (!text.Contains('&', StringComparison.Ordinal))
        {
            return text;
        }

        return text
            .Replace("&nbsp;", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("&lt;", "<", StringComparison.OrdinalIgnoreCase)
            .Replace("&gt;", ">", StringComparison.OrdinalIgnoreCase)
            .Replace("&quot;", "\"", StringComparison.OrdinalIgnoreCase)
            .Replace("&#39;", "'", StringComparison.OrdinalIgnoreCase)
            .Replace("&#x27;", "'", StringComparison.OrdinalIgnoreCase)
            .Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\{[^}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex OverrideRegex();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex TagRegex();
}
