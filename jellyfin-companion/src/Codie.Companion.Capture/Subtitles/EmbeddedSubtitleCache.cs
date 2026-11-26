using System.Security.Cryptography;
using System.Text;

namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// Bounded extract-once cache for embedded subtitles (extracted to SRT under the injected
/// cache dir). Evicts least-recently-used entries when file count or total bytes exceed
/// the bounds — a bounded temp cache with cleanup (§1.2).
/// </summary>
internal sealed class EmbeddedSubtitleCache
{
    internal const string Extension = ".srt";

    private readonly long _maxBytes;
    private readonly int _maxFiles;

    public EmbeddedSubtitleCache(string directory, long maxBytes = 32L * 1024 * 1024, int maxFiles = 32)
    {
        Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _maxBytes = maxBytes;
        _maxFiles = maxFiles;
    }

    public string Directory { get; }

    public string PathFor(string mediaPath, int streamIndex)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{mediaPath}|{streamIndex}")))[..32].ToLowerInvariant();
        return Path.Combine(Directory, $"subs_{key}{Extension}");
    }

    /// <summary>Returns the cached SRT path and marks it recently used, or null.</summary>
    public string? TryGet(string cachePath)
    {
        if (!File.Exists(cachePath))
        {
            return null;
        }

        try
        {
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow);
        }
        catch (IOException)
        {
            // Touch is best-effort; the file is still usable.
        }

        return cachePath;
    }

    /// <summary>Atomically promotes a completed extraction into the cache, then prunes.</summary>
    public void Commit(string tempPath, string cachePath)
    {
        File.Move(tempPath, cachePath, overwrite: true);
        Prune();
    }

    public void Prune()
    {
        DirectoryInfo info = new(Directory);
        if (!info.Exists)
        {
            return;
        }

        FileInfo[] files = info.GetFiles($"subs_*{Extension}");
        Array.Sort(files, static (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));

        long total = files.Sum(static f => f.Length);
        for (int i = 0; i < files.Length;)
        {
            bool overCount = files.Length - i > _maxFiles;
            bool overBytes = total > _maxBytes;
            if (!overCount && !overBytes)
            {
                break;
            }

            try
            {
                total -= files[i].Length;
                files[i].Delete();
                i++;
            }
            catch (IOException)
            {
                // Skip undeletable entries; bounds stay best-effort.
                i++;
            }
            catch (UnauthorizedAccessException)
            {
                i++;
            }
        }
    }
}
