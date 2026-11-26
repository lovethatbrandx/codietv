using System.Diagnostics;
using System.Globalization;

namespace Codie.Companion.Capture;

/// <summary>
/// ffmpeg-backed frame extractor. Runs the quality ladder (quality 80 → 65 → 50 → 35,
/// downscaling toward <see cref="FrameOptions.FrameMaxWidth"/> between attempts) until the
/// frame fits the 1 MiB upload cap. Only a size overflow advances the ladder; timeouts,
/// non-zero exits and missing output throw immediately (one-shot grab, Q11). The ladder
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
            for (int rung = 0; rung < LadderRungs; rung++)
            {
                int quality = Math.Max(MinQuality, options.JpegQuality - (QualityStep * rung));
                int? scaleWidth = null;
                if (rung > 0)
                {
                    int target = ComputeScaleWidth(nativeWidth, options.FrameMaxWidth, rung);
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

                if (jpeg.LongLength <= options.MaxBytes)
                {
                    if (!JpegDimensions.TryRead(jpeg, out int width, out int height))
                    {
                        throw new CaptureException(CaptureErrorKind.ProcessFailed, "cannot read JPEG dimensions");
                    }

                    return new FrameGrab { Jpeg = jpeg, Width = width, Height = height, Position = pos };
                }

                if (rung == 0 && JpegDimensions.TryRead(jpeg, out int native, out _))
                {
                    nativeWidth = native;
                }
            }

            throw new CaptureException(CaptureErrorKind.Oversized, $"frame still exceeds {options.MaxBytes} bytes after the full quality ladder");
        }
        finally
        {
            _grabGate.Release();
            TryDelete(outputPath);
        }
    }

    /// <summary>Width for rung <paramref name="rung"/> (1..3): interpolates down to FrameMaxWidth, never upscales.</summary>
    internal static int ComputeScaleWidth(int nativeWidth, int frameMaxWidth, int rung)
    {
        if (nativeWidth <= 0)
        {
            return Math.Max(1, frameMaxWidth);
        }

        if (nativeWidth <= frameMaxWidth)
        {
            return nativeWidth;
        }

        int width = nativeWidth - (int)(((long)nativeWidth - frameMaxWidth) * rung / (LadderRungs - 1));
        return Math.Max(1, width);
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
