using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class FrameExtractorTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _mediaPath;

    public FrameExtractorTests()
    {
        _mediaPath = _temp.File("movie.mkv");
        File.WriteAllBytes(_mediaPath, Array.Empty<byte>());
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _temp.Dispose();
    }

    private static MediaSourceRef Source(string path) => new() { Path = path };

    private static FfmpegFrameExtractor Extractor(IFfmpegLocator locator, IProcessRunner runner)
        => new(locator, runner);

    [Fact]
    public async Task Args_UseInputSeek_BeforeInput_AndSingleFrame()
    {
        // 1280×720 = exactly at the device cap: rung 0 must accept it (see the dimension-cap
        // tests below for what happens one pixel wider).
        var runner = new FakeProcessRunner().RespondWithJpegFile(400_000, width: 1280, height: 720);
        var extractor = Extractor(new FixedLocator("/usr/bin/ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.FromSeconds(123.456), FrameOptions.Default, CancellationToken.None);

        IReadOnlyList<string> args = runner.Requests.Single().Arguments;
        int ss = args.ToList().IndexOf("-ss");
        int input = args.ToList().IndexOf("-i");
        Assert.True(ss >= 0 && input > ss, "-ss must come before -i (input seek, F1)");
        Assert.Equal("123.456", args[ss + 1]);
        int frames = args.ToList().IndexOf("-frames:v");
        Assert.True(frames >= 0);
        Assert.Equal("1", args[frames + 1]);
        Assert.Equal(FakeProcessRunner.OutputPath(runner.Requests.Single()), args[^1]);
        Assert.Equal(1280, grab.Width);
        Assert.Equal(720, grab.Height);
        Assert.Equal(TimeSpan.FromSeconds(123.456), grab.Position);
        Assert.DoesNotContain("-vf", args);
    }

    [Fact]
    public async Task Args_FirstRung_UsesConfigQualityMappedToQScale()
    {
        var runner = new FakeProcessRunner().RespondWithJpegFile(400_000, width: 1280, height: 720);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        IReadOnlyList<string> args = runner.Requests.Single().Arguments;
        int q = args.ToList().IndexOf("-q:v");
        Assert.Equal("8", args[q + 1]); // quality 80 → mjpeg qscale 8
    }

    [Fact]
    public async Task Ladder_AdvancesOnlyOnOversize_QualityDown_ScaleTowardMaxWidth()
    {
        var runner = new FakeProcessRunner()
            .RespondWithJpegFile(2 * 1024 * 1024, width: 1920, height: 1080)
            .RespondWithJpegFile(900_000, width: 1280, height: 720); // rung 1: width target 1494 clamped to the 1280 cap → fits both axes
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        Assert.Equal(2, runner.Requests.Count);
        int q1 = runner.Requests[1].Arguments.ToList().IndexOf("-q:v");
        Assert.Equal("12", runner.Requests[1].Arguments[q1 + 1]); // 65 → qscale 12
        Assert.Contains("-vf", runner.Requests[1].Arguments);
        Assert.Contains("scale=1280:-2", runner.Requests[1].Arguments); // 1920 → cap-clamped on rung 1 (converges one pass earlier)
        Assert.Equal(900_000, grab.Jpeg.LongLength);
        Assert.True(Math.Max(grab.Width, grab.Height) <= FrameOptions.DeviceImageMaxSide);
    }

    [Fact]
    public async Task DimensionCap_WithinByteCap_AdvancesLadder_ScaledFrameWithin1280()
    {
        // A 1920 px frame well under the 1 MiB cap: bytes alone say "fit", but the device
        // rejects it (INVALID_INPUT: at most 1280 pixels on the longer side) — rung 0 must
        // NOT return it. The ladder scales until the OUTPUT satisfies both conditions.
        var runner = new FakeProcessRunner()
            .RespondWithJpegFile(400_000, width: 1920, height: 1080)
            .RespondWithJpegFile(360_000, width: 1280, height: 720); // rung 1 scale=1280 (1494 clamped by the device cap) → fits
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        Assert.Equal(2, runner.Requests.Count);
        Assert.Contains("scale=1280:-2", runner.Requests[1].Arguments);
        Assert.True(Math.Max(grab.Width, grab.Height) <= FrameOptions.DeviceImageMaxSide);
        Assert.Equal(1280, grab.Width);
        Assert.Equal(720, grab.Height);
    }

    [Fact]
    public async Task FrameWithinByteAndDimensionCaps_ReturnsFromRung0_Unchanged()
    {
        // Exactly at the cap: 1280 px on the longer side is valid — behavior identical to
        // the pre-cap code path (one attempt, no -vf, dimensions untouched).
        var runner = new FakeProcessRunner().RespondWithJpegFile(400_000, width: 1280, height: 720);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        Assert.Single(runner.Requests);
        Assert.DoesNotContain("-vf", runner.Requests[0].Arguments);
        Assert.Equal(1280, grab.Width);
        Assert.Equal(720, grab.Height);
    }

    [Theory]
    [InlineData(1280, 1)] // exactly at the cap: rung 0 accepts — the fit check is <=, not <
    [InlineData(1281, 2)] // one pixel wider: rung 0 rejects and the ladder advances
    public async Task DimensionCap_FitBoundary_OnePixelWider_AdvancesLadder(int width, int expectedRequests)
    {
        var runner = new FakeProcessRunner()
            .RespondWithJpegFile(400_000, width: width, height: 720)
            .RespondWithJpegFile(400_000, width: 1280, height: 720); // rung 1 lands inside both caps
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        Assert.Equal(expectedRequests, runner.Requests.Count);
        Assert.Equal(1280, grab.Width);
        Assert.Equal(720, grab.Height);
    }

    [Fact]
    public async Task ExtremePortrait_NarrowerThanMaxWidth_ScalesLongerSideOntoDeviceCap()
    {
        // 500×1920: already at/below FrameMaxWidth (640) so interpolation would return the
        // native width unchanged and the ladder would spin. The cap wins over the floor:
        // scale so the longer side lands on 1280 → width 500·1280/1920 = 333.
        var runner = new FakeProcessRunner()
            .RespondWithJpegFile(400_000, width: 500, height: 1920)
            .RespondWithJpegFile(300_000, width: 333, height: 1278);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        Assert.Equal(2, runner.Requests.Count);
        Assert.Contains("scale=333:-2", runner.Requests[1].Arguments);
        Assert.Equal(333, grab.Width);
        Assert.True(Math.Max(grab.Width, grab.Height) <= FrameOptions.DeviceImageMaxSide);
    }

    [Fact]
    public async Task UltraTallPortrait_WiderThanMaxWidth_ConvergesOntoDeviceCap_NotOversized()
    {
        // 1080×2400: WIDER than FrameMaxWidth (640), so the interpolation branch runs — and
        // every interpolated width ≥ 640 implies height ≥ 1422 without the implied-height
        // clamp, which used to fail every rung into Oversized (permanently blind on the
        // file). The unified clamp lands rung 1 on width floor(1280·1080/2400) = 576 →
        // 576×1280 satisfies both cap axes.
        var runner = new FakeProcessRunner()
            .RespondWithJpegFile(400_000, width: 1080, height: 2400)
            .RespondWithJpegFile(350_000, width: 576, height: 1280);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        Assert.Equal(2, runner.Requests.Count);
        Assert.Contains("scale=576:-2", runner.Requests[1].Arguments);
        Assert.True(Math.Max(grab.Width, grab.Height) <= FrameOptions.DeviceImageMaxSide);
        Assert.Equal(576, grab.Width);
        Assert.Equal(1280, grab.Height);
    }

    [Fact]
    public async Task DimensionNeverFits_FullLadder_ThrowsOversized_FailClosed()
    {
        // Bytes always fit, the output is always 1920 wide (the fake ignores -vf): the
        // ladder exhausts into the existing Oversized failure — an over-cap frame is never
        // returned (frame-only reacting, fail closed).
        var runner = new FakeProcessRunner()
            .RespondWithJpegFile(400_000)
            .RespondWithJpegFile(400_000)
            .RespondWithJpegFile(400_000)
            .RespondWithJpegFile(400_000);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.Oversized, error.Kind);
        Assert.Equal(4, runner.Requests.Count);
        Assert.Contains("1280px", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ladder_Exhausted_ThrowsOversized_AfterFourAttempts()
    {
        var runner = new FakeProcessRunner()
            .RespondWithJpegFile(2 * 1024 * 1024)
            .RespondWithJpegFile(2 * 1024 * 1024)
            .RespondWithJpegFile(2 * 1024 * 1024)
            .RespondWithJpegFile(2 * 1024 * 1024);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.Oversized, error.Kind);
        Assert.Equal(4, runner.Requests.Count);
        string[] lastArgs = runner.Requests[^1].Arguments.ToArray();
        Assert.Contains("scale=640:-2", lastArgs); // rung 3 lands exactly on FrameMaxWidth
        int q = Array.IndexOf(lastArgs, "-q:v");
        Assert.Equal("21", lastArgs[q + 1]); // quality 35 → qscale 21
    }

    [Fact]
    public async Task FileNotFound_ThrowsWithoutRunningFfmpeg()
    {
        var runner = new FakeProcessRunner();
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_temp.File("missing.mkv")), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.FileNotFound, error.Kind);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task FFmpegMissing_ThrowsWithoutRunning()
    {
        var runner = new FakeProcessRunner();
        var extractor = Extractor(new FixedLocator(null), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.FFmpegMissing, error.Kind);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Timeout_IsOneShot_NoLadderAfterTimeout()
    {
        var runner = new FakeProcessRunner().Respond(FakeProcessRunner.TimedOut());
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.Timeout, error.Kind);
        Assert.Single(runner.Requests); // one-shot: a failed grab is never retried in the same tick (Q11)
    }

    [Fact]
    public async Task ProcessFailure_IsOneShot_KeepsStdErr()
    {
        var runner = new FakeProcessRunner().Respond(FakeProcessRunner.Ok(exitCode: 1, stdErr: "no such stream"));
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.ProcessFailed, error.Kind);
        Assert.Contains("no such stream", error.Message, StringComparison.Ordinal);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task NonJpegOutput_ThrowsProcessFailed()
    {
        var runner = new FakeProcessRunner().RespondWithRawFile("definitely not a jpeg"u8.ToArray());
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.ProcessFailed, error.Kind);
        Assert.Contains("not a JPEG", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnreadableDimensions_ThrowsProcessFailed()
    {
        byte[] headerOnly = { 0xFF, 0xD8, 0xFF, 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77 };
        var runner = new FakeProcessRunner().RespondWithRawFile(headerOnly);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.ProcessFailed, error.Kind);
        Assert.Contains("dimensions", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NegativePosition_ClampsToZero()
    {
        var runner = new FakeProcessRunner().RespondWithJpegFile(400_000, width: 1280, height: 720);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.FromSeconds(-5), FrameOptions.Default, CancellationToken.None);

        IReadOnlyList<string> args = runner.Requests.Single().Arguments;
        int ss = args.ToList().IndexOf("-ss");
        Assert.Equal("0", args[ss + 1]);
    }

    [Fact]
    public async Task ConcurrentGrabs_AreSerialized()
    {
        var runner = new FakeProcessRunner()
            .RespondDelayed(400_000, TimeSpan.FromMilliseconds(60), width: 1280, height: 720)
            .RespondDelayed(400_000, TimeSpan.FromMilliseconds(60), width: 1280, height: 720);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        await Task.WhenAll(
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None),
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.FromSeconds(1), FrameOptions.Default, CancellationToken.None));

        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(1, runner.MaxConcurrent); // cap 1 (§1.2)
    }

    [Fact]
    public async Task TempOutput_IsCleanedUp_OnSuccessAndFailure()
    {
        var runner = new FakeProcessRunner().RespondWithJpegFile(400_000, width: 1280, height: 720);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);
        Assert.False(File.Exists(FakeProcessRunner.OutputPath(runner.Requests[0])));

        var failing = new FakeProcessRunner().Respond(FakeProcessRunner.Ok(exitCode: 1, stdErr: "boom"));
        var failingExtractor = Extractor(new FixedLocator("ffmpeg"), failing);
        await Assert.ThrowsAsync<CaptureException>(() =>
            failingExtractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));
        Assert.False(File.Exists(FakeProcessRunner.OutputPath(failing.Requests[0])));
    }

    [Theory]
    [InlineData(80, "8")]
    [InlineData(65, "12")]
    [InlineData(50, "17")]
    [InlineData(35, "21")]
    [InlineData(100, "2")]
    [InlineData(0, "31")]
    public void QualityToQScale_MapsConfigScaleToMjpegRange(int quality, string expected)
    {
        Assert.Equal(expected, FfmpegFrameExtractor.QualityToQScale(quality).ToString());
    }

    [Theory]
    [InlineData(1920, 1080, 640, 1, 1280)] // rung-1 width 1494 clamped by the cap: fits one pass earlier
    [InlineData(1920, 1080, 640, 3, 640)]
    [InlineData(640, 360, 640, 2, 640)]
    [InlineData(500, 281, 640, 1, 500)]
    [InlineData(0, 0, 640, 1, 640)]
    [InlineData(500, 1920, 640, 1, 333)] // extreme portrait: longer side lands on the 1280 cap (below FrameMaxWidth allowed)
    [InlineData(1080, 2400, 640, 1, 576)] // ultra-tall portrait WIDER than FrameMaxWidth: implied-height clamp (the asymmetry fix)
    [InlineData(1500, 900, 2000, 1, 1280)] // FrameMaxWidth above the cap: the hard device cap wins over the floor
    public void ComputeScaleWidth_NeverUpscales_LandsOnMaxWidth_ObeysDeviceCap(int native, int nativeH, int max, int rung, int expected)
    {
        Assert.Equal(expected, FfmpegFrameExtractor.ComputeScaleWidth(native, nativeH, max, rung));
    }

    [Fact]
    public async Task SharedGate_CrossComponent_FrameGrabAndSubtitleExtractionNeverOverlap()
    {
        // Review item 2: the "at most one ffmpeg" contract must be reachable across components —
        // one injected SemaphoreSlim + one shared runner: MaxConcurrent stays 1.
        var runner = new FakeProcessRunner();
        runner.RespondWithAsync(DelayedResponder());
        runner.RespondWithAsync(DelayedResponder());
        var sharedGate = new SemaphoreSlim(1, 1);
        var extractor = new FfmpegFrameExtractor(new FixedLocator("ffmpeg"), runner, sharedGate);
        var provider = new SubtitleWindowProvider(
            new FixedLocator("ffmpeg"), runner, _temp.File("cache"), ffmpegGate: sharedGate);

        string media = _temp.File("shared.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        var subtitleSource = new MediaSourceRef
        {
            Path = media,
            SubtitleStreams = new[] { new SubtitleStreamRef { Codec = "subrip", EmbeddedStreamIndex = 0 } },
        };

        await Task.WhenAll(
            extractor.ExtractAsync(Source(media), TimeSpan.FromSeconds(5), FrameOptions.Default, CancellationToken.None),
            provider.GetWindowAsync(subtitleSource, TimeSpan.FromSeconds(5), SubtitleWindowOpts(), CancellationToken.None));

        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(1, runner.MaxConcurrent); // serialized: a 60 s extraction never overlaps a grab
    }

    [Fact]
    public async Task WithoutSharedGate_TheSameWork_Overlaps_DocumentsWhyTheSeamExists()
    {
        // Negative control: private gates (the pre-fix state the doc comment lied about)
        // let both components be inside ffmpeg at once.
        var runner = new FakeProcessRunner();
        runner.RespondWithAsync(DelayedResponder());
        runner.RespondWithAsync(DelayedResponder());
        var extractor = new FfmpegFrameExtractor(new FixedLocator("ffmpeg"), runner);
        var provider = new SubtitleWindowProvider(
            new FixedLocator("ffmpeg"), runner, _temp.File("cache2"));

        string media = _temp.File("unshared.mkv");
        File.WriteAllBytes(media, Array.Empty<byte>());
        var subtitleSource = new MediaSourceRef
        {
            Path = media,
            SubtitleStreams = new[] { new SubtitleStreamRef { Codec = "subrip", EmbeddedStreamIndex = 0 } },
        };

        await Task.WhenAll(
            extractor.ExtractAsync(Source(media), TimeSpan.FromSeconds(5), FrameOptions.Default, CancellationToken.None),
            provider.GetWindowAsync(subtitleSource, TimeSpan.FromSeconds(5), SubtitleWindowOpts(), CancellationToken.None));

        Assert.Equal(2, runner.MaxConcurrent); // two private gates = two ffmpeg at once (the bug)
    }

    [Fact]
    public async Task OutputReadFailure_WrapsIOException_InCaptureExceptionTaxonomy()
    {
        // A raw IOException from ReadAllBytesAsync must not escape the typed taxonomy (item 8):
        // lock the freshly written output so the read hits a sharing violation.
        var heldLocks = new List<FileStream>();
        var runner = new FakeProcessRunner();
        runner.RespondWith(request =>
        {
            File.WriteAllBytes(FakeProcessRunner.OutputPath(request), FakeJpeg.Create(640, 360, 400_000));
            heldLocks.Add(new FileStream(
                FakeProcessRunner.OutputPath(request), FileMode.Open, FileAccess.Read, FileShare.None));
            return FakeProcessRunner.Ok();
        });
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        try
        {
            var error = await Assert.ThrowsAsync<CaptureException>(() =>
                extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None));

            Assert.Equal(CaptureErrorKind.ProcessFailed, error.Kind);
            Assert.Contains("cannot read ffmpeg output frame", error.Message, StringComparison.Ordinal);
            Assert.IsType<IOException>(error.InnerException);
        }
        finally
        {
            foreach (FileStream stream in heldLocks)
            {
                stream.Dispose();
            }
        }
    }

    [Fact]
    public void RealJpeg_DimensionWalker_SkipsAppDqtMarkers_ReadsSof0()
    {
        // FakeJpeg has SOF0 at offset 2 — only a real encode exercises APP0/DQT/DHT skipping.
        byte[] real = RealJpegFixture.Bytes;

        Assert.True(JpegDimensions.IsJpeg(real));
        Assert.True(JpegDimensions.TryRead(real, out int width, out int height));
        Assert.Equal(RealJpegFixture.Width, width);
        Assert.Equal(RealJpegFixture.Height, height);
    }

    [Fact]
    public async Task Ladder_RealJpegStructure_OversizeAdvances_ConvergesOnRealBytes()
    {
        // Rung 0: a real-layout JPEG padded past the 1 MiB cap; rung 1: the unmodified real
        // JPEG. Proves the size oracle and dimension read work on genuine marker structure.
        // (Encode behavior itself — quality→size — needs live ffmpeg; documented Q-item.)
        byte[] real = RealJpegFixture.Bytes;
        var oversized = new byte[1_100_000];
        real.CopyTo(oversized, 0);
        var runner = new FakeProcessRunner()
            .RespondWithRawFile(oversized)
            .RespondWithRawFile(real);
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, FrameOptions.Default, CancellationToken.None);

        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(RealJpegFixture.Width, grab.Width); // dims parsed from the real SOF0
        Assert.Equal(RealJpegFixture.Height, grab.Height);
        Assert.Equal(real, grab.Jpeg); // converged on the real, in-cap bytes
        Assert.DoesNotContain("-vf", runner.Requests[1].Arguments); // 96 ≤ 640: rung 1 must not rescale (never upscale)
    }

    /// <summary>Slow responder that serves the right payload per component (frame vs subtitle map call).</summary>
    private static Func<ProcessRequest, Task<ProcessResult>> DelayedResponder()
        => async request =>
        {
            await Task.Delay(75).ConfigureAwait(false); // wide overlap window: without a shared gate both rungs interleave
            if (request.Arguments.Contains("-map", StringComparer.Ordinal))
            {
                File.WriteAllText(
                    FakeProcessRunner.OutputPath(request),
                    "1\n00:00:01,000 --> 00:00:04,000\nshared gate cue");
            }
            else
            {
                File.WriteAllBytes(FakeProcessRunner.OutputPath(request), FakeJpeg.Create(640, 360, 400_000));
            }

            return FakeProcessRunner.Ok();
        };

    [Fact]
    public async Task Ladder_SharesOneTimeBudget_PerGrabDeadline()
    {
        // REVIEW-LAURIE 🟢13: each rung used to get the FULL TimeoutSeconds — a slow source
        // held the shared gate ~4× the configured "give up after". One deadline per grab:
        // rung N gets only the budget's remainder.
        var options = FrameOptions.Default with { TimeoutSeconds = 1 };
        var runner = new FakeProcessRunner()
            .RespondWithAsync(async request =>
            {
                await Task.Delay(400).ConfigureAwait(false); // burns a chunk of the 1 s budget
                File.WriteAllBytes(FakeProcessRunner.OutputPath(request), FakeJpeg.Create(1920, 1080, 2 * 1024 * 1024)); // oversize → ladder advances
                return FakeProcessRunner.Ok();
            })
            .RespondWithRawFile(FakeJpeg.Create(640, 360, 400_000)); // fits
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var grab = await extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, options, CancellationToken.None);

        Assert.Equal(2, runner.Requests.Count);
        Assert.True(runner.Requests[0].Timeout <= TimeSpan.FromSeconds(1), $"rung 0 got {runner.Requests[0].Timeout}");
        Assert.True(
            runner.Requests[1].Timeout < runner.Requests[0].Timeout,
            $"rung 1 ({runner.Requests[1].Timeout}) must be smaller than rung 0 ({runner.Requests[0].Timeout})");
        Assert.True(runner.Requests[1].Timeout <= TimeSpan.FromMilliseconds(700), $"rung 1 got {runner.Requests[1].Timeout} of the 1 s budget");
        Assert.Equal(400_000, grab.Jpeg.LongLength); // ladder still advances and converges
    }

    [Fact]
    public async Task BudgetExhaustedBetweenRungs_ThrowsTimeout_WithoutAnotherAttempt()
    {
        var options = FrameOptions.Default with { TimeoutSeconds = 1 };
        var runner = new FakeProcessRunner()
            .RespondWithAsync(async request =>
            {
                await Task.Delay(1_200).ConfigureAwait(false); // slower than the whole grab budget
                File.WriteAllBytes(FakeProcessRunner.OutputPath(request), FakeJpeg.Create(1920, 1080, 2 * 1024 * 1024));
                return FakeProcessRunner.Ok();
            });
        var extractor = Extractor(new FixedLocator("ffmpeg"), runner);

        var error = await Assert.ThrowsAsync<CaptureException>(() =>
            extractor.ExtractAsync(Source(_mediaPath), TimeSpan.Zero, options, CancellationToken.None));

        Assert.Equal(CaptureErrorKind.Timeout, error.Kind);
        Assert.Contains("timed out after 1s", error.Message, StringComparison.Ordinal);
        Assert.Single(runner.Requests); // deadline stops the ladder — pre-fix this issued rung 2
    }

    private static SubtitleWindowOptions SubtitleWindowOpts() => new()
    {
        LookBehind = TimeSpan.FromSeconds(10),
        LookAhead = TimeSpan.FromSeconds(5),
    };
}
