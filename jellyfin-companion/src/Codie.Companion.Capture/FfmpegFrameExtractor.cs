using System.Diagnostics;
using System.Globalization;

namespace Codie.Companion.Capture;

/// <summary>
/// ffmpeg-backed frame extractor. Runs the quality ladder (quality 80 → 65 → 50 → 35,
/// downscaling toward <see cref="FrameOptions.FrameMaxWidth"/> between attempts) until the
/// frame fits BOTH upload conditions: the 1 MiB byte cap and the device's
/// <see cref="FrameOptions.DeviceImageMaxSide"/> longer-side cap. Only a failed fit
/// (byte overflow or the dimension cap) advances the ladder; timeouts, non-zero exits and
/// missing output throw immediately (one-shot grab, Q11). The ladder
/// shares ONE per-grab time budget (<see cref="FrameOptions.TimeoutSeconds"/>): each rung's
/// timeout is the budget's remainder, so a slow source can never hold the shared ffmpeg
/// gate for ~4× the configured "give up after".
/// </summary>
public sealed class FfmpegFrameExtractor : IFrameExtractor
{
    private const int LadderRungs = 4;
    private const int QualityStep = 15;
    private const int MinQuality = 35;

    private readonly IFfmpegLocator _locator;
    private readonly IProcessRunner _runner;
    private readonly SemaphoreSlim _grabGate;

    /// <param name="ffmpegGate">
    /// Shared with <see cref="Subtitles.SubtitleWindowProvider"/> so at most one ffmpeg runs at
    /// a time (§1.2): pass the SAME SemaphoreSlim instance to both constructors — a 60 s
    /// subtitle extraction must not overlap a 15 s frame grab. When omitted, this extractor
    /// falls back to its own private gate (self-serialized only — cross-component exclusion off).
    /// </param>
    public FfmpegFrameExtractor(IFfmpegLocator locator, IProcessRunner runner, SemaphoreSlim? ffmpegGate = null)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _grabGate = ffmpegGate ?? new SemaphoreSlim(1, 1);
    }

    public async Task<FrameGrab> ExtractAsync(MediaSourceRef source, TimeSpan position, FrameOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(source.Path))
        {
            throw new CaptureException(CaptureErrorKind.FileNotFound, $"media file not found: {source.Path}");
        }

        string? ffmpeg = _locator.Resolve();
        if (ffmpeg is null)
        {
            throw new CaptureException(CaptureErrorKind.FFmpegMissing, "no ffmpeg binary found (override, Jellyfin config, well-known paths, PATH)");
        }

        TimeSpan pos = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        string outputPath = Path.Combine(Path.GetTempPath(), $"codie-frame-{Guid.NewGuid():N}.jpg");
        TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));

        CaptureException Timeout()
            => new(CaptureErrorKind.Timeout, $"ffmpeg timed out after {options.TimeoutSeconds}s at {FormatSeconds(pos)}");

        await _grabGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // One per-grab time budget shared by every rung (budget starts when the grab
            // actually starts — queue time behind the shared gate does not consume it).
            long deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
            int nativeWidth = 0;
            int nativeHeight = 0;
            for (int rung = 0; rung < LadderRungs; rung++)
            {
                int quality = Math.Max(MinQuality, options.JpegQuality - (QualityStep * rung));
                int? scaleWidth = null;
                if (rung > 0)
                {
                    int target = ComputeScaleWidth(nativeWidth, nativeHeight, options.FrameMaxWidth, rung);
                    if (nativeWidth <= 0 || target < nativeWidth)
                    {
                        scaleWidth = target;
                    }
                }

                TimeSpan remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
                if (remaining <= TimeSpan.Zero)
                {
                    throw Timeout();
                }

                var request = new ProcessRequest
                {
                    FileName = ffmpeg,
                    Arguments = BuildArguments(source.Path, pos, quality, scaleWidth, outputPath),
                    Timeout = remaining,
                };

                ProcessResult result = await _runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
                if (result.TimedOut)
                {
                    throw Timeout();
                }

                if (result.ExitCode != 0)
                {
                    throw new CaptureException(CaptureErrorKind.ProcessFailed, $"ffmpeg exited with {result.ExitCode}: {Truncate(result.StandardError)}");
                }

                if (!File.Exists(outputPath))
                {
                    throw new CaptureException(CaptureErrorKind.ProcessFailed, "ffmpeg produced no output frame");
                }

                byte[] jpeg;
                try
                {
                    jpeg = await File.ReadAllBytesAsync(outputPath, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // AV lock / disk-full mid-copy / ACL must surface in the taxonomy, not as raw IO.
                    throw new CaptureException(CaptureErrorKind.ProcessFailed, $"cannot read ffmpeg output frame: {ex.Message}", ex);
                }

                if (!JpegDimensions.IsJpeg(jpeg))
                {
                    throw new CaptureException(CaptureErrorKind.ProcessFailed, "ffmpeg output is not a JPEG");
                }

                bool dimensionsRead = JpegDimensions.TryRead(jpeg, out int width, out int height);
                bool fitsBytes = jpeg.LongLength <= options.MaxBytes;
                if (fitsBytes && !dimensionsRead)
                {
                    throw new CaptureException(CaptureErrorKind.ProcessFailed, "cannot read JPEG dimensions");
                }

                // The device's upload contract has TWO hard conditions: the byte cap and the
                // longer-side cap (DeviceImageMaxSide). Checking bytes alone let a 1920 px
                // frame through rung 0 — usually far under 1 MiB — and the context-feed PUT
                // then died on INVALID_INPUT for the whole session.
                if (fitsBytes && Math.Max(width, height) <= FrameOptions.DeviceImageMaxSide)
                {
                    return new FrameGrab { Jpeg = jpeg, Width = width, Height = height, Position = pos };
                }

                // Failed fit (byte overflow OR the dimension cap): record the native size on
                // ANY rung-0 failure so rung >= 1 scales down instead of repeating the frame.
                if (rung == 0 && dimensionsRead)
                {
                    nativeWidth = width;
                    nativeHeight = height;
                }
            }

            throw new CaptureException(CaptureErrorKind.Oversized, $"frame still exceeds {options.MaxBytes} bytes or {FrameOptions.DeviceImageMaxSide}px after the full quality ladder");
        }
        finally
        {
            _grabGate.Release();
            TryDelete(outputPath);
        }
    }

    /// <summary>
    /// Width for rung <paramref name="rung"/> (1..3): interpolates down to FrameMaxWidth,
    /// never upscales. Every returned target is then clamped so it satisfies BOTH device-cap
    /// axes: width &lt;= <see cref="FrameOptions.DeviceImageMaxSide"/> AND the implied height
    /// (target × nativeHeight / nativeWidth) &lt;= the cap. The implied-height bound is what
    /// stops ultra-tall portrait WIDER than FrameMaxWidth (1080×2400 → any rung width ≥ 640
    /// implies height ≥ 1422) from failing every rung into Oversized, and it subsumes the
    /// earlier narrow-source cap override (500×1920 → 333: same formula). The device cap
    /// wins over the FrameMaxWidth floor — scaling below the floor is allowed when required
    /// — and the clamp only ever reduces, so the never-upscale rule holds.
    /// </summary>
    internal static int ComputeScaleWidth(int nativeWidth, int nativeHeight, int frameMaxWidth, int rung)
    {
        if (nativeWidth <= 0)
        {
            // Dimensions unknown (unreadable output): the aspect bound is uncomputable, but
            // the width axis still holds.
            return Math.Min(Math.Max(1, frameMaxWidth), FrameOptions.DeviceImageMaxSide);
        }

        int target;
        if (nativeWidth <= frameMaxWidth)
        {
            target = nativeWidth; // never upscale: already at/below the floor
        }
        else
        {
            target = nativeWidth - (int)(((long)nativeWidth - frameMaxWidth) * rung / (LadderRungs - 1));
        }

        target = Math.Min(target, FrameOptions.DeviceImageMaxSide);
        if (nativeHeight > 0)
        {
            int impliedHeightCap = (int)(((long)FrameOptions.DeviceImageMaxSide * nativeWidth) / nativeHeight);
            target = Math.Min(target, impliedHeightCap);
        }

        return Math.Max(1, target);
    }

    internal static IReadOnlyList<string> BuildArguments(string mediaPath, TimeSpan position, int quality, int? scaleWidth, string outputPath)
    {
        var arguments = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-nostdin",
            "-ss", FormatSeconds(position),
            "-i", mediaPath,
            "-frames:v", "1",
            "-q:v", QualityToQScale(quality).ToString(CultureInfo.InvariantCulture),
        };

        if (scaleWidth is int width)
        {
            arguments.Add("-vf");
            arguments.Add(string.Create(CultureInfo.InvariantCulture, $"scale={width}:-2"));
        }

        arguments.Add("-f");
        arguments.Add("image2");
        arguments.Add("-y");
        arguments.Add(outputPath);
        return arguments;
    }

    /// <summary>
    /// Maps the config's 0–100 quality scale onto ffmpeg's mjpeg qscale (2–31, lower = better);
    /// raw 0–100 values would be clipped to 31 (worst) by the encoder.
    /// </summary>
    internal static int QualityToQScale(int quality)
    {
        int scaled = (int)Math.Round(31 - (29.0 * quality / 100.0), MidpointRounding.AwayFromZero);
        return Math.Clamp(scaled, 2, 31);
    }

    private static string FormatSeconds(TimeSpan position)
        => position.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Truncate(string text)
    {
        const int max = 400;
        string trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max] + "…";
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Temp hygiene is best-effort; the OS reaps abandoned temp files.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
