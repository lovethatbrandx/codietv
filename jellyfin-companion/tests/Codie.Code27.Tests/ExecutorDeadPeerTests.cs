using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Signing;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// Regression pins for REVIEW-WAVE1 🔴3/🟡11: the dead-peer watchdog fires through its
/// HTTP liveness probe (never while a socket is merely idle), pre-ready stalls abort, an
/// in-flight dispatch is drained before a receive fault propagates, and WS frames are capped.
/// </summary>
public class ExecutorDeadPeerTests
{
    private static readonly Code27Credentials Creds = new()
    {
        LocalSecret = "secret",
        UserId = "u",
        AuthScope = AuthScope.Permanent,
    };

    private static string ReadyFrame()
        => $"{{\"type\":\"ready\",\"data\":{{\"revision\":1,\"proof\":\"{RequestSigner.DeviceProof("secret", "ws:integ-1", "challenge-1")}\"}}}}";

    private static ToolExecutorSession Session(Func<ToolInvocation, CancellationToken, Task<ToolResult>>? handler = null)
        => new(handler ?? ((_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded })));

    private static DeadPeerWatchdog FastWatchdog()
        => new(TimeSpan.FromMilliseconds(50), new TestMonotonicClock(TimeSpan.FromMilliseconds(30)));

    private static string InvokeFrame()
        => "{\"type\":\"invoke\",\"data\":{\"invocation_id\":\"i1\",\"integration_id\":\"integ-1\",\"name\":\"echo_text\",\"arguments\":{\"text\":\"hi\"}}}";

    [Fact]
    public void Watchdog_SilenceMeasuredOnInjectedMonotonicChannel()
    {
        var mono = new TestMonotonicClock(TimeSpan.FromMilliseconds(40));
        var watchdog = new DeadPeerWatchdog(TimeSpan.FromSeconds(60), mono);

        // Synthetic monotonic reads: a wall-clock watchdog would report ~0 right after construction.
        Assert.Equal(TimeSpan.FromMilliseconds(40), watchdog.SilenceFor());
        Assert.Equal(TimeSpan.FromMilliseconds(80), watchdog.SilenceFor());

        watchdog.RecordActivity();
        Assert.Equal(TimeSpan.FromMilliseconds(40), watchdog.SilenceFor());
    }

    [Fact]
    public async Task Watchdog_UnreachableProbe_AbortsSocket_AsDeadPeer()
    {
        var socket = new ScriptedSocket();
        socket.Enqueue(ReadyFrame());
        int probes = 0;
        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => Session().RunAsync(
            socket, "integ-1", Creds, "challenge-1", FastWatchdog(), default,
            _ =>
            {
                probes++;
                return Task.FromResult(false);
            }));

        Assert.Equal("WS_DEAD_PEER", ex.DeviceErrorCode);
        Assert.Equal(Code27ErrorKind.Network, ex.Kind);
        Assert.Contains("liveness probe failed", ex.Message);
        Assert.True(probes >= 1, "the watchdog must actually probe on silence");
        Assert.True(socket.DisposeCount >= 1, "an unreachable peer must have its socket disposed");
    }

    [Fact]
    public async Task Watchdog_ReachableDevice_KeepsHealthyIdleSocketAlive()
    {
        var socket = new ScriptedSocket();
        socket.Enqueue(ReadyFrame());
        int probes = 0;
        using var cts = new CancellationTokenSource();
        var run = Session().RunAsync(
            socket, "integ-1", Creds, "challenge-1", FastWatchdog(), cts.Token,
            _ =>
            {
                probes++;
                return Task.FromResult(true);
            });

        await Task.Delay(600);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(probes >= 2, $"expected repeated probes while idle, got {probes}");
        Assert.Equal(0, socket.DisposeCount);
    }

    [Fact]
    public async Task Watchdog_FrameArrivingDuringFailedProbe_KeepsSessionAlive()
    {
        var socket = new ScriptedSocket();
        socket.Enqueue(ReadyFrame());
        var probeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frameProcessed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int probes = 0;
        using var cts = new CancellationTokenSource();
        var session = new ToolExecutorSession((_, _) =>
        {
            frameProcessed.TrySetResult();
            return Task.FromResult(new ToolResult { InvocationId = "i1", Status = ToolResultStatus.Succeeded });
        });

        var run = session.RunAsync(socket, "integ-1", Creds, "challenge-1", FastWatchdog(), cts.Token,
            async _ =>
            {
                if (++probes == 1)
                {
                    probeEntered.TrySetResult();
                    await releaseProbe.Task;
                    return false; // transient failure while the WS just proved it can speak
                }

                return true;
            });

        await probeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        socket.Enqueue(InvokeFrame());
        await frameProcessed.Task.WaitAsync(TimeSpan.FromSeconds(5)); // receive loop recorded the frame
        releaseProbe.SetResult();

        await Task.Delay(150);
        cts.Cancel();

        // The failed probe must NOT tear down the socket the frame just validated.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(0, socket.DisposeCount);
        Assert.True(probes >= 1);
    }

    [Fact]
    public async Task Watchdog_NoReadyWithinWindow_AbortsWithoutProbing()
    {
        var socket = new ScriptedSocket(); // no frames: upgrade accepted, ready never sent
        int probes = 0;
        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => Session().RunAsync(
            socket, "integ-1", Creds, "challenge-1", FastWatchdog(), default,
            _ =>
            {
                probes++;
                return Task.FromResult(true);
            }));

        Assert.Equal("WS_DEAD_PEER", ex.DeviceErrorCode);
        Assert.Contains("no ready", ex.Message);
        Assert.Equal(0, probes);
        Assert.True(socket.DisposeCount >= 1);
    }

    [Fact]
    public async Task ReceiveFault_DrainsInFlightDispatch_BeforeThrowing()
    {
        var socket = new ScriptedSocket();
        socket.Enqueue(ReadyFrame());
        socket.Enqueue(
            "{\"type\":\"invoke\",\"data\":{\"invocation_id\":\"i1\",\"integration_id\":\"integ-1\",\"name\":\"echo_text\",\"arguments\":{\"text\":\"hi\"}}}");
        var handlerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new ToolExecutorSession(async (_, _) =>
        {
            handlerStarted.TrySetResult();
            await handlerRelease.Task;
            return new ToolResult { InvocationId = "i1", Status = ToolResultStatus.Succeeded };
        });

        var run = session.RunAsync(socket, "integ-1", Creds, "challenge-1", FastWatchdog(), default);
        await handlerStarted.Task;

        await socket.DisposeAsync(); // receive fault while the dispatch is mid-flight

        await Task.Delay(50);
        Assert.False(run.IsCompleted, "RunAsync must drain the in-flight dispatch before propagating");

        handlerRelease.SetResult();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => run);
        Assert.Single(socket.Sent); // the result frame went out during the drain
    }

    [Fact]
    public void Assembler_CapsFramesAtOneMebibyte()
    {
        var assembler = new WsMessageAssembler();
        var chunk = new byte[64 * 1024];
        for (int i = 0; i < WsMessageAssembler.MaxFrameBytes / chunk.Length; i++)
        {
            assembler.Append(chunk);
        }

        var ex = Assert.Throws<Code27ApiException>(() => assembler.Append(new byte[1]));
        Assert.Equal("FRAME_TOO_LARGE", ex.DeviceErrorCode);
    }

    [Fact]
    public void Assembler_UnderCap_ReturnsMessage()
    {
        var assembler = new WsMessageAssembler();
        assembler.Append("hello"u8);
        Assert.Equal("hello", assembler.Complete());
    }

    [Fact]
    public void Assembler_DecodesMultibyteSequenceSplitAcrossChunks()
    {
        byte[] message = "héllo €"u8.ToArray(); // é and € are multi-byte
        int split = 3; // inside "é"
        var assembler = new WsMessageAssembler();
        assembler.Append(message.AsSpan(0, split));
        assembler.Append(message.AsSpan(split));
        Assert.Equal("héllo €", assembler.Complete());
    }

    /// <summary>
    /// Frame-scripted socket: queued frames are served; a receive that finds the queue empty
    /// waits for the next enqueue, a dispose (faults the pending receive, like a real
    /// ClientWebSocket disposed under it), or cancellation.
    /// </summary>
    private sealed class ScriptedSocket : IExecutorSocket
    {
        private readonly Queue<string> _frames = new();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _frameAvailable = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int DisposeCount { get; private set; }

        public List<string> Sent { get; } = new();

        public void Enqueue(string frame)
        {
            _frames.Enqueue(frame);
            _frameAvailable.TrySetResult();
        }

        public async Task<string> ReceiveAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_frames.Count > 0)
                {
                    string frame = _frames.Dequeue();
                    if (_frames.Count == 0)
                    {
                        _frameAvailable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    }

                    return frame;
                }

                var cancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = cancellationToken.Register(() => cancellation.TrySetCanceled(cancellationToken));
                var completed = await Task.WhenAny(_frameAvailable.Task, _closed.Task, cancellation.Task)
                    .ConfigureAwait(false);
                if (completed != _frameAvailable.Task)
                {
                    await completed; // throws: cancellation token or dispose fault
                }
            }
        }

        public Task SendAsync(string text, CancellationToken cancellationToken)
        {
            Sent.Add(text);
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            DisposeCount++;
            if (_closed.TrySetException(new ObjectDisposedException(nameof(ScriptedSocket))))
            {
                try
                {
                    await _closed.Task;
                }
                catch
                {
                    // Observed: a faulted TCS nobody awaits would surface as UnobservedTaskException.
                }
            }
        }
    }
}
