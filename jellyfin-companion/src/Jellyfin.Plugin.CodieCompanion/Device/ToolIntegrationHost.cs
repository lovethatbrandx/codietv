using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Jellyfin.Plugin.CodieCompanion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Status;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.CodieCompanion.Device
{
    /// <summary>
    /// Executor-WS lifecycle (STRUCTURE §3.4 / Q14 / WAVE3-SPEC §2e): catalog registration
    /// at startup and config-save (never mid-movie — Q15), one supervised connection while
    /// watching, dead-peer detection through the frozen client's watchdog, verify-before-
    /// reconnect via <see cref="RevisionTrackingToolClient"/>, and the §2e rule that the
    /// socket stays open through the 15 s same-series grace — it closes only when the last
    /// session truly ends or the grace expires (closing on every stop would churn the WS
    /// at every episode boundary). Reconnect policy: always | bounded (N minutes) | never.
    /// </summary>
    public sealed class ToolIntegrationHost : IHostedService, IDisposable
    {
        private static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);

        private readonly IConfigSource _config;
        private readonly WatchLogRegistry _registry;
        private readonly SessionStateSignal _signal;
        private readonly IRuntimeStatusPublisher _status;
        private readonly DeviceClientFactory _clients;
        private readonly WatchCoordinator _coordinator;
        private readonly IClock _clock;
        private readonly ILogger<ToolIntegrationHost> _log;
        private readonly ToolHandlers _handlers;
        private readonly TimeSpan _grace;

        private readonly object _sync = new();
        private CancellationTokenSource? _lifetime;
        private IDisposable? _signalSub;
        private CancellationTokenSource? _graceCts;
        private RevisionTrackingToolClient? _trackedTools;

        /// <summary>
        /// Every claimed cycle from claim until its runner ends (guarded by <c>_sync</c>).
        /// StopCycle cancels ALL of these and StopAsync awaits ALL of them — a cycle can
        /// never be lost from the registry, so an executor surviving a restart or an unpair
        /// is structurally impossible (S5's orphan), not just unlikely.
        /// </summary>
        private readonly List<LiveCycle> _live = new();

        /// <summary>Monotonic claim id — each StartCycle claim gets the next one.</summary>
        private long _cycleSeq;

        /// <summary>
        /// Id of the cycle that OWNS the shared state (<c>_running</c>/<c>_ready</c> and
        /// the event handlers' writes); 0 when none. A cycle that is no longer current may
        /// never write shared state — the S1 clobber (a replaced cycle's <c>finally</c>
        /// resetting the new cycle's <c>_running</c>) dies here.
        /// </summary>
        private long _currentCycleId;

        private bool _running;
        private bool _ready;
        private bool _everReady;
        private bool _deadPeer;
        private bool _gaveUp;
        private DateTimeOffset? _firstFailureAt;
        private string? _cycleFingerprint;

        public ToolIntegrationHost(
            IConfigSource config,
            WatchLogRegistry registry,
            SessionStateSignal signal,
            IRuntimeStatusPublisher status,
            DeviceClientFactory clients,
            WatchCoordinator coordinator,
            IClock? clock = null,
            ILogger<ToolIntegrationHost>? log = null,
            TimeSpan? grace = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _signal = signal ?? throw new ArgumentNullException(nameof(signal));
            _status = status ?? throw new ArgumentNullException(nameof(status));
            _clients = clients ?? throw new ArgumentNullException(nameof(clients));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _clock = clock ?? SystemClock.Instance;
            _log = log ?? NullLogger<ToolIntegrationHost>.Instance;
            _grace = grace ?? Grace;
            _handlers = new ToolHandlers(registry, config, _coordinator.RecallDialogAroundAsync, _clock);
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _signalSub = _signal.Subscribe(OnSessionEvent);
            _config.Changed += OnConfigurationChanged;

            // F20 startup reconciliation: the device-side catalog is brought in line with
            // the current tool set (covers a plugin upgrade mid-session where
            // PlaybackStopped never fired). Network work never blocks server startup.
            CancellationToken background = _lifetime.Token;
            _ = Task.Run(() => ReconcileAsync(background), CancellationToken.None);
            ReportExecutorStatus();
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _config.Changed -= OnConfigurationChanged;
            _signalSub?.Dispose();
            _graceCts?.Cancel();
            StopCycle();
            _lifetime?.Cancel();

            // Await EVERY live cycle (not "the current one"): StopCycle cancelled them
            // all, so each runner is on its way out — this just waits for all of them.
            LiveCycle[] pending;
            lock (_sync)
            {
                pending = _live.ToArray();
            }

            foreach (LiveCycle cycle in pending)
            {
                try
                {
                    await cycle.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "executor cycle failed during shutdown");
                }
            }
        }

        /* ---------------- session / config drivers ---------------- */

        private void OnSessionEvent(SessionStateEvent e)
        {
            switch (e.Activity)
            {
                case SessionActivity.Started:
                case SessionActivity.Resumed:
                    CancelGrace();
                    EvaluateCycle();
                    break;

                case SessionActivity.Stopped:
                    // §2e: the WS survives the 15 s same-series grace; only a TRUE session
                    // end (no other active session) schedules the close.
                    if (_registry.GetActiveSessions().Count == 0)
                    {
                        ScheduleGraceClose();
                    }

                    break;
            }
        }

        private void OnConfigurationChanged(object? sender, EventArgs e)
        {
            PluginConfiguration cfg = _config.Current;
            if (!cfg.IsPaired || !cfg.ToolIntegrationEnabled)
            {
                CancelGrace();
                StopCycle();
                ReportExecutorStatus();
                return;
            }

            if (_running && !string.Equals(CatalogFingerprint(cfg), _cycleFingerprint, StringComparison.Ordinal))
            {
                // Tool set changed at config-save (Q15): the client holds a frozen catalog —
                // restart the cycle so the next connection carries the new declarations.
                StopCycle();
            }

            CancellationToken background = _lifetime?.Token ?? CancellationToken.None;
            _ = Task.Run(() => ReconcileAsync(background), CancellationToken.None);
            EvaluateCycle();
        }

        private void ScheduleGraceClose()
        {
            lock (_sync)
            {
                _graceCts?.Cancel();
                _graceCts = new CancellationTokenSource();
            }

            CancellationToken token;
            lock (_sync)
            {
                token = _graceCts.Token;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(_grace, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return; // resumed or restarted inside the grace — the socket stays open
                }

                if (_registry.GetActiveSessions().Count == 0)
                {
                    StopCycle();
                    ReportExecutorStatus();
                }
            }, CancellationToken.None);
        }

        private void CancelGrace()
        {
            lock (_sync)
            {
                _graceCts?.Cancel();
            }
        }

        private void EvaluateCycle()
        {
            PluginConfiguration cfg = _config.Current;
            if (!cfg.IsPaired || !cfg.ToolIntegrationEnabled)
            {
                StopCycle();
                ReportExecutorStatus();
                return;
            }

            lock (_sync)
            {
                if (_running)
                {
                    return;
                }
            }

            StartCycle(cfg);
        }

        /* ---------------- the connection cycle ---------------- */

        private void StartCycle(PluginConfiguration cfg)
        {
            string integrationId = string.IsNullOrWhiteSpace(cfg.IntegrationId)
                ? Guid.NewGuid().ToString().ToLowerInvariant()
                : cfg.IntegrationId;
            ToolCatalog catalog = ToolHandlers.BuildCatalog(cfg.EnabledTools ?? Array.Empty<string>());
            if (catalog.Tools.Count == 0)
            {
                // Zero enabled tools is a legal config but an ILLEGAL catalog (catalog.mjs:
                // "tools must be a non-empty list" — the device 400s it). Starting a cycle
                // would retry that guaranteed failure on the executor's backoff ladder
                // forever (bug 3 through a different door). Idle instead; the config-save
                // Changed handler restarts the cycle when a tool is checked again.
                _log.LogInformation("executor idle: no enabled tools to register");
                ReportExecutorStatus();
                return;
            }

            DeviceClientSet set;
            try
            {
                set = _clients.Get();
            }
            catch (ArgumentException ex)
            {
                _log.LogWarning(ex, "executor not started — DeviceBaseUrl unusable");
                ReportExecutorStatus();
                return;
            }

            var tracked = new RevisionTrackingToolClient(set.Tools);
            var client = new ToolExecutorClient(
                tracked,
                set.Options,
                integrationId,
                catalog,
                _handlers.HandleAsync,
                credentialProvider: () => set.Options.Credentials);

            List<LiveCycle> stragglers;
            lock (_sync)
            {
                if (_running || _lifetime?.IsCancellationRequested == true)
                {
                    // The claim lives INSIDE this lock: EvaluateCycle's outer check is a
                    // fast path only — a config-save Changed racing a finished-cycle
                    // restart must start exactly one executor client; the loser disposes
                    // its never-started client. A cancelled _lifetime (shutdown racing a
                    // restart delay) is a loser for the same reason: no new cycle after
                    // StopAsync has begun.
                    _ = client.DisposeAsync();
                    return;
                }

                // Mark-and-collect every registry entry not stopped yet. Entries stay in
                // _live until their runner ends, so a later StopCycle (or this claim)
                // must not Cancel/Dispose one twice — CTS.Cancel on a disposed source
                // throws. Under the invariant these are already-cancelled wind-downs or
                // natural-end cycles mid-restart; the cancel below is normally a no-op.
                stragglers = MarkAndCollectStopped();

                long cycleId = ++_cycleSeq;
                _currentCycleId = cycleId;
                _trackedTools = tracked;
                _cycleFingerprint = CatalogFingerprint(cfg);
                _running = true;
                _ready = false;
                _deadPeer = false;

                // A previous cycle's give-up must not survive into this claim: stale
                // _gaveUp suppresses the restart gate before this cycle ever comes
                // online, and stale _firstFailureAt makes the bounded policy expire
                // on the very first failure.
                _gaveUp = false;
                _firstFailureAt = null;

                var cycleCts = CancellationTokenSource.CreateLinkedTokenSource(
                    _lifetime?.Token ?? CancellationToken.None);
                var cycle = new LiveCycle(client, cycleCts);
                _live.Add(cycle);

                // Handlers carry the cycle id: a replaced cycle's last OnlineChanged/
                // Unreachable (RunAsync raises one on EVERY exit) must never write the
                // live cycle's state or drive its reconnect policy.
                Action<bool> onlineHandler = online => OnOnlineChanged(cycleId, online);
                Action<Exception> unreachableHandler = error => OnUnreachable(cycleId, error);
                client.OnlineChanged += onlineHandler;
                client.Unreachable += unreachableHandler;

                CancellationToken token = cycleCts.Token;

                // The task is created INSIDE the claim lock: _live never holds a cycle
                // whose runner (and thus StopAsync's await target) does not exist yet.
                cycle.Task = Task.Run(async () =>
                {
                    try
                    {
                        await client.RunAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning(ex, "executor cycle ended");
                    }
                    finally
                    {
                        client.OnlineChanged -= onlineHandler;
                        client.Unreachable -= unreachableHandler;

                        bool isCurrent;
                        bool restart;
                        lock (_sync)
                        {
                            isCurrent = cycleId == _currentCycleId;
                            if (isCurrent)
                            {
                                // ONLY the owning cycle clears the shared state — a
                                // replaced cycle's finally must never reset the new
                                // cycle's _running (the S1 clobber: disconnected status
                                // over live sockets, then a third client per save).
                                _running = false;
                                _ready = false;
                                _currentCycleId = 0;
                            }

                            restart = isCurrent && !token.IsCancellationRequested && !_gaveUp
                                && _lifetime?.IsCancellationRequested != true;
                        }

                        ReportExecutorStatus();
                        if (restart)
                        {
                            PluginConfiguration current = _config.Current;
                            if (current.IsPaired && current.ToolIntegrationEnabled)
                            {
                                await Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false);
                                EvaluateCycle();
                            }
                        }

                        bool retire;
                        lock (_sync)
                        {
                            // Removal is the LAST registry action the runner takes:
                            // the entry lives until the task truly ends, so
                            // StopCycle's cancel set and StopAsync's await set
                            // always cover it. Marking here (not after removal)
                            // closes the gap where a non-cancelled exit (proof
                            // mismatch) never reaches StopCycle — once removed, no
                            // registry scan can ever find this entry again.
                            retire = TryMarkStopped(cycle);
                            _live.Remove(cycle);
                        }

                        if (retire)
                        {
                            // Fires only when neither StopCycle nor a claim marked the
                            // entry; the Stopped flag is the exactly-once guard, so a
                            // straggler-collected cycle is never double-disposed (CTS
                            // Cancel on a disposed source throws). Outside the lock:
                            // Cancel runs callbacks.
                            Retire(cycle);
                        }
                    }
                }, CancellationToken.None);
            }

            // Restart cleanup + insurance — NOT a no-op: a natural restart (runner
            // finally → EvaluateCycle → StartCycle, no StopCycle anywhere) reaches
            // here with the ending cycle's entry still in _live un-stopped, and this
            // loop is what disposes its CTS + client whenever the claim gets past its
            // early returns (the idle / unusable-URL returns leave that entry to the
            // runner's own retirement). Insurance too: an invariant-broken straggler
            // dies with the claim instead of becoming a second live socket. Cancel
            // runs callbacks, so it stays OUTSIDE the lock.
            foreach (LiveCycle stale in stragglers)
            {
                Retire(stale);
            }

            ReportExecutorStatus();
        }

        private void StopCycle()
        {
            List<LiveCycle> stop;
            lock (_sync)
            {
                // The registry — not "the current cycle" — is the cancel set: whatever
                // StartCycle claimed is here until its runner ends, so no replacement
                // race can hide a live executor from a stop or an unpair (S5's orphan).
                // The Stopped flag makes each entry cancel+dispose exactly once even
                // though entries linger until their runner finishes.
                stop = MarkAndCollectStopped();

                _running = false;
                _ready = false;
                _currentCycleId = 0;
            }

            foreach (LiveCycle cycle in stop)
            {
                Retire(cycle);
            }
        }

        /// <summary>
        /// Exactly-once gate: marks the entry <c>Stopped</c> and reports whether THIS
        /// caller won the right to cancel+dispose it. Guarded by the caller's
        /// <c>_sync</c> — entries linger in <see cref="_live"/> until their runner
        /// ends, so StopCycle, a claim's straggler sweep, and the runner's own
        /// retirement all race for the same entry; <c>CTS.Cancel</c> on a disposed
        /// source throws.
        /// </summary>
        private static bool TryMarkStopped(LiveCycle cycle)
        {
            if (cycle.Stopped)
            {
                return false;
            }

            cycle.Stopped = true;
            return true;
        }

        /// <summary>
        /// Marks-and-collects every registry entry not stopped yet. Call under
        /// <c>_sync</c>; dispose the result outside the lock via <see cref="Retire"/>
        /// (Cancel runs callbacks).
        /// </summary>
        private List<LiveCycle> MarkAndCollectStopped()
        {
            var pending = new List<LiveCycle>();
            foreach (LiveCycle cycle in _live)
            {
                if (TryMarkStopped(cycle))
                {
                    pending.Add(cycle);
                }
            }

            return pending;
        }

        /// <summary>
        /// Cancel → dispose CTS → dispose client for one stopped entry. Call outside
        /// <c>_sync</c> (Cancel runs callbacks), and only for an entry whose
        /// <see cref="TryMarkStopped"/> returned true — that pairing is the
        /// exactly-once guarantee.
        /// </summary>
        private static void Retire(LiveCycle cycle)
        {
            cycle.Cts.Cancel();
            cycle.Cts.Dispose();
            _ = cycle.Client.DisposeAsync();
        }

        private void OnOnlineChanged(long cycleId, bool online)
        {
            bool deadPeer;
            bool gaveUp;
            lock (_sync)
            {
                if (cycleId != _currentCycleId)
                {
                    // A replaced cycle's final OnlineChanged(false) (RunAsync raises one
                    // on EVERY exit) must not stamp _ready/_deadPeer over the live cycle.
                    return;
                }

                if (online)
                {
                    _ready = true;
                    _everReady = true;
                    _deadPeer = false;
                    _gaveUp = false;
                    _firstFailureAt = null;
                    deadPeer = false;
                    gaveUp = false;
                }
                else
                {
                    // A drop AFTER a healthy ready is exactly what dead-peer detection is
                    // for (Q14): the socket died instead of closing cleanly.
                    _ready = false;
                    _deadPeer = _everReady;
                    deadPeer = _deadPeer;
                    gaveUp = _gaveUp;
                }
            }

            ReportExecutorStatus();
            _log.LogInformation("executor online={Online} deadPeer={DeadPeer} gaveUp={GaveUp}", online, deadPeer, gaveUp);
        }

        private void OnUnreachable(long cycleId, Exception error)
        {
            bool cancel;
            bool gaveUp;
            lock (_sync)
            {
                if (cycleId != _currentCycleId)
                {
                    // A replaced cycle's failure must not report errors, mark failures,
                    // or drive the LIVE cycle's reconnect policy (a stale StopCycle here
                    // would tear down the new cycle — the S1 clobber's twin).
                    return;
                }

                _firstFailureAt ??= _clock.UtcNow;
                string policy = _config.Current.ExecutorReconnectPolicy ?? "always";
                if (string.Equals(policy, "never", StringComparison.OrdinalIgnoreCase))
                {
                    cancel = true;
                    gaveUp = _gaveUp;
                }
                else if (string.Equals(policy, "bounded", StringComparison.OrdinalIgnoreCase))
                {
                    TimeSpan limit = TimeSpan.FromMinutes(Math.Max(1, _config.Current.ExecutorReconnectMinutes));
                    cancel = _clock.UtcNow - _firstFailureAt.Value > limit;
                    gaveUp = cancel;
                    _gaveUp = _gaveUp || cancel;
                }
                else
                {
                    cancel = false;
                    gaveUp = _gaveUp;
                }
            }

            _status.ReportLastError(new LastErrorStatusInfo(
                Kind: error is Code27ApiException api ? api.UiErrorKind : "network",
                Message: error.Message,
                At: _clock.UtcNow));

            ReportExecutorStatus();
            if (cancel)
            {
                if (gaveUp)
                {
                    _log.LogWarning("executor gave up reconnecting after {Policy}", _config.Current.ExecutorReconnectPolicy);
                }

                StopCycle();
                ReportExecutorStatus();
            }
        }

        /// <summary>Startup + config-save catalog reconciliation (F20 / Q15): verify, PUT only on drift.</summary>
        private async Task ReconcileAsync(CancellationToken cancellationToken)
        {
            PluginConfiguration cfg = _config.Current;
            if (!cfg.IsPaired || !cfg.ToolIntegrationEnabled || string.IsNullOrWhiteSpace(cfg.IntegrationId))
            {
                return;
            }

            ToolCatalog catalog = ToolHandlers.BuildCatalog(cfg.EnabledTools ?? Array.Empty<string>());
            if (catalog.Tools.Count == 0)
            {
                // Same idle rule as StartCycle: an empty catalog can never be PUT
                // (Validate rejects it locally) — don't pretend to reconcile one.
                _log.LogInformation("tool catalog reconciliation skipped: no enabled tools");
                return;
            }

            try
            {
                DeviceClientSet set = _clients.Get();
                RevisionTrackingToolClient tracked = _trackedTools ?? new RevisionTrackingToolClient(set.Tools);
                long revision = await tracked
                    .EnsureCatalogAsync(cfg.IntegrationId, catalog, null, cancellationToken)
                    .ConfigureAwait(false);
                _log.LogInformation("tool catalog reconciled at revision {Revision}", revision);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                // Device offline at startup: the next session start / config save retries.
                _log.LogWarning(ex, "tool catalog startup reconciliation failed");
            }
        }

        private void ReportExecutorStatus()
        {
            PluginConfiguration cfg = _config.Current;
            // Zero enabled tools idles the executor as "disabled", not "disconnected":
            // no cycle can run (an empty catalog is illegal device-side), so a red
            // "disconnected" row with no error to explain it would be a lie.
            bool enabled = cfg.IsPaired && cfg.ToolIntegrationEnabled
                && ToolHandlers.BuildCatalog(cfg.EnabledTools ?? Array.Empty<string>()).Tools.Count > 0;
            lock (_sync)
            {
                string executor = !enabled
                    ? "disabled"
                    : _running
                        ? (_ready ? "connected" : "connecting")
                        : "disconnected";
                _status.ReportExecutor(executor, _deadPeer, _gaveUp);
            }
        }

        private static string CatalogFingerprint(PluginConfiguration cfg)
            => string.Join('|', cfg.ToolIntegrationEnabled, string.Join(',', cfg.EnabledTools ?? Array.Empty<string>()));

        public void Dispose()
        {
            StopCycle();
            _lifetime?.Dispose();
        }

        /// <summary>
        /// One claimed executor cycle: its client, its cancellation source, and its
        /// runner task. Added to <see cref="_live"/> inside the claim lock (before the
        /// runner exists) and removed as the runner's LAST step, so StopCycle's cancel
        /// set and StopAsync's await set always cover every cycle that ever existed —
        /// an executor surviving a restart or an unpair is structurally impossible.
        /// <c>Stopped</c> (guarded by the host's <c>_sync</c>) marks cancel+dispose done:
        /// entries linger after a stop, and <c>CTS.Cancel</c> on a disposed source throws.
        /// </summary>
        private sealed class LiveCycle
        {
            public LiveCycle(ToolExecutorClient client, CancellationTokenSource cts)
            {
                Client = client;
                Cts = cts;
            }

            public ToolExecutorClient Client { get; }

            public CancellationTokenSource Cts { get; }

            /// <summary>The runner task — assigned under the claim lock, before any observer can see the entry.</summary>
            public Task Task { get; set; } = Task.CompletedTask;

            /// <summary>Cancelled + disposed exactly once; guarded by ToolIntegrationHost._sync.</summary>
            public bool Stopped { get; set; }
        }

        /// <summary>
        /// Injects the host's known catalog revision when the caller passes null, so
        /// ToolExecutorClient's first cycle does a verify-before-write instead of a blind
        /// re-PUT (Q14: "never blindly re-PUT" — the frozen client starts its revision
        /// tracking at null and cannot be pre-seeded).
        /// </summary>
        private sealed class RevisionTrackingToolClient : IToolIntegrationClient
        {
            private readonly IToolIntegrationClient _inner;
            private readonly object _sync = new();
            private long? _known;

            public RevisionTrackingToolClient(IToolIntegrationClient inner) => _inner = inner;

            public Task<ToolCatalogRevision> GetCatalogRevisionAsync(string integrationId, CancellationToken cancellationToken = default)
                => _inner.GetCatalogRevisionAsync(integrationId, cancellationToken);

            public async Task<long> RegisterCatalogAsync(string integrationId, ToolCatalog catalog, long expectedRevision, CancellationToken cancellationToken = default)
            {
                long revision = await _inner.RegisterCatalogAsync(integrationId, catalog, expectedRevision, cancellationToken).ConfigureAwait(false);
                lock (_sync)
                {
                    _known = revision;
                }

                return revision;
            }

            public async Task<long> EnsureCatalogAsync(string integrationId, ToolCatalog catalog, long? lastWrittenRevision, CancellationToken cancellationToken = default)
            {
                long? effective;
                lock (_sync)
                {
                    effective = lastWrittenRevision ?? _known;
                }

                long revision = await _inner.EnsureCatalogAsync(integrationId, catalog, effective, cancellationToken).ConfigureAwait(false);
                lock (_sync)
                {
                    _known = revision;
                }

                return revision;
            }

            public async Task DeleteCatalogAsync(string integrationId, CancellationToken cancellationToken = default)
            {
                await _inner.DeleteCatalogAsync(integrationId, cancellationToken).ConfigureAwait(false);
                lock (_sync)
                {
                    _known = null;
                }
            }
        }
    }
}
