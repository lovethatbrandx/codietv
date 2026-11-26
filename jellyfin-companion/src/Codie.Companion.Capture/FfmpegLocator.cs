namespace Codie.Companion.Capture;

public sealed class FfmpegLocator : IFfmpegLocator
{
    private readonly string? _explicitOverride;
    private readonly string? _jellyfinEncoderPath;
    private readonly Func<string, bool> _fileExists;

    /// <param name="explicitOverride">Plugin config <c>FFmpegPathOverride</c>.</param>
    /// <param name="jellyfinEncoderPath">Jellyfin <c>EncodingOptions.EncoderAppPath</c> (user-set
    /// path, file or directory — NOT <c>EncoderPath</c>, which does not exist; <c>EncoderAppPathDisplay</c>
    /// is the resolved path in use, PLATFORM-NOTES §6), injected as a string.</param>
    /// <param name="fileExists">File-system probe, injectable for tests.</param>
    public FfmpegLocator(string? explicitOverride = null, string? jellyfinEncoderPath = null, Func<string, bool>? fileExists = null)
    {
        _explicitOverride = string.IsNullOrWhiteSpace(explicitOverride) ? null : explicitOverride;
        _jellyfinEncoderPath = string.IsNullOrWhiteSpace(jellyfinEncoderPath) ? null : jellyfinEncoderPath;
        _fileExists = fileExists ?? File.Exists;
    }

    public string? Resolve()
    {
        foreach (string candidate in Candidates())
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            // A configured value may be a directory (EncoderAppPath directory semantics) or a direct binary path.
            if (FileExists(candidate))
            {
                return candidate;
            }

            if (Directory.Exists(candidate))
            {
                foreach (string exe in ExecutableNames())
                {
                    string nested = Path.Combine(candidate, exe);
                    if (_fileExists(nested))
                    {
                        return nested;
                    }
                }
            }
        }

        return null;
    }

    private IEnumerable<string> Candidates()
    {
        if (_explicitOverride is not null)
        {
            yield return _explicitOverride;
        }

        if (_jellyfinEncoderPath is not null)
        {
            yield return _jellyfinEncoderPath;
        }

        foreach (string path in WellKnownPaths())
        {
            yield return path;
        }

        foreach (string dir in PathDirectories())
        {
            foreach (string exe in ExecutableNames())
            {
                yield return Path.Combine(dir, exe);
            }
        }
    }

    private IEnumerable<string> WellKnownPaths()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (string exe in ExecutableNames())
        {
            yield return Path.Combine(baseDir, exe);
        }

        if (OperatingSystem.IsWindows())
        {
            string? programData = Environment.GetEnvironmentVariable("ProgramData");
            if (!string.IsNullOrEmpty(programData))
            {
                yield return Path.Combine(programData, "Jellyfin", "Server", "ffmpeg", "ffmpeg.exe");
            }

            string? programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
            if (!string.IsNullOrEmpty(programFiles))
            {
                yield return Path.Combine(programFiles, "Jellyfin", "Server", "ffmpeg", "ffmpeg.exe");
            }
        }
        else
        {
            yield return "/usr/lib/jellyfin-ffmpeg/ffmpeg";
            yield return "/usr/local/lib/jellyfin-ffmpeg/ffmpeg";
        }
    }

    private static IEnumerable<string> PathDirectories()
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            yield break;
        }

        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            yield return dir.Trim();
        }
    }

    private static IEnumerable<string> ExecutableNames()
        => OperatingSystem.IsWindows() ? new[] { "ffmpeg.exe", "ffmpeg" } : new[] { "ffmpeg" };

    private bool FileExists(string candidate)
    {
        try
        {
            return _fileExists(candidate);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (PathTooLongException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }
}
