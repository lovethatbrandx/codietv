namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// Returns the subtitle dialog window around a playback position from what Jellyfin already
/// has: external files (path-substituted) and embedded text streams (extracted once to SRT,
/// cached). Bitmap codecs are detected, logged and skipped — never OCR'd (Q3).
/// </summary>
public interface ISubtitleWindowProvider
{
    Task<SubtitleWindow> GetWindowAsync(MediaSourceRef source, TimeSpan position, SubtitleWindowOptions options, CancellationToken cancellationToken);
}
