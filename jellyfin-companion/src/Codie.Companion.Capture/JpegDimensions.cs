namespace Codie.Companion.Capture;

/// <summary>Reads JPEG dimensions from the SOF marker without decoding the image.</summary>
internal static class JpegDimensions
{
    public static bool TryRead(ReadOnlySpan<byte> jpeg, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return false;
        }

        int offset = 2;
        while (offset + 3 < jpeg.Length)
        {
            if (jpeg[offset] != 0xFF)
            {
                offset++;
                continue;
            }

            byte marker = jpeg[offset + 1];
            if (marker == 0xFF)
            {
                offset++;
                continue;
            }

            // Standalone markers without a length field.
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                offset += 2;
                continue;
            }

            if (offset + 4 > jpeg.Length)
            {
                return false;
            }

            int segmentLength = (jpeg[offset + 2] << 8) | jpeg[offset + 3];
            if (segmentLength < 2)
            {
                return false;
            }

            bool isSof = marker >= 0xC0 && marker <= 0xCF
                && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isSof)
            {
                if (offset + 9 > jpeg.Length)
                {
                    return false;
                }

                height = (jpeg[offset + 5] << 8) | jpeg[offset + 6];
                width = (jpeg[offset + 7] << 8) | jpeg[offset + 8];
                return width > 0 && height > 0;
            }

            if (marker == 0xDA)
            {
                return false;
            }

            offset += 2 + segmentLength;
        }

        return false;
    }

    // Intentional twin of Codie.Code27's ChatTurnRequest.IsJpeg: STRUCTURE.md §3 isolates
    // Capture and Code27 from each other (both depend on nothing) — no shared assembly may
    // hold one copy; changing the magic bytes means changing both.
    public static bool IsJpeg(ReadOnlySpan<byte> bytes)
        => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
}
