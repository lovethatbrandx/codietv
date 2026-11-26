namespace Codie.Companion.Capture;

/// <summary>One child-process invocation (no shell; arguments passed as an argv list).</summary>
public sealed record ProcessRequest
{
    public required string FileName { get; init; }

    public required IReadOnlyList<string> Arguments { get; init; }

    public required TimeSpan Timeout { get; init; }
}

public sealed record ProcessResult
{
    public required int ExitCode { get; init; }

    public string StandardError { get; init; } = string.Empty;

    /// <summary>True when the timeout elapsed first — the child process tree was killed.</summary>
    public required bool TimedOut { get; init; }
}

/// <summary>
/// Runs a child process with a timeout. On timeout (or caller cancellation) the implementation
/// MUST kill the entire child process tree — a hung network share must never leave orphaned
/// jellyfin-ffmpeg processes chewing the server (STRUCTURE.md §3.2, Q8).
/// </summary>
public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken);
}
