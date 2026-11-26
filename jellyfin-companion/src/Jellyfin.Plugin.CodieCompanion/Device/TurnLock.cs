using Codie.Code27.Http;
using Codie.Companion.Reactions;

namespace Jellyfin.Plugin.CodieCompanion.Device
{
    /// <summary>
    /// Device-global FIFO turn lock (WAVE3-SPEC §2d / Q4): the CODE27 device runs ONE turn
    /// at a time with no queue.
    /// <list type="bullet">
    /// <item>Ambient reactions <b>skip</b> while the lock is held — they never queue (F9);
    /// a skipped tick drops its frame (never resent — the next due tick re-captures).</item>
    /// <item>The diagnostic TestReaction <b>waits</b> for the current turn: by taking the
    /// next slot it REPLACES the ambient tick that would have run there — it never queues
    /// behind an ambient turn that has not started.</item>
    /// <item>The context-feed PUT is NOT a chat turn and is NOT subject to this lock.</item>
    /// </list>
    /// </summary>
    public sealed class TurnLock : IDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        /// <summary>True while a turn owns the device (holder, or permit handed to a waiter).</summary>
        public bool IsHeld => _gate.CurrentCount == 0;

        /// <summary>
        /// Ambient admission: immediate, never waits. False = skip this tick (DeviceBusy).
        /// Dispose the lease to release.
        /// </summary>
        public bool TryAcquireAmbient(out IDisposable? lease)
        {
            if (_gate.Wait(0))
            {
                lease = new Lease(_gate);
                return true;
            }

            lease = null;
            return false;
        }

        /// <summary>
        /// Diagnostic admission: waits up to <paramref name="timeout"/> for the device slot.
        /// Returns null on timeout (the caller reports busy — it never holds a turn open).
        /// </summary>
        public async Task<IDisposable?> AcquireDiagnosticAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (await _gate.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
            {
                return new Lease(_gate);
            }

            return null;
        }

        public void Dispose() => _gate.Dispose();

        private sealed class Lease : IDisposable
        {
            private readonly SemaphoreSlim _gate;
            private bool _released;

            public Lease(SemaphoreSlim gate) => _gate = gate;

            public void Dispose()
            {
                if (_released)
                {
                    return;
                }

                _released = true;
                _gate.Release();
            }
        }
    }

    /// <summary>
    /// <see cref="IDeviceGate"/> over the turn lock + a cached device-state probe (§2d).
    /// <b>Busy ≠ Unavailable (F9/Q4)</b>: a held lock short-circuits to
    /// <see cref="DeviceGateVerdict.Busy"/> with NO network call, so a skipped ambient
    /// reaction costs nothing and the status face never confuses "Codie is talking" with
    /// "Codie is gone". Reachability / conversation_blocked are probed at most once per
    /// cache window (default 10 s) so a dead device is polled politely.
    /// </summary>
    public sealed class TurnLockDeviceGate : IDeviceGate
    {
        private static readonly TimeSpan ProbeCache = TimeSpan.FromSeconds(10);

        private readonly TurnLock _lock;
        private readonly DeviceClientFactory _clients;
        private readonly object _sync = new();
        private DateTimeOffset _probeUntil = DateTimeOffset.MinValue;
        private DeviceGateVerdict _cached = DeviceGateVerdict.Unavailable;
        private bool _probeRan;

        public TurnLockDeviceGate(TurnLock turnLock, DeviceClientFactory clients)
        {
            _lock = turnLock ?? throw new ArgumentNullException(nameof(turnLock));
            _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        }

        public async Task<DeviceGateVerdict> EvaluateAsync(CancellationToken cancellationToken)
        {
            // Turn in flight → Busy, instantly (never Unavailable — F9/Q4).
            if (_lock.IsHeld)
            {
                return DeviceGateVerdict.Busy;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            lock (_sync)
            {
                if (_probeRan && now < _probeUntil)
                {
                    return _cached;
                }
            }

            DeviceGateVerdict verdict;
            try
            {
                DeviceClientSet set = _clients.Get();
                Codie.Code27.Models.DeviceState state =
                    await set.Client.GetDeviceStateAsync(cancellationToken).ConfigureAwait(false);
                verdict = state.ConversationBlocked ? DeviceGateVerdict.Unavailable : DeviceGateVerdict.Available;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Unreachable, misconfigured URL, credentials not yet minted: any failure
                // means the Codie cannot take a turn — Unavailable, never Busy.
                verdict = DeviceGateVerdict.Unavailable;
            }

            lock (_sync)
            {
                _cached = verdict;
                _probeRan = true;
                _probeUntil = now + ProbeCache;
            }

            return verdict;
        }
    }
}
