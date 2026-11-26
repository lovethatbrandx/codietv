using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Signing;

namespace Codie.Code27.Clients;

/// <summary>Abstraction over the executor WebSocket so session logic is testable without a device.</summary>
public interface IExecutorSocket : IAsyncDisposable
{
    /// <summary>Receives one text frame. Throws when the socket closes or faults.</summary>
    Task<string> ReceiveAsync(CancellationToken cancellationToken);

    Task SendAsync(string text, CancellationToken cancellationToken);
}

/// <summary>
/// One executor socket session: verifies the device-proof in the `ready` frame, dispatches
/// `invoke` frames to the handler, sends `result` frames back. Returns when the socket drops.
///
/// Dead-peer activity model (STRUCTURE.md §3.4, tool-link.mjs:150-175 equivalent):
/// ClientWebSocket consumes protocol pings internally — the device's 20 s pings never
/// surface to ReceiveAsync — so silence alone cannot mean death (a healthy idle executor
/// receives no data frames for hours). Instead a watchdog task runs alongside the receive
/// loop: any inbound frame (or successful probe) records activity; when the silence window
/// (60 s) elapses with none,
///   · pre-ready  → abort: a device that completes the upgrade but never sends ready
///                  within the window is wedged (the reference hears ready within ms);
///   · post-ready  → out-of-band liveness probe (fresh signed HTTP GET): unreachable →
///                  abort the socket (pending receive unblocks → supervisor backoff-
///                  reconnects, which is the 60 s dead threshold for device-gone /
///                  reboot-in-progress); reachable → idle-but-healthy, keep waiting.
/// Reboot-with-device-back is covered by the runtime's 20 s keepalive pings: the RST from
/// a kernel that no longer owns the socket fails the ping send and aborts the socket.
/// Residual gap (documented, unfixable in BCL): a device whose HTTP answers while its WS
/// handler is wedged is indistinguishable from idle without ping visibility.
/// </summary>
public sealed class ToolExecutorSession
{
    private readonly Func<ToolInvocation, CancellationToken, Task<ToolResult>> _handler;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly List<Task> _inFlight = new();
    private volatile bool _ready;
    private volatile string? _abortReason;

    public ToolExecutorSession(Func<ToolInvocation, CancellationToken, Task<ToolResult>> handler)
    {
        _handler = handler;
    }

    /// <summary>Raised once the device proved identity and the socket is ready (carries catalog revision).</summary>
    public event Action<long?>? Ready;

    /// <summary>
    /// Raised on a device `error` frame (non-fatal — the session keeps running). Raised for
    /// future subscribers (Wave 3 status panel); no in-repo subscriber yet.
    /// </summary>
    public event Action<string?, string?>? DeviceError;

    /// <param name="livenessProbe">
    /// Returns whether the device answers a fresh signed HTTP GET. Null disables the
    /// watchdog (tests that drive frames explicitly); production always supplies one.
    /// </param>
    public async Task RunAsync(
        IExecutorSocket socket,
        string integrationId,
        Code27Credentials credentials,
        string challenge,
        DeadPeerWatchdog watchdog,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<bool>>? livenessProbe = null)
    {
        _ready = false;
        _abortReason = null;

        using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watchdogTask = livenessProbe is null
            ? Task.CompletedTask
            : RunWatchdogAsync(socket, watchdog, livenessProbe, watchdogCts.Token);

        Exception? primary = null;
        try
        {
            // The device answers the challenge in `ready`; until it has, nothing is believed.
            string first = await ReceiveOrAbortAsync(socket, cancellationToken).ConfigureAwait(false);
            watchdog.RecordActivity();
            var inbound = ToolExecutorProtocol.ParseInbound(first);
            if (inbound is not ToolExecutorReady ready)
            {
                throw new Code27ApiException("executor socket did not open with ready", null, "PROTOCOL_ERROR", Code27ErrorKind.Unknown);
            }

            if (!ToolExecutorProtocol.VerifyReadyProof(credentials, integrationId, challenge, ready.Proof))
            {
                throw new Code27ApiException(
                    "the device did not prove it holds our credential", 401, "DEVICE_PROOF_MISMATCH", Code27ErrorKind.CredentialRejection);
            }

            _ready = true;
            Ready?.Invoke(ready.Revision);

            while (!cancellationToken.IsCancellationRequested)
            {
                string frame = await ReceiveOrAbortAsync(socket, cancellationToken).ConfigureAwait(false);
                watchdog.RecordActivity();
                var message = ToolExecutorProtocol.ParseInbound(frame);
                switch (message)
                {
                    case ToolExecutorInvoke invoke:
                        PruneCompleted();
                        _inFlight.Add(DispatchAsync(socket, invoke.Invocation, cancellationToken));
                        break;
                    case ToolExecutorError error:
                        DeviceError?.Invoke(error.Code, error.Message);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            primary = ex;
            throw;
        }
        finally
        {
            watchdogCts.Cancel();
            try
            {
                await watchdogTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            // Always drain in-flight dispatches: a receive fault must not abandon results
            // (they would send on the dead socket and fault unobserved).
            try
            {
                await Task.WhenAll(_inFlight).ConfigureAwait(false);
            }
            catch (Exception) when (primary is not null)
            {
                // Observed; the receive-side exception is the one that matters.
            }
        }
    }

    private async Task<string> ReceiveOrAbortAsync(IExecutorSocket socket, CancellationToken cancellationToken)
    {
        try
        {
            return await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (_abortReason is not null)
        {
            // The watchdog disposed the socket out from under the pending receive.
            throw new Code27ApiException(
                $"executor socket: {_abortReason}", null, "WS_DEAD_PEER", Code27ErrorKind.Network, innerException: ex);
        }
    }

    private async Task RunWatchdogAsync(
        IExecutorSocket socket,
        DeadPeerWatchdog watchdog,
        Func<CancellationToken, Task<bool>> livenessProbe,
        CancellationToken cancellationToken)
    {
        var maxInterval = TimeSpan.FromSeconds(1);
        var interval = watchdog.SilenceWindow < maxInterval ? watchdog.SilenceWindow : maxInterval;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                if (watchdog.SilenceFor() < watchdog.SilenceWindow)
                {
                    continue;
                }

                if (!_ready)
                {
                    await AbortAsync(socket, $"no ready frame within {watchdog.SilenceWindow.TotalSeconds:0}s").ConfigureAwait(false);
                    return;
                }

                bool alive;
                try
                {
                    alive = await livenessProbe(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    alive = false; // cannot prove liveness → dead (fail toward reconnect)
                }

                if (!alive)
                {
                    // A frame may have landed during the probe (the receive loop records it),
                    // or the probe's fresh HTTP connection may have failed transiently while
                    // the WS is healthy: re-check the window before tearing down a live socket.
                    if (watchdog.SilenceFor() < watchdog.SilenceWindow)
                    {
                        continue;
                    }

                    await AbortAsync(socket, $"device unreachable for {watchdog.SilenceWindow.TotalSeconds:0}s (liveness probe failed)")
                        .ConfigureAwait(false);
                    return;
                }

                watchdog.RecordActivity(); // a reachable device is peer-liveness evidence
            }
        }
        catch (OperationCanceledException)
        {
            // Session shutdown.
        }
        catch (Exception ex)
        {
            await AbortAsync(socket, $"liveness watchdog failed: {ex.Message}").ConfigureAwait(false);
        }
    }

    private async Task AbortAsync(IExecutorSocket socket, string reason)
    {
        _abortReason = reason;
        try
        {
            await socket.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Already gone.
        }
    }

    /// <summary>Drops completed tasks, observing faulted ones so nothing surfaces as UnobservedTaskException.</summary>
    private void PruneCompleted()
    {
        for (int i = _inFlight.Count - 1; i >= 0; i--)
        {
            var task = _inFlight[i];
            if (!task.IsCompleted)
            {
                continue;
            }

            _inFlight.RemoveAt(i);
            _ = task.Exception;
        }
    }

    private async Task DispatchAsync(IExecutorSocket socket, ToolInvocation invocation, CancellationToken cancellationToken)
    {
        ToolResult result;
        try
        {
            result = await _handler(invocation, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = new ToolResult
            {
                InvocationId = invocation.InvocationId,
                Status = ToolResultStatus.Failed,
                Code = "TOOL_HANDLER_ERROR",
                Message = ex.Message,
            };
        }

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(ToolResultJson.Encode(result), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
