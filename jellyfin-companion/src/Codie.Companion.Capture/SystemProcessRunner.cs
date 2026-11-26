using System.Diagnostics;

namespace Codie.Companion.Capture;

/// <summary>
/// Testable seam over <see cref="Process"/>: the runner's timeout/cancel path calls
/// <see cref="KillTree"/>, which the real handle implements with
/// <c>Process.Kill(entireProcessTree: true)</c>.
/// </summary>
internal interface IProcessHandle : IDisposable
{
    void Start();

    /// <summary>True if the process exited within the timeout; false if it timed out.</summary>
    Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken cancellationToken);

    void KillTree();

    int ExitCode { get; }

    Task<string> ReadStandardErrorAsync();
}

internal sealed class SystemProcessHandle : IProcessHandle
{
    private readonly Process _process;
    private Task<string>? _stdErr;

    /// <summary>
    /// False until <see cref="Start"/> succeeds. A cancel can land before Start (the runner arms
    /// its kill path first), and <see cref="Process.HasExited"/> throws for a never-started
    /// process — kill/reap must be safe no-ops in that state, never an exception that would mask
    /// the OperationCanceledException.
    /// </summary>
    private bool _started;

    public SystemProcessHandle(ProcessStartInfo startInfo)
    {
        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
    }

    public void Start()
    {
        if (!_process.Start())
        {
            throw new InvalidOperationException("failed to start child process");
        }

        // Set before the stderr redirect: if that line faults, the runner's kill path must still
        // see the process as started and reap it.
        _started = true;
        _stdErr = _process.StandardError.ReadToEndAsync();
    }

    public async Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!_started)
        {
            // Never launched — nothing to wait for or reap.
            return false;
        }

        // Monotonic: Stopwatch is immune to NTP steps/wall-clock changes (same class as the
        // Wave 1 poll-budget fix — DateTime.UtcNow lets a clock step extend or kill a grab).
        long deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (!_process.HasExited)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Stopwatch.GetTimestamp() >= deadline)
            {
                return false;
            }

            await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
        }

        return true;
    }

    public void KillTree()
    {
        try
        {
            if (_started && !_process.HasExited)
            {
                // Reaps the whole tree: jellyfin-ffmpeg may have forked helpers (Q8).
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited between the check and the kill — nothing to reap.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Process already terminating or access denied; the exit wait below still applies.
        }
    }

    public int ExitCode => _process.ExitCode;

    public async Task<string> ReadStandardErrorAsync()
        => _stdErr is null ? string.Empty : await _stdErr.ConfigureAwait(false);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _process.Dispose();
    }
}

/// <summary>
/// <see cref="IProcessRunner"/> over <see cref="Process"/>: stderr capture, timeout kill of the
/// entire child process tree, cancellation that also kills the tree.
/// </summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    private readonly Func<ProcessStartInfo, IProcessHandle> _handleFactory;

    internal SystemProcessRunner(Func<ProcessStartInfo, IProcessHandle> handleFactory)
    {
        _handleFactory = handleFactory;
    }

    public SystemProcessRunner()
    {
        _handleFactory = static info => new SystemProcessHandle(info);
    }

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = false,
            RedirectStandardInput = false,
        };

        foreach (string argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using IProcessHandle handle = _handleFactory(startInfo);

        bool exited;
        try
        {
            // The kill path (this try/catch) must be armed BEFORE the first point that can
            // throw OCE: a token cancelled before/at method entry (JIT stall, thread
            // starvation under load, an already-cancelled caller token) must take the tree
            // kill, never escape as bare OCE and orphan jellyfin-ffmpeg behind the
            // 1-concurrent grab gate (Q8: never orphaned ffmpeg).
            cancellationToken.ThrowIfCancellationRequested();
            handle.Start();
            exited = await handle.WaitForExitAsync(request.Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Kill synchronously on this path and await the reap BEFORE the exception escapes:
            // cancel, startup fault, or wait fault must never leave a child process behind.
            handle.KillTree();
            await ReapAsync(handle).ConfigureAwait(false);
            throw;
        }

        if (!exited)
        {
            handle.KillTree();
            await ReapAsync(handle).ConfigureAwait(false);
            return new ProcessResult
            {
                ExitCode = -1,
                StandardError = await handle.ReadStandardErrorAsync().ConfigureAwait(false),
                TimedOut = true,
            };
        }

        return new ProcessResult
        {
            ExitCode = handle.ExitCode,
            StandardError = await handle.ReadStandardErrorAsync().ConfigureAwait(false),
            TimedOut = false,
        };
    }

    private static async Task ReapAsync(IProcessHandle handle)
    {
        try
        {
            // Give the kill a moment to finish so no zombie lingers behind the timeout.
            await handle.WaitForExitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort reap only: a reap fault must never mask the timeout/cancel exception
            // that is already propagating out of RunAsync.
        }
    }
}
