namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// In-memory cache of parsed external subtitle files, keyed by resolved path and validated by
/// (mtime, length): a multi-megabyte full-movie SRT is decoded+parsed once per change instead
/// of on every window query (only embedded streams were cached before). Bounded (16 entries,
/// LRU) and locked — window queries arrive from the cadence loop and recall tools
/// concurrently. Tradeoff (standard stat-cache limit): a rewrite that preserves both mtime
/// and length is undetectable.
/// </summary>
internal sealed class ExternalSubtitleCache
{
    internal const int MaxEntries = 16;

    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _mru = new();

    private sealed record Entry(DateTime LastWriteUtc, long Length, IReadOnlyList<SubtitleLine> Cues);

    /// <summary>Cached cues when the file's current stat matches the cached one; null on miss or staleness.</summary>
    public IReadOnlyList<SubtitleLine>? TryGet(string path, DateTime lastWriteUtc, long length)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue(path, out Entry? entry))
            {
                return null;
            }

            if (entry.LastWriteUtc != lastWriteUtc || entry.Length != length)
            {
                _entries.Remove(path);
                _mru.Remove(path);
                return null;
            }

            _mru.Remove(path);
            _mru.AddFirst(path);
            return entry.Cues;
        }
    }

    public void Commit(string path, DateTime lastWriteUtc, long length, IReadOnlyList<SubtitleLine> cues)
    {
        lock (_sync)
        {
            _entries.Remove(path);
            _mru.Remove(path);
            _entries[path] = new Entry(lastWriteUtc, length, cues);
            _mru.AddFirst(path);
            while (_entries.Count > MaxEntries && _mru.Last is not null)
            {
                _entries.Remove(_mru.Last.Value);
                _mru.RemoveLast();
            }
        }
    }
}
