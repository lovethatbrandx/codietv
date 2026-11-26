using Codie.Companion.Capture.Subtitles;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class EmbeddedSubtitleCacheTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _temp.Dispose();
    }

    private string SubFile(string name, byte[]? content = null, DateTime? writtenAt = null)
    {
        string path = Path.Combine(_temp.FullPath, name);
        File.WriteAllBytes(path, content ?? new byte[] { 1 });
        if (writtenAt is not null)
        {
            File.SetLastWriteTimeUtc(path, writtenAt.Value);
        }

        return path;
    }

    [Fact]
    public void PathFor_IsStablePerMediaAndStream()
    {
        var cache = new EmbeddedSubtitleCache(_temp.FullPath);

        string first = cache.PathFor("movie.mkv", 0);
        string again = cache.PathFor("movie.mkv", 0);
        string other = cache.PathFor("movie.mkv", 1);
        string otherMedia = cache.PathFor("other.mkv", 0);

        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
        Assert.NotEqual(first, otherMedia);
        Assert.StartsWith("subs_", Path.GetFileName(first), StringComparison.Ordinal);
        Assert.EndsWith(".srt", first, StringComparison.Ordinal);
    }

    [Fact]
    public void Prune_EvictsOldest_WhenOverFileCount()
    {
        var cache = new EmbeddedSubtitleCache(_temp.FullPath, maxBytes: long.MaxValue, maxFiles: 5);
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 8; i++)
        {
            SubFile($"subs_{i:D2}.srt", writtenAt: baseTime.AddMinutes(i));
        }

        cache.Prune();

        string[] remaining = Directory.GetFiles(_temp.FullPath, "subs_*.srt");
        Assert.Equal(5, remaining.Length);
        Assert.DoesNotContain(Path.Combine(_temp.FullPath, "subs_00.srt"), remaining);
        Assert.DoesNotContain(Path.Combine(_temp.FullPath, "subs_02.srt"), remaining);
        Assert.Contains(Path.Combine(_temp.FullPath, "subs_03.srt"), remaining);
        Assert.Contains(Path.Combine(_temp.FullPath, "subs_07.srt"), remaining);
    }

    [Fact]
    public void Prune_EvictsUntilUnderByteBudget()
    {
        var cache = new EmbeddedSubtitleCache(_temp.FullPath, maxBytes: 1000, maxFiles: int.MaxValue);
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 4; i++)
        {
            SubFile($"subs_{i:D2}.srt", new byte[400], baseTime.AddMinutes(i));
        }

        cache.Prune();

        string[] remaining = Directory.GetFiles(_temp.FullPath, "subs_*.srt");
        Assert.Equal(2, remaining.Length); // 800 bytes ≤ 1000
        Assert.Contains(Path.Combine(_temp.FullPath, "subs_02.srt"), remaining);
        Assert.Contains(Path.Combine(_temp.FullPath, "subs_03.srt"), remaining);
    }

    [Fact]
    public void TryGet_TouchesEntry_SoItSurvivesPruning()
    {
        var cache = new EmbeddedSubtitleCache(_temp.FullPath, maxBytes: long.MaxValue, maxFiles: 1);
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        string older = SubFile("subs_a.srt", writtenAt: baseTime);
        string newer = SubFile("subs_b.srt", writtenAt: baseTime.AddMinutes(1));

        Assert.Equal(older, cache.TryGet(older)); // touch promotes it to "now"
        cache.Prune();

        string[] remaining = Directory.GetFiles(_temp.FullPath, "subs_*.srt");
        Assert.Contains(older, remaining);
        Assert.DoesNotContain(newer, remaining);
    }

    [Fact]
    public void Commit_PromotesTempFile_AndCleansItUp()
    {
        var cache = new EmbeddedSubtitleCache(_temp.FullPath);
        string temp = SubFile("subs_x.srt.tmpabc");
        string final = Path.Combine(_temp.FullPath, "subs_final.srt");

        cache.Commit(temp, final);

        Assert.False(File.Exists(temp));
        Assert.True(File.Exists(final));
    }

    [Fact]
    public void TryGet_MissingEntry_ReturnsNull()
    {
        var cache = new EmbeddedSubtitleCache(_temp.FullPath);

        Assert.Null(cache.TryGet(Path.Combine(_temp.FullPath, "subs_nope.srt")));
    }
}
