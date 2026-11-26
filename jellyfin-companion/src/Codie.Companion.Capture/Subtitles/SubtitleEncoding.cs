using System.Text;

namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// Subtitle file decoding: UTF-8 by default (strict, so invalid sequences fall through),
/// BOM-detected UTF-16, a NUL-density heuristic for BOM-less UTF-16 (Latin text), a byte
/// distribution heuristic for BOM-less UTF-16 CJK (only reached once strict UTF-8 fails —
/// UTF-8 always accepts plain ASCII, which anchors the default), and Windows-1252-compatible
/// Latin-1 as the last resort (Q3: external-file encoding edge cases — CP1252 is the dominant
/// legacy subtitle encoding; plain Latin-1 would render 0x80–0x9F as C1 controls = mojibake).
/// </summary>
internal static class SubtitleEncoding
{
    // CP1252's 0x80–0x9F assignments (Latin-1 leaves those as C1 controls: ’ “ ” … — Š œ).
    private static readonly char[] Cp1252High = new char[0x20]
    {
        '€', '\u0081', '‚', 'ƒ', '„', '…', '†', '‡',
        'ˆ', '‰', 'Š', '‹', 'Œ', '\u008D', 'Ž', '\u008F',
        '\u0090', '‘', '’', '“', '”', '•', '–', '—',
        '˜', '™', 'š', '›', 'œ', '\u009D', 'ž', 'Ÿ',
    };

    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return StripBom(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return StripBom(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2));
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return StripBom(Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2));
        }

        if (LooksLikeUtf16Latin(bytes, out bool bigEndian))
        {
            return bigEndian
                ? Encoding.BigEndianUnicode.GetString(bytes)
                : Encoding.Unicode.GetString(bytes);
        }

        try
        {
            var strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return StripBom(strictUtf8.GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            // Strict UTF-8 failed: either BOM-less UTF-16 CJK (bytes scrambled into invalid
            // sequences) or a legacy single-byte file — disambiguate before falling back.
            if (LooksLikeUtf16Cjk(bytes, out bigEndian))
            {
                return bigEndian
                    ? Encoding.BigEndianUnicode.GetString(bytes)
                    : Encoding.Unicode.GetString(bytes);
            }

            return DecodeLegacy(bytes);
        }
    }

    /// <summary>Windows-1252-compatible byte fallback: identity below 0xA0 except the CP1252 0x80–0x9F map.</summary>
    private static string DecodeLegacy(byte[] bytes)
    {
        var chars = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            chars[i] = b switch
            {
                < 0x80 => (char)b,
                < 0xA0 => Cp1252High[b - 0x80],
                _ => (char)b, // Latin-1 agrees with CP1252 for 0xA0–0xFF
            };
        }

        return new string(chars);
    }

    /// <summary>NUL-density check for BOM-less UTF-16 carrying Latin/ASCII text (runs before strict UTF-8).</summary>
    private static bool LooksLikeUtf16Latin(byte[] bytes, out bool bigEndian)
    {
        bigEndian = false;
        int sample = Math.Min(bytes.Length, 512);
        if (sample < 6)
        {
            return false;
        }

        int evenNuls = 0;
        int oddNuls = 0;
        for (int i = 0; i < sample; i++)
        {
            if (bytes[i] == 0)
            {
                if ((i & 1) == 0)
                {
                    evenNuls++;
                }
                else
                {
                    oddNuls++;
                }
            }
        }

        // Latin text in UTF-16LE puts NULs on odd indices (and vice versa for BE).
        if (oddNuls >= sample / 4 && oddNuls > evenNuls * 2)
        {
            return true;
        }

        if (evenNuls >= sample / 4 && evenNuls > oddNuls * 2)
        {
            bigEndian = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// BOM-less UTF-16 CJK/kana has almost no NULs (both bytes of a BMP unit are non-zero),
    /// so the NUL-density check misses it and strict UTF-8 rejects the scrambled bytes.
    /// Discriminators: (a) the high-byte parity holds ≥60% of its bytes in 0x30–0x9F
    /// (CJK 0x4E–0x9F, kana 0x30) — UTF-8 CJK is only ~33% there (lead bytes 0xE4–0xE9
    /// out of band) and never reaches this method (UTF-8 accepts it);
    /// (b) that parity has essentially no non-NUL bytes below 0x30 — Latin CP1252 files put
    /// spaces/punctuation on both parities. Cheap heuristic; runs only after strict UTF-8
    /// failed, so plain ASCII can never false-positive here. Documented residual: legacy
    /// single-byte files that are punctuation-free on the high-byte parity could still be
    /// misread as UTF-16 (rare — CP1252 prose carries spaces and 0x9x bytes).
    /// </summary>
    private static bool LooksLikeUtf16Cjk(byte[] bytes, out bool bigEndian)
    {
        bigEndian = false;
        int sample = Math.Min(bytes.Length, 512);
        if (sample < 24)
        {
            return false;
        }

        int half = sample / 2;
        int oddInBand = 0;
        int evenInBand = 0;
        int oddLowNonNul = 0;
        int evenLowNonNul = 0;
        for (int i = 0; i < sample; i++)
        {
            byte b = bytes[i];
            bool low = b is > 0 and < 0x30;
            if ((i & 1) == 0)
            {
                if (b is >= 0x30 and <= 0x9F)
                {
                    evenInBand++;
                }

                if (low)
                {
                    evenLowNonNul++;
                }
            }
            else
            {
                if (b is >= 0x30 and <= 0x9F)
                {
                    oddInBand++;
                }

                if (low)
                {
                    oddLowNonNul++;
                }
            }
        }

        // LE: highs odd (≥60% in-band, no sub-0x30 mass beyond NULs).
        if (oddInBand * 5 >= half * 3 && oddLowNonNul * 40 <= half)
        {
            bigEndian = false;
            return true;
        }

        // BE: mirrored.
        if (evenInBand * 5 >= half * 3 && evenLowNonNul * 40 <= half)
        {
            bigEndian = true;
            return true;
        }

        return false;
    }

    private static string StripBom(string text)
        => text.Length > 0 && text[0] == (char)0xFEFF ? text[1..] : text;
}
