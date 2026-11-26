using System.Diagnostics;
using Codie.Companion.Capture;
using Xunit;

namespace Codie.Companion.Capture.Tests;

public class ProcessRunnerTests
{
    /// <summary>Scripted <see cref="IProcessHandle"/>: never exits unless told to.</summary>
    private sealed class FakeProcessHandle : IProcessHandle
    {
        /// <summary>
        /// Signalled the instant <see cref="WaitForExitAsync"/> arms its wait — lets a test cancel
        /// deterministically "during wait" instead of racing a wall-clock timer.
        /// </summary>
        public TaskCompletionSource WaitArmed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// When set, <see cref="WaitForExitAsync"/> raises an OCE at the wait arm while the token
        /// is still uncancelled — lets a test land its cancel *during* the kill path.
        /// </summary>
        public bool ThrowOceAtWaitArm { get; set; }

        /// <summary>Invoked from inside <see cref="KillTree"/> — the "cancel during kill" hook.</summary>
        public Action? OnKillTree { get; set; }

        public bool ExitsByItself { get; set; }

        public int ExitCodeValue { get; set; }

        public string StdErrValue { get; set; } = string.Empty;

        public int KillTreeCalls { get; private set; }

        public bool Started { get; private set; }

        public void Start() => Started = true;

        public async Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            WaitArmed.TrySetResult();

            if (ExitsByItself || KillTreeCalls > 0)
            {
                return true;
            }

            if (ThrowOceAtWaitArm)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            await Task.Delay(timeout, cancellationToken);
            return false;
        }

        public void KillTree()
        {
            KillTreeCalls++;
            OnKillTree?.Invoke();
        }

        public int ExitCode => ExitCodeValue;

        public Task<string> ReadStandardErrorAsync() => Task.FromResult(StdErrValue);

        public void Dispose() => GC.SuppressFinalize(this);
    }

    private static ProcessRequest Request(TimeSpan timeout)
        => new()
        {
            FileName = "ffmpeg",
            Arguments = new[] { "-i", "x.mkv" },
            Timeout = timeout,
        };

    [Fact]
    public async Task Success_ReturnsExitCodeAndStdErr()
    {
        var handle = new FakeProcessHandle { ExitsByItself = true, ExitCodeValue = 3, StdErrValue = "warning" };
        var runner = new SystemProcessRunner(_ => handle);

        ProcessResult result = await runner.RunAsync(Request(TimeSpan.FromSeconds(5)), CancellationToken.None);

        Assert.False(result.TimedOut);
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("warning", result.StandardError);
        Assert.True(handle.Started);
        Assert.Equal(0, handle.KillTreeCalls);
    }

    [Fact]
    public async Task Timeout_KillsEntireProcessTree()
    {
        var handle = new FakeProcessHandle { ExitsByItself = false };
        var runner = new SystemProcessRunner(_ => handle);

        ProcessResult result = await runner.RunAsync(Request(TimeSpan.FromMilliseconds(50)), CancellationToken.None);

        Assert.True(result.TimedOut);
        Assert.Equal(1, handle.KillTreeCalls); // Kill(entireProcessTree: true) — never orphaned ffmpeg (Q8)
    }

    [Fact]
    public async Task Cancellation_KillsTreeAndPropagates()
    {
        var handle = new FakeProcessHandle { ExitsByItself = false };
        var runner = new SystemProcessRunner(_ => handle);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(Request(TimeSpan.FromSeconds(30)), cts.Token));

        Assert.Equal(1, handle.KillTreeCalls);
    }

    /// <summary>
    /// The load-sensitive window that leaked in CI: cancellation observed BEFORE the kill-on-cancel
    /// path was armed (token already cancelled at RunAsync entry — e.g. a JIT stall or thread
    /// starvation past the 30 ms timer between CTS construction and method entry). Deterministic
    /// here: no timing involved, fails 100% of the time against the pre-fix runner.
    /// </summary>
    [Fact]
    public async Task Cancellation_BeforeRunAsyncEntry_KillsTreeWithoutSpawning()
    {
        var handle = new FakeProcessHandle { ExitsByItself = false };
        var runner = new SystemProcessRunner(_ => handle);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(Request(TimeSpan.FromSeconds(30)), cts.Token));

        Assert.Equal(1, handle.KillTreeCalls); // pre-fix: OCE escaped above handle creation → 0
        Assert.False(handle.Started); // pre-cancelled call must never launch a child either
    }

    /// <summary>
    /// Cancel while the wait is armed — gated on the fake's WaitArmed signal, so this is the
    /// "during wait" window without a wall-clock race.
    /// </summary>
    [Fact]
    public async Task Cancellation_DuringWait_KillsTreeOnce()
    {
        var handle = new FakeProcessHandle { ExitsByItself = false };
        var runner = new SystemProcessRunner(_ => handle);
        using var cts = new CancellationTokenSource();

        Task<ProcessResult> run = runner.RunAsync(Request(TimeSpan.FromSeconds(30)), cts.Token);
        await handle.WaitArmed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.Equal(1, handle.KillTreeCalls);
    }

    /// <summary>
    /// Cancel lands while the kill path itself is executing. Pins two invariants: the kill happens
    /// exactly once (a future CancellationToken.Register-based design would double-kill here), and
    /// the reap (token: None) neither re-kills nor masks the propagating OCE.
    /// </summary>
    [Fact]
    public async Task Cancellation_DuringKill_DoesNotDoubleKillOrMaskOce()
    {
        using var cts = new CancellationTokenSource();
        var handle = new FakeProcessHandle
        {
            ExitsByItself = false,
            ThrowOceAtWaitArm = true, // OCE raised at the wait arm; token not yet cancelled
            OnKillTree = () => cts.Cancel(), // …and the cancel lands mid-kill
        };
        var runner = new SystemProcessRunner(_ => handle);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(Request(TimeSpan.FromSeconds(30)), cts.Token));

        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(1, handle.KillTreeCalls);
    }

    [Fact]
    public async Task RealProcess_HangingCommand_TimesOutPromptly_AndIsReaped()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var runner = new SystemProcessRunner();
        var request = new ProcessRequest
        {
            FileName = "cmd.exe",
            Arguments = new[] { "/c", "ping -n 31 127.0.0.1 >NUL" },
            Timeout = TimeSpan.FromMilliseconds(300),
        };

        var started = DateTime.UtcNow;
        ProcessResult result = await runner.RunAsync(request, CancellationToken.None);
        var elapsed = DateTime.UtcNow - started;

        Assert.True(result.TimedOut);
        Assert.True(elapsed < TimeSpan.FromSeconds(10), $"timeout path took {elapsed}");
    }

    /// <summary>
    /// Q8 end-to-end: user cancel mid-flight must take the whole tree with it — a surviving
    /// cmd/ping would hold the 1-concurrent grab gate forever. The child is identified by start
    /// time (unique to this test invocation), then required to be gone.
    /// </summary>
    [Fact]
    public async Task RealProcess_CancelMidFlight_NoOrphanedChildSurvives()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var runner = new SystemProcessRunner();
        var request = new ProcessRequest
        {
            FileName = "cmd.exe",
            Arguments = new[] { "/c", "ping -n 300 127.0.0.1 >NUL" },
            Timeout = TimeSpan.FromSeconds(60),
        };

        // Local time: Process.StartTime is local, not UTC.
        DateTime startedAt = DateTime.Now;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(request, cts.Token));

        bool orphan = true;
        DateTime deadline = DateTime.Now.AddSeconds(5);
        while (orphan && DateTime.Now < deadline)
        {
            orphan = false;
            foreach (Process p in Process.GetProcessesByName("ping"))
            {
                try
                {
                    if (p.StartTime >= startedAt)
                    {
                        orphan = true;
                    }
                }
                catch (Exception)
                {
                    // Exited between snapshot and StartTime read — not an orphan.
                }
                finally
                {
                    p.Dispose();
                }
            }

            if (orphan)
            {
                await Task.Delay(100);
            }
        }

        Assert.False(orphan, "cancel left an orphaned child process behind (Q8: never orphaned ffmpeg)");
    }

    /// <summary>
    /// Already-cancelled token against the REAL handle: the kill/reap path now runs before Start,
    /// so it must stay exception-free on a never-started Process — a stray InvalidOperationException
    /// from HasExited would mask the OCE and break every caller's cancellation contract.
    /// </summary>
    [Fact]
    public async Task RealProcess_AlreadyCancelledToken_PropagatesOceNotProcessStateErrors()
    {
        var runner = new SystemProcessRunner();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(Request(TimeSpan.FromSeconds(30)), cts.Token));
    }
}
