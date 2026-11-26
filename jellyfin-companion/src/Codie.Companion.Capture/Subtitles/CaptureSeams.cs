namespace Codie.Companion.Capture.Subtitles;

/// <summary>
/// Minimal logging seam so Capture stays dependency-free (no M.E.Logging NuGet); the plugin
/// adapts Jellyfin's ILogger. Used for bad-rip warnings and bitmap skip logging.
/// </summary>
public interface ICaptureLogger
{
    void Warn(string message);
}

/// <summary>Default no-op logger.</summary>
public sealed class NullCaptureLogger : ICaptureLogger
{
    public static NullCaptureLogger Instance { get; } = new();

    public void Warn(string message)
    {
    }
}

/// <summary>Path-substitution seam: Jellyfin has one (Q8 / §4.6); the plugin supplies it.</summary>
public interface IPathSubstitutor
{
    string Substitute(string path);
}

/// <summary>Default: identity (no substitution).</summary>
public sealed class NoopPathSubstitutor : IPathSubstitutor
{
    public static NoopPathSubstitutor Instance { get; } = new();

    public string Substitute(string path) => path;
}
