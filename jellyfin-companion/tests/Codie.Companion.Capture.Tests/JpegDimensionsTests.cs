using Codie.Companion.Capture;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class JpegDimensionsTests
{
    [Fact]
    public void Reads_WidthAndHeight_FromSof0()
    {
        byte[] jpeg = FakeJpeg.Create(640, 360);

        Assert.True(JpegDimensions.TryRead(jpeg, out int width, out int height));
        Assert.Equal(640, width);
        Assert.Equal(360, height);
    }

    [Fact]
    public void Rejects_Garbage()
    {
        Assert.False(JpegDimensions.TryRead(new byte[] { 1, 2, 3, 4 }, out _, out _));
        Assert.False(JpegDimensions.TryRead(Array.Empty<byte>(), out _, out _));
        Assert.False(JpegDimensions.TryRead("not a jpeg at all"u8.ToArray(), out _, out _));
    }

    [Fact]
    public void IsJpeg_ChecksMagicBytes()
    {
        Assert.True(JpegDimensions.IsJpeg(FakeJpeg.Create(4, 4)));
        Assert.False(JpegDimensions.IsJpeg(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
    }

    [Fact]
    public void Rejects_TruncatedSof()
    {
        byte[] jpeg = FakeJpeg.Create(640, 360);
        Assert.False(JpegDimensions.TryRead(jpeg.AsSpan(0, 8), out _, out _));
    }
}
