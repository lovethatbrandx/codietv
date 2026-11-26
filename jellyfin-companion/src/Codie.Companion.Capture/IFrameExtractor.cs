namespace Codie.Companion.Capture;

/// <summary>
/// Extracts a single JPEG frame at a playback position via ffmpeg input seek
/// (<c>-ss</c> before <c>-i</c>, never screen capture — F1). Concurrent grabs are
/// serialized (cap 1). A grab is one-shot: failures throw typed errors and are never
/// retried within the same tick (Q11).
/// </summary>
public interface IFrameExtractor
{
    Task<FrameGrab> ExtractAsync(MediaSourceRef source, TimeSpan position, FrameOptions options, CancellationToken cancellationToken);
}
