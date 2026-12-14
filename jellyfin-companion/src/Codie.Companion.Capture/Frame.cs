namespace Codie.Companion.Capture;

/// <summary>One extracted frame: JPEG bytes, decoded dimensions, and the position it was grabbed at.</summary>
public sealed record FrameGrab
{
    public required byte[] Jpeg { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>
    /// The SEEK TARGET requested of ffmpeg (input-seek <c>-ss</c>, clamped ≥ 0) — not a measured
    /// frame timestamp: input seek decodes from the nearest preceding keyframe forward, and this
    /// path never parses the delivered frame's real pts, so the honest guarantee is "requested
    /// position" (STRUCTURE.md §3.2 says "actual position" — that claim is not implementable
    /// without ffmpeg reporting the output frame pts; reported as a contract deviation).
    /// </summary>
    public required TimeSpan Position { get; init; }
}

/// <summary>
/// Per-grab settings. <see cref="JpegQuality"/> and <see cref="FrameMaxWidth"/> are the
/// quality ladder's starting point (STRUCTURE.md §5): quality 80 → 65 → 50 → 35, downscaling
/// toward <see cref="FrameMaxWidth"/> between attempts, until the frame fits BOTH
/// <see cref="MaxBytes"/> (the device's 1 MiB cap; the 413 guard itself is client-side) and
/// <see cref="DeviceImageMaxSide"/> (the device's longer-side cap).
/// </summary>
public sealed record FrameOptions
{
    /// <summary>
    /// Hard device contract limit on the JPEG's longer side: the CODE27 context-feed PUT
    /// rejects anything larger with
    /// <c>[INVALID_INPUT] The image must be at most 1280 pixels on its longer side.</c>
    /// A frame that fits <see cref="MaxBytes"/> but not this cap is never a valid upload —
    /// both conditions must hold for a returned frame.
    /// </summary>
    public const int DeviceImageMaxSide = 1280;

    /// <summary>JPEG quality on the 0–100 scale; the ladder steps down by 15 per attempt.</summary>
    public int JpegQuality { get; init; } = 80;

    /// <summary>Target width the downscale ladder works toward (never upscales below source width).</summary>
    public int FrameMaxWidth { get; init; } = 640;

    /// <summary>Per-GRAB time budget in seconds — shared across every ladder rung, not
    /// applied per attempt (a slow source gives up once, not once per rung).</summary>
    public int TimeoutSeconds { get; init; } = 15;

    /// <summary>Hard size cap in bytes (device rejects larger files with 413 IMAGE_TOO_LARGE).</summary>
    public long MaxBytes { get; init; } = 1 << 20;

    public static FrameOptions Default { get; } = new();
}
