using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;

namespace Codie.Companion.Capture.Tests;

/// <summary>
/// Scripted <see cref="IProcessRunner"/>: records every request, replays a scripted sequence
/// of responses, and writes output files so the extractor's size oracle sees real bytes.
/// </summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Queue<Func<ProcessRequest, Task<ProcessResult>>> _script = new();

    public List<ProcessRequest> Requests { get; } = new();

    public int ConcurrentEntries { get; private set; }

    public int MaxConcurrent { get; private set; }

    /// <summary>Responds without touching the file system.</summary>
    public FakeProcessRunner Respond(ProcessResult result)
    {
        _script.Enqueue(_ => Task.FromResult(result));
        return this;
    }

    /// <summary>Writes a fake JPEG padded to <paramref name="sizeBytes"/> to the output path.</summary>
    public FakeProcessRunner RespondWithJpegFile(long sizeBytes, int width = 1920, int height = 1080)
    {
        _script.Enqueue(request =>
        {
            File.WriteAllBytes(OutputPath(request), FakeJpeg.Create(width, height, sizeBytes));
            return Task.FromResult(Ok());
        });
        return this;
    }

    /// <summary>Writes arbitrary bytes (for non-JPEG output failures).</summary>
    public FakeProcessRunner RespondWithRawFile(byte[] bytes)
    {
        _script.Enqueue(request =>
        {
            File.WriteAllBytes(OutputPath(request), bytes);
            return Task.FromResult(Ok());
        });
        return this;
    }

    /// <summary>Writes the given text (subtitle SRT) to the output path.</summary>
    public FakeProcessRunner RespondWithTextFile(string text)
    {
        _script.Enqueue(request =>
        {
            File.WriteAllText(OutputPath(request), text);
            return Task.FromResult(Ok());
        });
        return this;
    }

    public FakeProcessRunner RespondWith(Func<ProcessRequest, ProcessResult> handler)
    {
        _script.Enqueue(request => Task.FromResult(handler(request)));
        return this;
    }

    /// <summary>Async responder — lets concurrent callers overlap without blocking pool threads.</summary>
    public FakeProcessRunner RespondWithAsync(Func<ProcessRequest, Task<ProcessResult>> handler)
    {
        _script.Enqueue(handler);
        return this;
    }

    public FakeProcessRunner RespondDelayed(long sizeBytes, TimeSpan delay, int width = 1920, int height = 1080)
    {
        _script.Enqueue(async request =>
        {
            await Task.Delay(delay);
            File.WriteAllBytes(OutputPath(request), FakeJpeg.Create(width, height, sizeBytes));
            return Ok();
        });
        return this;
    }

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        ConcurrentEntries++;
        MaxConcurrent = Math.Max(MaxConcurrent, ConcurrentEntries);
        try
        {
            if (_script.Count == 0)
            {
                throw new InvalidOperationException($"no scripted response for call #{Requests.Count}");
            }

            Func<ProcessRequest, Task<ProcessResult>> handler = _script.Dequeue();
            return await handler(request);
        }
        finally
        {
            ConcurrentEntries--;
        }
    }

    public static string OutputPath(ProcessRequest request) => request.Arguments[^1];

    public static ProcessResult Ok(int exitCode = 0, string stdErr = "")
        => new() { ExitCode = exitCode, StandardError = stdErr, TimedOut = false };

    public static ProcessResult TimedOut(string stdErr = "")
        => new() { ExitCode = -1, StandardError = stdErr, TimedOut = true };
}

/// <summary>Minimal valid JPEG (SOI + SOF0 + EOI), optionally padded to a target size.</summary>
public static class FakeJpeg
{
    public static byte[] Create(int width, int height, long padTo = 0)
    {
        using var ms = new MemoryStream();
        void U16(int value)
        {
            ms.WriteByte((byte)(value >> 8));
            ms.WriteByte((byte)value);
        }

        ms.Write(new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08 });
        U16(height);
        U16(width);
        ms.Write(new byte[] { 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        ms.Write(new byte[] { 0xFF, 0xD9 });

        byte[] core = ms.ToArray();
        if (padTo <= core.Length)
        {
            return core;
        }

        var padded = new byte[padTo];
        core.CopyTo(padded, 0);
        return padded;
    }
}

public sealed class FixedLocator : IFfmpegLocator
{
    public FixedLocator(string? path) => Path = path;

    public string? Path { get; }

    public string? Resolve() => Path;
}

public sealed class TestCaptureLogger : ICaptureLogger
{
    public List<string> Warns { get; } = new();

    public void Warn(string message) => Warns.Add(message);
}

/// <summary>Per-test temp directory with best-effort cleanup.</summary>
public sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        FullPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"codie-capture-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(FullPath);
    }

    public string FullPath { get; }

    public string File(string name) => System.IO.Path.Combine(FullPath, name);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(FullPath, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
