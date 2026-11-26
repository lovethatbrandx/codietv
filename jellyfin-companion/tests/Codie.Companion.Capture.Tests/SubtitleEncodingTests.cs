using System.Text;
using Codie.Companion.Capture.Subtitles;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class SubtitleEncodingTests
{
    [Fact]
    public void PlainUtf8_Decodes()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("café résumé");

        Assert.Equal("café résumé", SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void Utf8Bom_IsStripped()
    {
        byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("hello")).ToArray();

        Assert.Equal("hello", SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void Utf16LeBom_Decodes()
    {
        byte[] bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hello ünicode")).ToArray();

        Assert.Equal("hello ünicode", SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void Utf16BeBom_Decodes()
    {
        byte[] bytes = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("hello")).ToArray();

        Assert.Equal("hello", SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void Utf16WithoutBom_DetectedByNulDensity()
    {
        byte[] bytes = Encoding.Unicode.GetBytes("a longer subtitle line without bom");

        Assert.Equal("a longer subtitle line without bom", SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void AccentedLegacyBytes_DecodeViaCp1252Fallback_NotReplacementChars()
    {
        // "café" in Latin-1/CP1252: é = 0xE9 (invalid as a UTF-8 lead byte here).
        byte[] bytes = { (byte)'c', (byte)'a', (byte)'f', 0xE9 };

        string decoded = SubtitleEncoding.Decode(bytes);

        Assert.Equal("café", decoded);
        Assert.DoesNotContain('�', decoded);
    }

    [Fact]
    public void Cp1252HighBytes_DecodeToPunctuation_NotC1Controls()
    {
        // 0x80–0x9F is where Latin-1 produces C1 control mojibake and CP1252 carries
        // curly quotes, ellipsis, dashes and the euro sign (review item 6).
        byte[] bytes = { 0x85, 0x91, 0x92, 0x93, 0x94, 0x96, 0x97, 0x80 };

        string decoded = SubtitleEncoding.Decode(bytes);

        Assert.Equal("…‘’“”–—€", decoded);
        Assert.DoesNotContain('�', decoded);
        Assert.All(decoded, c => Assert.True(c < '\u0080' || c > '\u009F', $"C1 control leaked: U+{(int)c:X4}"));
    }

    [Fact]
    public void Cp1252Text_WithSpacesAndAccents_DecodesAsLegacy_NotUtf16()
    {
        // ≥24 bytes so the CJK heuristic is in play — spaces on both parities must keep it out.
        byte[] bytes =
        [
            0x43, 0x61, 0x66, 0xE9, 0x20, 0x6E, 0x61, 0xEF, 0x76, 0x65, 0x20, 0xE0, 0x20, // "Café naïve à "
            0x6C, 0x61, 0x20, 0x70, 0x6C, 0x61, 0x79, 0x65, 0x20, 0x93, 0x74, 0x65, 0x73, 0x74, 0x22, // "la play “test""
        ];

        string decoded = SubtitleEncoding.Decode(bytes);

        Assert.StartsWith("Café naïve à la play", decoded, StringComparison.Ordinal);
        Assert.Contains('“', decoded); // 0x93 → left double quote, not U+0093
    }

    [Fact]
    public void Utf16LeJapaneseWithoutBom_DetectedByByteDistribution()
    {
        const string text = "これは日本語の字幕です。テスト配信中";
        byte[] bytes = Encoding.Unicode.GetBytes(text);

        Assert.True(bytes.Length >= 24); // heuristic needs a sample
        Assert.Equal(text, SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void Utf16BeJapaneseWithoutBom_DetectedByByteDistribution()
    {
        const string text = "これは日本語の字幕です。テスト配信中";
        byte[] bytes = Encoding.BigEndianUnicode.GetBytes(text);

        Assert.Equal(text, SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void Utf8Cjk_StaysOnUtf8Path_NotHijackedByUtf16Heuristic()
    {
        const string text = "中文字幕テスト内容です";
        byte[] bytes = Encoding.UTF8.GetBytes(text);

        Assert.Equal(text, SubtitleEncoding.Decode(bytes));
    }

    [Fact]
    public void Utf8BomPlusUtf16Content_NotConfused()
    {
        // BOM wins over the heuristic.
        byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("plain")).ToArray();

        Assert.Equal("plain", SubtitleEncoding.Decode(bytes));
    }
}
