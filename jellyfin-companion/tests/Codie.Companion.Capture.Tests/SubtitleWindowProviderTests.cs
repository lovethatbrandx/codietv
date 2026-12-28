using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class SubtitleWindowProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly TestCaptureLogger _log = new();
    private readonly FakeProcessRunner _runner = new();
    private readonly string _cacheDir;

    public SubtitleWindowProviderTests()
    {
        _cacheDir = _temp.File("cache");
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _temp.Dispose();
    }

    private const string SampleSrt = """
        1
        00:00:00,000 --> 00:00:10,000
        Cue A

        2
        00:00:20,000 --> 00:00:30,000
        Cue B

        3
        00:00:40,000 --> 00:00:50,000
        Cue C
        """;

    private SubtitleWindowProvider Provider(IFfmpegLocator? locator = null, IPathSubstitutor? substitutor = null)
        => new(
            locator ?? new FixedLocator("ffmpeg"),
            _runner,
            _cacheDir,
            pathSubstitutor: substitutor,
            log: _log);

    private string WriteExternal(string name, string content)
    {
        string path = _temp.File(name);
        File.WriteAllText(path, content);
        return path;
    }

    private static MediaSourceRef Source(string path, TimeSpan duration, params SubtitleStreamRef[] streams)
        => new()
        {
            Path = path,
            Duration = duration,
            SubtitleStreams = streams,
        };

    private static SubtitleStreamRef External(string codec, string path, string? language = null)
        => new() { Codec = codec, IsExternal = true, Path = path, Language = language };

    private static SubtitleStreamRef Embedded(string codec, int index, string? language = null)
        => new() { Codec = codec, EmbeddedStreamIndex = index, Language = language };

    private static readonly SubtitleWindowOptions Window30x5 = new()
    {
        LookBehind = TimeSpan.FromSeconds(30),
        LookAhead = TimeSpan.FromSeconds(5),
    };

    [Fact]
    public async Task NoCandidates_ReturnsNoSubtitleFound()
    {
        SubtitleWindow result = await Provider().GetWindowAsync(
            Source("movie.mkv", TimeSpan.FromMinutes(100)), TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.NoSubtitleFound, result.Status);
        Assert.Empty(result.Lines);
    }

    [Fact]
    public async Task ExternalSrt_WindowCoversLookBehindAndLookAhead()
    {
        string path = WriteExternal("movie.srt", SampleSrt);
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subrip", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(25), Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, result.Status);
        Assert.Equal(new[] { "Cue A", "Cue B" }, result.Lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromSeconds(20), result.Lines[1].Start);
        Assert.Empty(_runner.Requests); // external files never touch ffmpeg
    }

    [Fact]
    public async Task WindowBoundaries_AreInclusive()
    {
        string path = WriteExternal("movie.srt", SampleSrt);
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subrip", path));
        var options = new SubtitleWindowOptions { LookBehind = TimeSpan.FromSeconds(10), LookAhead = TimeSpan.Zero };

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(20), options, CancellationToken.None);

        // Cue A ends exactly at position-lookBehind; Cue B starts exactly at position.
        Assert.Equal(new[] { "Cue A", "Cue B" }, result.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task Offset_ShiftsCueTimes()
    {
        string path = WriteExternal("movie.srt", SampleSrt);
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subrip", path));
        var options = new SubtitleWindowOptions
        {
            LookBehind = TimeSpan.FromSeconds(30),
            LookAhead = TimeSpan.FromSeconds(5),
            OffsetSeconds = 2.5,
        };

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(25), options, CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(22.5), result.Lines[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(32.5), result.Lines[1].End);
    }

    [Fact]
    public async Task FarPosition_YieldsOkWithEmptyWindow()
    {
        string path = WriteExternal("movie.srt", SampleSrt);
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subrip", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromMinutes(30), Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, result.Status);
        Assert.Empty(result.Lines); // empty dialog is a filter-side decision (NoDialog), not a capture failure
    }

    [Fact]
    public async Task LanguagePreference_OrdersMatchingCandidateFirst()
    {
        string english = WriteExternal("en.srt", "1\n00:00:00,000 --> 00:00:10,000\nEnglish line");
        string german = WriteExternal("de.srt", "1\n00:00:00,000 --> 00:00:10,000\nGerman line");
        var source = Source(
            "movie.mkv", TimeSpan.FromMinutes(100),
            External("subrip", english, "eng"),
            External("subrip", german, "ger"));
        var options = new SubtitleWindowOptions
        {
            LookBehind = TimeSpan.FromSeconds(30),
            LookAhead = TimeSpan.FromSeconds(5),
            LanguagePreference = "ger",
        };

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(5), options, CancellationToken.None);

        Assert.Equal("German line", result.Lines.Single().Text);
    }

    [Fact]
    public async Task ExternalPreferredOverEmbedded()
    {
        string path = WriteExternal("movie.srt", "1\n00:00:00,000 --> 00:00:10,000\nExternal wins");
        var source = Source(
            "movie.mkv", TimeSpan.FromMinutes(100),
            Embedded("subrip", 0),
            External("subrip", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(5), Window30x5, CancellationToken.None);

        Assert.Equal("External wins", result.Lines.Single().Text);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task MissingExternalFile_FallsThroughToNoSubtitleFound()
    {
        var source = Source(
            "movie.mkv", TimeSpan.FromMinutes(100),
            External("subrip", _temp.File("gone.srt")));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.NoSubtitleFound, result.Status);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task BitmapCodec_IsLoggedAndSkipped_NeverExtracted()
    {
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), Embedded("hdmv_pgs_subtitle", 0));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.BitmapSkipped, result.Status);
        Assert.Empty(result.Lines);
        Assert.Empty(_runner.Requests); // no OCR, no extraction attempt (Q3)
        Assert.Contains(_log.Warns, w => w.Contains("bitmap", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BitmapExternalFile_IsSkipped()
    {
        string path = WriteExternal("movie.sup", "binary-ish");
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("pgssub", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.BitmapSkipped, result.Status);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task EmbeddedText_IsExtractedOnce_AndCached()
    {
        string media = _temp.File("movie.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        _runner.RespondWithTextFile(SampleSrt);
        var source = Source(media, TimeSpan.FromMinutes(100), Embedded("subrip", 0));
        var provider = Provider();

        SubtitleWindow first = await provider.GetWindowAsync(source, TimeSpan.FromSeconds(25), Window30x5, CancellationToken.None);
        SubtitleWindow second = await provider.GetWindowAsync(source, TimeSpan.FromSeconds(5), Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, first.Status);
        Assert.Equal(SubtitleWindowStatus.Ok, second.Status);
        Assert.Single(_runner.Requests);
        IReadOnlyList<string> args = _runner.Requests[0].Arguments;
        Assert.Contains("0:s:0", args);
        Assert.Contains("srt", args);
        Assert.Single(Directory.GetFiles(_cacheDir, "subs_*.srt"));
        Assert.Equal(new[] { "Cue A", "Cue B" }, first.Lines.Select(l => l.Text));
        Assert.Equal("Cue A", second.Lines.Single().Text);
    }

    [Fact]
    public async Task EmbeddedExtraction_DeclaresSrtMuxer_Explicitly()
    {
        // The temp path is "<cache>.srt.tmp<guid>" — without "-f srt" ffmpeg cannot infer
        // the muxer from the extension and exits 234 ("Unable to choose an output format"),
        // which broke embedded extraction on every tick (frame-only fallback all session).
        string media = _temp.File("muxer.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        _runner.RespondWithTextFile(SampleSrt);
        var source = Source(media, TimeSpan.FromMinutes(100), Embedded("subrip", 0));
        var provider = Provider();

        SubtitleWindow first = await provider.GetWindowAsync(source, TimeSpan.FromSeconds(25), Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, first.Status);
        IReadOnlyList<string> args = _runner.Requests.Single().Arguments;
        Assert.Equal("-f", args[^3]); // "-f", "srt" sit immediately before the temp output path
        Assert.Equal("srt", args[^2]);
        Assert.Contains(".srt.tmp", args[^1], StringComparison.Ordinal); // temp filename itself unchanged (commit reads by path)
    }

    [Fact]
    public async Task ExtractionFailure_ReportsExtractionFailed_LeavesNoTempFiles()
    {
        string media = _temp.File("movie.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        _runner.RespondWith(request =>
        {
            File.WriteAllText(FakeProcessRunner.OutputPath(request), "partial");
            return FakeProcessRunner.Ok(exitCode: 1, stdErr: "conversion failed");
        });
        var source = Source(media, TimeSpan.FromMinutes(100), Embedded("subrip", 0));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, result.Status);
        Assert.Contains(_log.Warns, w => w.Contains("conversion failed", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(_cacheDir, "*.tmp*")); // temp-file hygiene
    }

    [Fact]
    public async Task ExtractionTimeout_ReportsExtractionFailed()
    {
        string media = _temp.File("movie.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        _runner.Respond(FakeProcessRunner.TimedOut());
        var source = Source(media, TimeSpan.FromMinutes(100), Embedded("subrip", 0));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, result.Status);
    }

    [Fact]
    public async Task MalformedFile_ReportsParseFailed()
    {
        string path = WriteExternal("movie.srt", "no cues in here at all");
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subrip", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.ParseFailed, result.Status);
    }

    [Fact]
    public async Task BadRip_TimelineOverrunningContainer_LogsWarning()
    {
        string path = WriteExternal(
            "movie.srt",
            "1\n00:00:00,000 --> 99:59:59,000\nRuns forever");
        var source = Source("movie.mkv", TimeSpan.FromSeconds(100), External("subrip", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, result.Status);
        Assert.Contains(_log.Warns, w => w.Contains("bad subtitle rip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GoodRip_NoWarning()
    {
        string path = WriteExternal("movie.srt", SampleSrt);
        var source = Source("movie.mkv", TimeSpan.FromSeconds(100), External("subrip", path));

        await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.DoesNotContain(_log.Warns, w => w.Contains("bad subtitle rip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PathSubstitutionHook_ResolvesExternalPaths()
    {
        string realPath = WriteExternal("real.srt", "1\n00:00:00,000 --> 00:00:10,000\nSubstituted");
        const string virtualPath = "V:\\media\\movie.srt";
        var substitutor = new DelegateSubstitutor(p => p == virtualPath ? realPath : p);
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subrip", virtualPath));

        SubtitleWindow result = await Provider(substitutor: substitutor)
            .GetWindowAsync(source, TimeSpan.FromSeconds(5), Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, result.Status);
        Assert.Equal("Substituted", result.Lines.Single().Text);
    }

    private sealed class DelegateSubstitutor : IPathSubstitutor
    {
        private readonly Func<string, string> _map;

        public DelegateSubstitutor(Func<string, string> map) => _map = map;

        public string Substitute(string path) => _map(path);
    }

    // --- Review item 14: -map 0:s:N needs the subtitle ORDINAL, Jellyfin MediaStream.Index is GLOBAL ---

    [Fact]
    public void SubtitleOrdinal_RanksGlobalIndexesAmongEmbeddedStreams_ExternalsExcluded()
    {
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100),
            External("subrip", "en.srt"),                 // external: not in the container, never counted
            Embedded("subrip", index: 2),                 // global index (video 0, audio 1 → first sub)
            Embedded("ass", index: 5),
            Embedded("subrip", index: 7));

        Assert.Equal(0, SubtitleWindowProvider.SubtitleOrdinal(source, source.SubtitleStreams[1]));
        Assert.Equal(1, SubtitleWindowProvider.SubtitleOrdinal(source, source.SubtitleStreams[2]));
        Assert.Equal(2, SubtitleWindowProvider.SubtitleOrdinal(source, source.SubtitleStreams[3]));
    }

    [Fact]
    public async Task EmbeddedExtraction_MapsSubtitleOrdinal_NotGlobalIndex()
    {
        // Global indexes 2 and 5 (video/audio before them): a naive 0:s:5 would address a
        // stream that does not exist. Language preference selects the second stream first.
        string media = _temp.File("multi.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        _runner.RespondWithTextFile(SampleSrt);
        var source = new MediaSourceRef
        {
            Path = media,
            Duration = TimeSpan.FromMinutes(100),
            SubtitleStreams = new[]
            {
                Embedded("subrip", index: 2, language: "eng"),
                Embedded("ass", index: 5, language: "ger"),
            },
        };
        var options = new SubtitleWindowOptions
        {
            LookBehind = TimeSpan.FromSeconds(30),
            LookAhead = TimeSpan.FromSeconds(5),
            LanguagePreference = "ger",
        };

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(5), options, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, result.Status);
        IReadOnlyList<string> args = _runner.Requests.Single().Arguments;
        Assert.Contains("0:s:1", args); // rank of global 5 among embedded subtitle streams = 1
        Assert.DoesNotContain("0:s:5", args); // global index must never reach -map verbatim
    }

    // --- Review item 13: .sub is ambiguous — MicroDVD/SubViewer are TEXT, VobSub is bitmap ---

    [Fact]
    public async Task ExternalMicroDvdSub_ParsesAsText_NotClassedBitmap()
    {
        string path = WriteExternal("movie.sub", "{1}{1}25\n{25}{50}Hello there\n{75}{100}Second cue");
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("microdvd", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(5), Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, result.Status);
        Assert.Equal(new[] { "Hello there", "Second cue" }, result.Lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromSeconds(1), result.Lines[0].Start); // 25 frames @ 25 fps
        Assert.Empty(_runner.Requests); // external: parsed directly, no ffmpeg
    }

    [Fact]
    public async Task ExternalSubViewerSub_ParsesAsText_NotClassedBitmap()
    {
        string path = WriteExternal("movie.sub", "0:00:20.00,0:00:30.00\nSub line one\n\n0:00:40.00,0:00:45.00\nSub line two");
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subviewer", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.FromSeconds(25), Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.Ok, result.Status);
        Assert.Equal(new[] { "Sub line one" }, result.Lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromSeconds(20), result.Lines[0].Start);
    }

    [Fact]
    public async Task ExternalBinarySub_VobContent_SkippedAsBitmap_ViaContentSniff()
    {
        // Same extension as the two text formats above — content (dense NULs) decides.
        string path = _temp.File("vobsub.sub");
        File.WriteAllBytes(path, new byte[] { 0x00, 0x00, 0x01, 0xBA, 0x00, 0x00, 0x01, 0xBD, 0x00, 0x44, 0x00, 0x99 });
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("unknown-codec", path));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.BitmapSkipped, result.Status);
        Assert.Empty(_runner.Requests);
        Assert.Contains(_log.Warns, w => w.Contains("bitmap content", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VobSubIdxPath_StillClassedBitmap_ByExtension()
    {
        // .idx (VobSub index) stays unambiguously bitmap — removed only the ambiguous .sub.
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("vobsub", _temp.File("movie.idx")));

        SubtitleWindow result = await Provider().GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.BitmapSkipped, result.Status);
        Assert.Empty(_runner.Requests);
    }

    // --- REVIEW-LAURIE 🟢14: external files are parsed once per change, not per window query ---

    [Fact]
    public async Task ExternalSubtitle_CachedAcrossQueries_InvalidatedOnStatChange()
    {
        int reads = 0;
        string path = WriteExternal("movie.srt", SampleSrt);
        var source = Source("movie.mkv", TimeSpan.FromMinutes(100), External("subrip", path));
        var provider = new SubtitleWindowProvider(
            new FixedLocator("ffmpeg"), _runner, _cacheDir,
            readAllBytes: p =>
            {
                reads++;
                return File.ReadAllBytes(p);
            });

        SubtitleWindow first = await provider.GetWindowAsync(source, TimeSpan.FromSeconds(25), Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.Ok, first.Status);
        Assert.Equal(1, reads);

        SubtitleWindow second = await provider.GetWindowAsync(source, TimeSpan.FromSeconds(25), Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.Ok, second.Status);
        Assert.Equal(1, reads); // same path+mtime+length → zero re-reads (and zero re-parses)
        Assert.Equal(first.Lines.Select(l => l.Text), second.Lines.Select(l => l.Text));

        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(1));
        SubtitleWindow third = await provider.GetWindowAsync(source, TimeSpan.FromSeconds(25), Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.Ok, third.Status);
        Assert.Equal(2, reads); // mtime change invalidates the entry
    }

    // --- Wave A (FIX-CADENCE-SPEC D3): embedded-extraction failure backoff ---
    // Ladder: fail 1 → 30 s rung (loud), fail 2 → 120 s rung (silent), fail 3 → give-up
    // (one line). The clock seam walks it; no real waits.

    private DateTimeOffset _now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private SubtitleWindowProvider BackoffProvider(SemaphoreSlim? gate = null)
        => new(new FixedLocator("ffmpeg"), _runner, _cacheDir, ffmpegGate: gate, log: _log, clock: () => _now);

    private void FailNext(string stderr = "conversion failed")
        => _runner.RespondWith(_ => FakeProcessRunner.Ok(exitCode: 1, stdErr: stderr));

    private static MediaSourceRef EmbeddedMedia(string path)
        => Source(path, TimeSpan.FromMinutes(100), Embedded("subrip", 0));

    /// <summary>Queries the window and pins the extraction-failed status inline.</summary>
    private static async Task AssertExtractionFailsAsync(SubtitleWindowProvider provider, MediaSourceRef source)
    {
        SubtitleWindow result = await provider.GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, result.Status);
    }

    [Fact]
    public async Task ExtractionFailure_SecondCallShortCircuits_GateAndRunnerUntouched()
    {
        // The whole point of D3(b): a backing-off stream must NOT re-run ffmpeg (the 60 s
        // hang used to re-fire every 1 s tick) and must leave the shared gate free for
        // frame grabs. The injected gate's CurrentCount stays 1 — never acquired.
        string media = _temp.File("backoff.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        FailNext();
        var source = EmbeddedMedia(media);
        var gate = new SemaphoreSlim(1, 1);
        var provider = BackoffProvider(gate);

        SubtitleWindow first = await provider.GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, first.Status);
        Assert.Single(_runner.Requests);
        Assert.Contains(_log.Warns, w => w.Contains("conversion failed", StringComparison.Ordinal)); // first failure loud

        // Immediate second query: inside the 30 s rung (clock static) → short-circuit.
        SubtitleWindow second = await provider.GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, second.Status);
        Assert.Single(_runner.Requests);   // runner never invoked
        Assert.Equal(1, gate.CurrentCount); // gate never acquired
    }

    [Fact]
    public async Task ExtractionBackoff_WalksLadderToGiveUp_ExactlyOneGiveUpLine()
    {
        string media = _temp.File("ladder.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        var source = EmbeddedMedia(media);
        var provider = BackoffProvider();
        const string firstStderr = "conversion failed: invalid data found when processing input";

        // Attempt 1 (t0): loud, full stderr.
        FailNext(firstStderr);
        await AssertExtractionFailsAsync(provider, source);
        Assert.Single(_runner.Requests);
        Assert.Contains(_log.Warns, w => w.Contains(firstStderr, StringComparison.Ordinal)); // full stderr, not a summary

        // Inside the 30 s rung: short-circuit, still one request, still one warn.
        await AssertExtractionFailsAsync(provider, source);
        Assert.Single(_runner.Requests);
        Assert.Single(_log.Warns);

        // Past the 30 s rung (attempt 2): silent — state only, no new warn.
        _now += TimeSpan.FromSeconds(31);
        FailNext(firstStderr);
        await AssertExtractionFailsAsync(provider, source);
        Assert.Equal(2, _runner.Requests.Count);
        Assert.Single(_log.Warns);

        // Past the 120 s rung (attempt 3): the ladder exhausts → exactly ONE give-up line.
        _now += TimeSpan.FromSeconds(121);
        FailNext(firstStderr);
        await AssertExtractionFailsAsync(provider, source);
        Assert.Equal(3, _runner.Requests.Count);
        Assert.Equal(2, _log.Warns.Count); // first failure + one give-up
        Assert.Single(_log.Warns, w => w.Contains("gave up after 3 attempts", StringComparison.Ordinal));

        // Given up: further queries never reach the runner or add lines.
        await AssertExtractionFailsAsync(provider, source);
        Assert.Equal(3, _runner.Requests.Count);
        Assert.Equal(2, _log.Warns.Count);
    }

    [Fact]
    public async Task ExtractionTimeout_WarnCarriesStderr_EmptyStderrGetsDistinctMarker()
    {
        string mediaWithStderr = _temp.File("timeout-stderr.mkv");
        File.WriteAllBytes(mediaWithStderr, Array.Empty<byte>());
        _runner.Respond(FakeProcessRunner.TimedOut("partial frames decoded before the kill"));

        SubtitleWindow timedOut = await Provider().GetWindowAsync(
            EmbeddedMedia(mediaWithStderr), TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, timedOut.Status);
        Assert.Contains(_log.Warns, w => w.Contains("partial frames decoded before the kill", StringComparison.Ordinal));
        Assert.DoesNotContain(_log.Warns, w => w.Contains("no stderr before timeout", StringComparison.Ordinal));

        // A silent hang must be diagnosable from the log alone: distinct marker, never an
        // empty string that reads as "no message captured".
        string mediaSilent = _temp.File("timeout-silent.mkv");
        File.WriteAllBytes(mediaSilent, Array.Empty<byte>());
        _runner.Respond(FakeProcessRunner.TimedOut());

        SubtitleWindow silent = await Provider().GetWindowAsync(
            EmbeddedMedia(mediaSilent), TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, silent.Status);
        Assert.Contains(_log.Warns, w => w.Contains("no stderr before timeout", StringComparison.Ordinal));
        Assert.Contains(_log.Warns, w => w.Contains("ffmpeg may have hung silently", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResetBackoff_RearmsAGivenUpStream()
    {
        string media = _temp.File("rearm.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        var source = EmbeddedMedia(media);
        var provider = BackoffProvider();

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            FailNext();
            await provider.GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);
            _now += TimeSpan.FromSeconds(121); // clear whichever rung applies
        }

        Assert.Equal(3, _runner.Requests.Count); // given up
        Assert.Single(_log.Warns, w => w.Contains("gave up after 3 attempts", StringComparison.Ordinal));

        provider.ResetBackoff(); // the coordinator calls this on every playback start

        FailNext();
        SubtitleWindow rearmed = await provider.GetWindowAsync(source, TimeSpan.Zero, Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, rearmed.Status);
        Assert.Equal(4, _runner.Requests.Count); // attempts again — negative state cleared
        Assert.Equal(3, _log.Warns.Count); // the fresh first failure is loud again (2 before reset + 1)
        Assert.Contains("conversion failed", _log.Warns[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task NewSourcePath_AutoMissesTheBackoff_NewKeyAttemptsNormally()
    {
        // The key is (source.Path, stream index): a next episode / item change is a
        // different path → no entry → extraction attempts, even while the old key is
        // given up.
        string oldMedia = _temp.File("old-episode.mkv");
        File.WriteAllBytes(oldMedia, Array.Empty<byte>());
        string newMedia = _temp.File("new-episode.mkv");
        File.WriteAllBytes(newMedia, Array.Empty<byte>());
        var oldSource = EmbeddedMedia(oldMedia);
        var newSource = EmbeddedMedia(newMedia);
        var provider = BackoffProvider();

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            FailNext();
            await provider.GetWindowAsync(oldSource, TimeSpan.Zero, Window30x5, CancellationToken.None);
            _now += TimeSpan.FromSeconds(121);
        }

        Assert.Equal(3, _runner.Requests.Count); // old key given up

        FailNext();
        SubtitleWindow next = await provider.GetWindowAsync(newSource, TimeSpan.Zero, Window30x5, CancellationToken.None);

        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, next.Status);
        Assert.Equal(4, _runner.Requests.Count); // NEW key attempted — the give-up never leaks across paths

        // …and the old key is still given up.
        SubtitleWindow oldAgain = await provider.GetWindowAsync(oldSource, TimeSpan.Zero, Window30x5, CancellationToken.None);
        Assert.Equal(SubtitleWindowStatus.ExtractionFailed, oldAgain.Status);
        Assert.Equal(4, _runner.Requests.Count);
    }
}
