using Codie.Code27.Signing;

namespace Codie.Code27.Clients;

/// <summary>
/// Tracks last-observed peer liveness on the executor socket. Activity = evidence the peer
/// is alive: an inbound data frame, or a successful out-of-band HTTP liveness probe.
/// Protocol pings from the device are invisible here — ClientWebSocket consumes control
/// frames internally and never surfaces them to ReceiveAsync — so silence alone is NOT
/// death; ToolExecutorSession.RunAsync's watchdog turns this window into an HTTP probe
/// (see the activity model documented there). Silence is measured on a MONOTONIC clock:
/// a backward NTP step must not disable the window, a forward step must not fire it early.
/// </summary>
public sealed class DeadPeerWatchdog
{
    private readonly IMonotonicClock _monotonic;
    private long _lastActivityAt;

    public DeadPeerWatchdog(TimeSpan? silenceWindow = null, IMonotonicClock? monotonic = null)
    {
        SilenceWindow = silenceWindow ?? TimeSpan.FromSeconds(60);
        _monotonic = monotonic ?? StopwatchMonotonicClock.Instance;
        _lastActivityAt = _monotonic.Timestamp;
    }

    public TimeSpan SilenceWindow { get; }

    /// <summary>Record an inbound frame or a successful liveness probe.</summary>
    public void RecordActivity() => Interlocked.Exchange(ref _lastActivityAt, _monotonic.Timestamp);

    public TimeSpan SilenceFor() => _monotonic.Elapsed(Interlocked.Read(ref _lastActivityAt));
}
