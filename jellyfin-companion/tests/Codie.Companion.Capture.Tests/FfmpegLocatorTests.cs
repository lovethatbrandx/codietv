using Codie.Companion.Capture;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class FfmpegLocatorTests
{
    [Fact]
    public void ExplicitOverride_WinsOverEverything()
    {
        var locator = new FfmpegLocator(
            explicitOverride: @"C:\custom\ffmpeg.exe",
            jellyfinEncoderPath: @"C:\jellyfin\ffmpeg.exe",
            fileExists: _ => true);

        Assert.Equal(@"C:\custom\ffmpeg.exe", locator.Resolve());
    }

    [Fact]
    public void JellyfinConfigValue_UsedWhenOverrideMissing()
    {
        var locator = new FfmpegLocator(
            explicitOverride: @"C:\custom\ffmpeg.exe",
            jellyfinEncoderPath: @"C:\jellyfin\ffmpeg.exe",
            fileExists: p => p == @"C:\jellyfin\ffmpeg.exe");

        Assert.Equal(@"C:\jellyfin\ffmpeg.exe", locator.Resolve());
    }

    [Fact]
    public void JellyfinConfigDirectory_ResolvedToNestedBinary()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"codie-loc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            File.WriteAllBytes(exe, Array.Empty<byte>());

            var locator = new FfmpegLocator(jellyfinEncoderPath: dir, fileExists: File.Exists);
            Assert.Equal(exe, locator.Resolve());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void WellKnownJellyfinPath_BeatsPathEnvironment()
    {
        bool IsWellKnown(string p) =>
            p.Contains("jellyfin-ffmpeg", StringComparison.OrdinalIgnoreCase)
            || (p.Contains("Jellyfin", StringComparison.Ordinal) && p.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase));

        var locator = new FfmpegLocator(fileExists: IsWellKnown);

        string? resolved = locator.Resolve();
        Assert.NotNull(resolved);
        Assert.True(IsWellKnown(resolved!), $"expected a well-known jellyfin path, got {resolved}");
    }

    [Fact]
    public void PathEnvironment_IsLastResort()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"codie-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        File.WriteAllBytes(exe, Array.Empty<byte>());
        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        try
        {
            Environment.SetEnvironmentVariable("PATH", dir + Path.PathSeparator + originalPath);
            var locator = new FfmpegLocator(fileExists: File.Exists);

            Assert.Equal(exe, locator.Resolve());
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NothingResolves_ReturnsNull()
    {
        var locator = new FfmpegLocator(explicitOverride: @"C:\x\ffmpeg.exe", fileExists: _ => false);

        Assert.Null(locator.Resolve());
    }
}
