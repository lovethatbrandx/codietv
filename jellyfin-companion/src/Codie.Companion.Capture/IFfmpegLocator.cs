namespace Codie.Companion.Capture;

/// <summary>
/// Resolves the ffmpeg binary in priority order (STRUCTURE.md §3.2 / §4.6):
/// explicit override → injected Jellyfin encoding-config value → well-known jellyfin-ffmpeg
/// locations → PATH. Returns null when nothing resolves — the caller raises FFmpegMissing.
/// The Jellyfin config value arrives as a plain string so Jellyfin types stay out of Capture.
/// </summary>
public interface IFfmpegLocator
{
    string? Resolve();
}
