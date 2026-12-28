using System.Globalization;

namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// <see cref="ISubtitleWindowProvider"/>: resolves the best subtitle candidate
/// (language preference → external before embedded), parses external files directly and
/// embedded text streams once via ffmpeg to SRT (bounded cache), applies the manual
/// offset, and windows cues around the position. Bitmap codecs are logged and skipped;
/// a timeline that overruns the container duration is flagged as a bad rip (Q3/Q16).
/// </summary>
public sealed class SubtitleWindowProvider : ISubtitleWindowProvider
{
    private const int ExtractionTimeoutSeconds = 60;
    private static readonly TimeSpan BadRipMargin = TimeSpan.FromSeconds(5);

    private readonly IFfmpegLocator _locator;
    private readonly IProcessRunner _runner;
    private readonly SemaphoreSlim _ffmpegGate;
    private readonly EmbeddedSubtitleCache _cache;
    private readonly SubtitleExtractionBackoff _backoff;
    private readonly ExternalSubtitleCache _externalCache = new();
    private readonly Func<string, byte[]> _readAllBytes;
    private readonly IPathSubstitutor _pathSubstitutor;
    private readonly ICaptureLogger _log;

    /// <param name="ffmpegGate">
    /// Shared with <see cref="FfmpegFrameExtractor"/> so at most one ffmpeg runs at a time (§1.2):
    /// pass the SAME SemaphoreSlim instance to both constructors. When omitted, each component
    /// falls back to its own private gate (self-serialized only — cross-component exclusion off).
    /// </param>
    /// <param name="readAllBytes">External-file read seam (tests count re-reads); defaults to File.ReadAllBytes.</param>
    /// <param name="clock">Time seam for the D3(b) extraction backoff ladder (tests walk the
    /// rungs without real 30 s/120 s waits); defaults to UtcNow.</param>
    public SubtitleWindowProvider(
        IFfmpegLocator locator,
        IProcessRunner runner,
        string cacheDirectory,
        SemaphoreSlim? ffmpegGate = null,
        IPathSubstitutor? pathSubstitutor = null,
        ICaptureLogger? log = null,
        Func<string, byte[]>? readAllBytes = null,
        Func<DateTimeOffset>? clock = null)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _ffmpegGate = ffmpegGate ?? new SemaphoreSlim(1, 1);
        _readAllBytes = readAllBytes ?? File.ReadAllBytes;
        _pathSubstitutor = pathSubstitutor ?? NoopPathSubstitutor.Instance;
        _log = log ?? NullCaptureLogger.Instance;
        _cache = new EmbeddedSubtitleCache(cacheDirectory ?? throw new ArgumentNullException(nameof(cacheDirectory)));
        _backoff = new SubtitleExtractionBackoff(_log, clock);
        Directory.CreateDirectory(cacheDirectory);
    }

    public void ResetBackoff() => _backoff.Reset();

    public async Task<SubtitleWindow> GetWindowAsync(MediaSourceRef source, TimeSpan position, SubtitleWindowOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<SubtitleStreamRef> candidates = OrderCandidates(source.SubtitleStreams, options.LanguagePreference);
        if (candidates.Count == 0)
        {
            return SubtitleWindow.None;
        }

        bool sawBitmap = false;
        bool sawExtractionFailure = false;
        bool sawParseFailure = false;
        string? bitmapDetail = null;
        string? failureDetail = null;

        foreach (SubtitleStreamRef candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsBitmap(candidate))
            {
                sawBitmap = true;
                bitmapDetail ??= Describe(candidate);
                _log.Warn($"subtitle stream skipped (bitmap codec, no OCR): {Describe(candidate)}");
                continue;
            }

            LoadResult loaded = await LoadAsync(candidate, source, cancellationToken).ConfigureAwait(false);
            switch (loaded.Status)
            {
                case LoadStatus.FileMissing:
                    continue;
                case LoadStatus.Bitmap:
                    sawBitmap = true;
                    bitmapDetail ??= Describe(candidate);
                    _log.Warn($"subtitle stream skipped (bitmap content, no OCR): {Describe(candidate)}");
                    continue;
                case LoadStatus.ExtractionFailed:
                    sawExtractionFailure = true;
                    failureDetail ??= Describe(candidate);
                    continue;
                case LoadStatus.ParseFailed:
                    sawParseFailure = true;
                    failureDetail ??= Describe(candidate);
                    continue;
            }

            IReadOnlyList<SubtitleLine> cues = loaded.Cues!;
            WarnIfBadRip(source, cues);
            return new SubtitleWindow
            {
                Lines = Window(cues, position, options),
                Status = SubtitleWindowStatus.Ok,
                Detail = Describe(candidate),
            };
        }

        if (sawExtractionFailure)
        {
            return new SubtitleWindow { Status = SubtitleWindowStatus.ExtractionFailed, Detail = failureDetail };
        }

        if (sawParseFailure)
        {
            return new SubtitleWindow { Status = SubtitleWindowStatus.ParseFailed, Detail = failureDetail };
        }

        if (sawBitmap)
        {
            return new SubtitleWindow { Status = SubtitleWindowStatus.BitmapSkipped, Detail = bitmapDetail };
        }

        return SubtitleWindow.None;
    }

    private static IReadOnlyList<SubtitleStreamRef> OrderCandidates(IReadOnlyList<SubtitleStreamRef> streams, string? languagePreference)
        => streams
            .OrderBy(s => MatchesLanguage(s, languagePreference) ? 0 : 1)
            .ThenBy(s => s.IsExternal ? 0 : 1)
            .ToList();

    private static bool MatchesLanguage(SubtitleStreamRef stream, string? languagePreference)
    {
        if (string.IsNullOrWhiteSpace(languagePreference))
        {
            return true;
        }

        return string.Equals(stream.Language?.Trim(), languagePreference.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBitmap(SubtitleStreamRef candidate)
        => SubtitleCodecs.IsBitmapCodec(candidate.Codec)
           || (candidate.IsExternal && SubtitleCodecs.IsBitmapPath(candidate.Path));

    private static IReadOnlyList<SubtitleLine> Window(IReadOnlyList<SubtitleLine> cues, TimeSpan position, SubtitleWindowOptions options)
    {
        TimeSpan offset = TimeSpan.FromSeconds(options.OffsetSeconds);
        TimeSpan behind = options.LookBehind < TimeSpan.Zero ? TimeSpan.Zero : options.LookBehind;
        TimeSpan ahead = options.LookAhead < TimeSpan.Zero ? TimeSpan.Zero : options.LookAhead;
        TimeSpan from = position - behind;
        TimeSpan to = position + ahead;

        return cues
            .Select(c => c with { Start = c.Start + offset, End = c.End + offset })
            .Where(c => c.Start <= to && c.End >= from)
            .OrderBy(c => c.Start)
            .ThenBy(c => c.End)
            .ToList();
    }

    private void WarnIfBadRip(MediaSourceRef source, IReadOnlyList<SubtitleLine> cues)
    {
        if (source.Duration <= TimeSpan.Zero || cues.Count == 0)
        {
            return;
        }

        TimeSpan maxEnd = TimeSpan.Zero;
        foreach (SubtitleLine cue in cues)
        {
            if (cue.End > maxEnd)
            {
                maxEnd = cue.End;
            }
        }

        if (maxEnd > source.Duration + BadRipMargin)
        {
            _log.Warn(string.Create(
                CultureInfo.InvariantCulture,
                $"bad subtitle rip: timeline ends at {maxEnd:c} but container duration is {source.Duration:c} ({source.Path})"));
        }
    }

    private async Task<LoadResult> LoadAsync(SubtitleStreamRef candidate, MediaSourceRef source, CancellationToken cancellationToken)
    {
        if (candidate.IsExternal)
        {
            return LoadExternal(candidate);
        }

        if (!candidate.EmbeddedStreamIndex.HasValue)
        {
            return LoadResult.Fail(LoadStatus.FileMissing);
        }

        return await LoadEmbeddedAsync(candidate, source, cancellationToken).ConfigureAwait(false);
    }

    private LoadResult LoadExternal(SubtitleStreamRef candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate.Path))
        {
            return LoadResult.Fail(LoadStatus.FileMissing);
        }

        string path = _pathSubstitutor.Substitute(candidate.Path);
        try
        {
            if (!File.Exists(path))
            {
                return LoadResult.Fail(LoadStatus.FileMissing);
            }

            // Stat BEFORE the read: a change landing between read and stat must invalidate
            // on the next query (never serve stale content under a fresh mtime).
            var info = new FileInfo(path);
            DateTime lastWriteUtc = info.LastWriteTimeUtc;
            long length = info.Length;

            IReadOnlyList<SubtitleLine>? cached = _externalCache.TryGet(path, lastWriteUtc, length);
            if (cached is not null)
            {
                return LoadResult.Ok(cached); // parsed once per change — no re-read, no re-parse
            }

            byte[] bytes = _readAllBytes(path);
            if (bytes.Length == 0)
            {
                return LoadResult.Fail(LoadStatus.ParseFailed);
            }

            SubtitleFormat format = SubtitleCodecs.FormatFromPath(path);

            // Ambiguous extension (notably .sub): content decides bitmap vs text before decoding,
            // so VobSub binary never reaches the UTF-16 heuristic while MicroDVD/SubViewer parse.
            if (format == SubtitleFormat.Unknown && SubtitleCodecs.IsBitmapBytes(bytes))
            {
                return LoadResult.Fail(LoadStatus.Bitmap);
            }

            string text = SubtitleEncoding.Decode(bytes);
            if (format == SubtitleFormat.Unknown)
            {
                format = SubtitleCodecs.SniffFormat(text);
            }

            LoadResult result = ParseOrFail(format, text);
            if (result.Status == LoadStatus.Ok)
            {
                _externalCache.Commit(path, lastWriteUtc, length, result.Cues!);
            }

            return result;
        }
        catch (IOException)
        {
            return LoadResult.Fail(LoadStatus.FileMissing);
        }
        catch (UnauthorizedAccessException)
        {
            return LoadResult.Fail(LoadStatus.FileMissing);
        }
    }

    private async Task<LoadResult> LoadEmbeddedAsync(SubtitleStreamRef candidate, MediaSourceRef source, CancellationToken cancellationToken)
    {
        int streamIndex = candidate.EmbeddedStreamIndex!.Value;
        string cachePath = _cache.PathFor(source.Path, streamIndex);

        string? cached = _cache.TryGet(cachePath);
        if (cached is not null)
        {
            try
            {
                LoadResult parsed = ParseOrFail(SubtitleFormat.Srt, SubtitleEncoding.Decode(File.ReadAllBytes(cached)));
                if (parsed.Status == LoadStatus.ParseFailed)
                {
                    // Corrupt/truncated cache entry: drop it so the next query re-extracts.
                    File.Delete(cached);
                }

                return parsed;
            }
            catch (IOException)
            {
                return LoadResult.Fail(LoadStatus.ExtractionFailed);
            }
        }

        // D3(b): negative-state short-circuit BEFORE the shared ffmpeg gate and the runner —
        // a backing-off or given-up stream returns ExtractionFailed without contending the
        // one SemaphoreSlim the frame extractor shares (and without re-running a 60 s hang).
        if (_backoff.IsBackingOff(source.Path, streamIndex))
        {
            return LoadResult.Fail(LoadStatus.ExtractionFailed);
        }

        return await ExtractEmbeddedAsync(candidate, source, cachePath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LoadResult> ExtractEmbeddedAsync(SubtitleStreamRef candidate, MediaSourceRef source, string cachePath, CancellationToken cancellationToken)
    {
        string? ffmpeg = _locator.Resolve();
        if (ffmpeg is null)
        {
            _log.Warn("cannot extract embedded subtitles: no ffmpeg binary found");
            return LoadResult.Fail(LoadStatus.ExtractionFailed);
        }

        int streamIndex = candidate.EmbeddedStreamIndex!.Value;
        int ordinal = SubtitleOrdinal(source, candidate);
        string tempPath = $"{cachePath}.tmp{Guid.NewGuid():N}";
        try
        {
            await _ffmpegGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Q-item (hardware probe): the embedded ASS/SSA → SRT conversion below is
                // real-ffmpeg-unverified (ffmpeg build/flags on the target host). PLATFORM-NOTES §5
                // also flags ISubtitleEncoder as a Wave 3 replacement candidate.
                var request = new ProcessRequest
                {
                    FileName = ffmpeg,
                    Arguments = new[]
                    {
                        "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                        "-i", source.Path,
                        "-map", $"0:s:{ordinal}",
                        "-c:s", "srt",
                        // The temp path is "<cache>.srt.tmp<guid>" — the .tmp suffix hides
                        // the .srt extension, so ffmpeg cannot infer the output muxer and
                        // exits 234 ("Unable to choose an output format for …"). Declare
                        // the muxer explicitly; the cache commit reads/moves by path, so
                        // the temp filename itself stays as-is.
                        "-f", "srt",
                        tempPath,
                    },
                    Timeout = TimeSpan.FromSeconds(ExtractionTimeoutSeconds),
                };

                ProcessResult result = await _runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
                if (result.TimedOut)
                {
                    // D3(c): partial stderr on timeout (SystemProcessRunner returns it) so a
                    // silent hang is diagnosable from the log alone — distinct marker when
                    // ffmpeg wrote nothing before the kill. Backoff owns the warn (first
                    // failure loud, later attempts silent).
                    string stderr = string.IsNullOrWhiteSpace(result.StandardError)
                        ? SubtitleExtractionBackoff.NoStderrBeforeTimeout
                        : result.StandardError.Trim();
                    _backoff.RecordFailure(source.Path, streamIndex, $"subtitle extraction timed out: {Describe(candidate)} — {stderr}");
                    return LoadResult.Fail(LoadStatus.ExtractionFailed);
                }

                if (result.ExitCode != 0 || !File.Exists(tempPath))
                {
                    _backoff.RecordFailure(source.Path, streamIndex, $"subtitle extraction failed ({result.ExitCode}): {result.StandardError.Trim()}");
                    return LoadResult.Fail(LoadStatus.ExtractionFailed);
                }
            }
            finally
            {
                _ffmpegGate.Release();
            }

            LoadResult parsed = ParseOrFail(SubtitleFormat.Srt, SubtitleEncoding.Decode(File.ReadAllBytes(tempPath)));
            if (parsed.Status != LoadStatus.Ok)
            {
                // Post-extract parse failure (empty/unparseable SRT) counts against the ladder too.
                _backoff.RecordFailure(source.Path, streamIndex, $"subtitle extraction produced no cues (unparseable SRT): {Describe(candidate)}");
                return parsed;
            }

            _cache.Commit(tempPath, cachePath);
            return parsed;
        }
        catch (IOException ex)
        {
            _backoff.RecordFailure(source.Path, streamIndex, $"subtitle extraction I/O failure: {ex.Message}");
            return LoadResult.Fail(LoadStatus.ExtractionFailed);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// ffmpeg <c>-map 0:s:N</c> ordinal: N is the rank among the container's SUBTITLE streams,
    /// while Jellyfin's <c>MediaStream.Index</c> is global across all streams. Rank the global
    /// index against every embedded subtitle stream of the source (external files are not in the
    /// container and don't count). External-list entries without an index are ignored.
    /// </summary>
    internal static int SubtitleOrdinal(MediaSourceRef source, SubtitleStreamRef candidate)
    {
        int global = candidate.EmbeddedStreamIndex!.Value;
        int ordinal = 0;
        foreach (SubtitleStreamRef stream in source.SubtitleStreams)
        {
            if (stream.IsExternal || stream.EmbeddedStreamIndex is not int other)
            {
                continue;
            }

            if (other < global)
            {
                ordinal++;
            }
        }

        return ordinal;
    }

    private static LoadResult ParseOrFail(SubtitleFormat format, string text)
    {
        IReadOnlyList<SubtitleLine> cues = SubtitleParsers.Parse(format, text);
        return cues.Count > 0 ? LoadResult.Ok(cues) : LoadResult.Fail(LoadStatus.ParseFailed);
    }

    private static string Describe(SubtitleStreamRef candidate)
        => candidate.IsExternal
            ? $"external {candidate.Codec} {candidate.Path}"
            : $"embedded {candidate.Codec} stream {candidate.EmbeddedStreamIndex} ({candidate.Language ?? "und"})";

    private enum LoadStatus
    {
        Ok,
        FileMissing,
        Bitmap,
        ExtractionFailed,
        ParseFailed,
    }

    private readonly record struct LoadResult(LoadStatus Status, IReadOnlyList<SubtitleLine>? Cues)
    {
        public static LoadResult Ok(IReadOnlyList<SubtitleLine> cues) => new(LoadStatus.Ok, cues);

        public static LoadResult Fail(LoadStatus status) => new(status, null);
    }
}
