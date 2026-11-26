namespace Codie.Companion.Capture.Subtitles;

public enum SubtitleFormat
{
    Unknown = 0,
    Srt,
    WebVtt,
    Ass,

    /// <summary>MicroDVD (<c>{start}{end}text</c>, frame-based — fps resolved by the parser).</summary>
    MicroDvd,

    /// <summary>SubViewer 1/2 (<c>h:mm:ss.cc,h:mm:ss.cc</c> pairs, comma-separated).</summary>
    SubViewer,
}

/// <summary>Codec/extension classification for subtitle candidates.</summary>
public static class SubtitleCodecs
{
    private static readonly string[] BitmapCodecs =
    {
        "hdmv_pgs_subtitle",
        "pgssub",
        "pgs",
        "dvd_subtitle",
        "dvdsub",
        "vobsub",
        "dvb_subtitle",
        "dvbsub",
        "xsub",
    };

    // VobSub *data* is .sub — but the same extension carries two TEXT formats (MicroDVD,
    // SubViewer), so extension alone must not class a file as bitmap: only the codec or an
    // unambiguous extension (.sup PGS, .idx VobSub index) does. Ambiguous .sub files are
    // resolved by content sniff in IsBitmapBytes/FormatFromPath → SniffFormat.
    private static readonly string[] BitmapExtensions = { ".sup", ".idx" };

    public static bool IsBitmapCodec(string? codec)
    {
        if (string.IsNullOrWhiteSpace(codec))
        {
            return false;
        }

        string normalized = codec.Trim().ToLowerInvariant();
        foreach (string candidate in BitmapCodecs)
        {
            if (normalized == candidate || normalized.Contains(candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsBitmapPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string ext = Path.GetExtension(path).ToLowerInvariant();
        return BitmapExtensions.Contains(ext, StringComparer.Ordinal);
    }

    /// <summary>Format of an external file by extension; Unknown when the extension says nothing
    /// (notably <c>.sub</c>: MicroDVD and SubViewer are text, VobSub is bitmap — resolved by
    /// content sniff in the provider).</summary>
    public static SubtitleFormat FormatFromPath(string? path)
    {
        string ext = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".srt" => SubtitleFormat.Srt,
            ".vtt" or ".webvtt" => SubtitleFormat.WebVtt,
            ".ass" or ".ssa" => SubtitleFormat.Ass,
            _ => SubtitleFormat.Unknown,
        };
    }

    /// <summary>
    /// Content sniff for files with unhelpful extensions: binary subtitle data (VobSub .sub
    /// carries MPEG packets — dense NULs) vs text. A UTF-16 BOM exempts a file (text with
    /// legitimate NULs). Runs BEFORE decoding so binary data never reaches the UTF-16 heuristic.
    /// </summary>
    public static bool IsBitmapBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2
            && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            return false;
        }

        int probe = Math.Min(bytes.Length, 1024);
        int nuls = 0;
        for (int i = 0; i < probe; i++)
        {
            if (bytes[i] == 0)
            {
                nuls++;
            }
        }

        return nuls > probe / 10;
    }

    /// <summary>Content sniff for files with unhelpful extensions.</summary>
    public static SubtitleFormat SniffFormat(string content)
    {
        string head = content.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (head.StartsWith("WEBVTT", StringComparison.Ordinal))
        {
            return SubtitleFormat.WebVtt;
        }

        if (head.Contains("Dialogue:", StringComparison.Ordinal) && head.Contains("[Events]", StringComparison.Ordinal))
        {
            return SubtitleFormat.Ass;
        }

        // Definitive markers first; then scan the first lines for MicroDVD/SubViewer cues
        // (SubViewer 2 puts [INFORMATION]/[SUBTITLE] headers before the first cue).
        int scanned = 0;
        foreach (string raw in head.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Contains("-->", StringComparison.Ordinal))
            {
                return SubtitleFormat.Srt;
            }

            if (SubtitleParsers.TryParseMicroDvdLine(line, out _, out _, out _))
            {
                return SubtitleFormat.MicroDvd;
            }

            if (LooksLikeSubViewer(line))
            {
                return SubtitleFormat.SubViewer;
            }

            if (++scanned >= 8)
            {
                break;
            }
        }

        return SubtitleFormat.Srt;
    }

    /// <summary><c>0:00:20.00,0:00:30.00</c> — one comma, both sides clock-like.</summary>
    private static bool LooksLikeSubViewer(string line)
    {
        int comma = line.IndexOf(',');
        if (comma <= 0 || comma != line.LastIndexOf(','))
        {
            return false;
        }

        return LooksLikeClock(line[..comma]) && LooksLikeClock(line[(comma + 1)..]);
    }

    private static bool LooksLikeClock(string side)
    {
        side = side.Trim();
        int colons = 0;
        int digits = 0;
        foreach (char c in side)
        {
            if (c is >= '0' and <= '9')
            {
                digits++;
            }
            else if (c == ':')
            {
                colons++;
            }
            else if (c is '.' or ',')
            {
                continue;
            }
            else
            {
                return false;
            }
        }

        return colons is >= 1 and <= 2 && digits >= 2;
    }
}
