using Codie.Code27;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Reactions;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using Codie.Companion.Core.Reactions;
using Codie.Companion.Core.Status;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Codie.Companion.Core.Playback
{
    /// <summary>Per-session coordinator phase (WAVE3-SPEC §1.4 state machine).</summary>
    public enum SessionPhase
    {
        /// <summary>No playback for this session.</summary>
        Idle = 0,

        /// <summary>Playing — cadence ticks drive reactions and the context feed.</summary>
        Watching,

        /// <summary>Paused — ticks stop, the feed is cleared (F15); resume is event-driven.</summary>
        Suspended,
    }

    /// <summary>
    /// The WatchCoordinator (WAVE3-SPEC §1.4 / §2): ONE global cadence loop (never
    /// one-per-session — §2a), the Idle → Watching → Suspended → Idle state machine, and
    /// the one-tick-one-extraction rule (§2c): the reaction, the context feed and the
    /// watch-log moment all consume the same <see cref="FrameGrab"/>. Config is re-mapped
    /// to an options snapshot at the START of every tick — a ConfigurationChanged save
    /// applies to the next tick, never mid-tick (§2f).
    /// </summary>
    public sealed class WatchCoordinator : IHostedService, IDisposable
    {
        /// <summary>Loop wake-up while a session is active (cheap in-memory work only).</summary>
        private static readonly TimeSpan ActiveTickInterval = TimeSpan.FromSeconds(1);

        /// <summary>Loop wake-up when nothing is playing.</summary>
        private static readonly TimeSpan IdleTickInterval = TimeSpan.FromSeconds(5);

        private readonly WatchLogRegistry _registry;
        private readonly SessionStateSignal _signal;
        private readonly IRuntimeStatusPublisher _status;
        private readonly IConfigSource _config;
        private readonly ISubtitleWindowProvider _subtitles;
        private readonly IFrameExtractor _frames;
        private readonly IReactionSink _sink;
        private readonly IConversationContextFeed _feed;
        private readonly IDeviceGate _gate;
        private readonly ICadencePolicy _cadence;
        private readonly IClock _clock;
        private readonly string _diagnosticPrompt;
        private readonly DevicePairingService? _pairing;
        private readonly DeviceClientFactory _clientFactory;
        private readonly TurnLock _turnLock;
        private readonly ILogger<WatchCoordinator> _log;

        private readonly object _sync = new();
        private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
        private DateTimeOffset _nextFeedAtUtc = DateTimeOffset.MinValue;
        private CancellationTokenSource? _lifetime;
        private Task? _loop;

        /// <param name="diagnosticPrompt">The text-only TestReaction diagnostic (no-playback
        /// path) — REQUIRED so no host-branded string lives in Core (PLEX-ARCHITECTURE §3.2).
        /// The Jellyfin host passes its own exact sentence; the Plex host passes the
        /// ratified Plex one. The engine path never uses it.</param>
        public WatchCoordinator(
            WatchLogRegistry registry,
            SessionStateSignal signal,
            IRuntimeStatusPublisher status,
            IConfigSource config,
            ISubtitleWindowProvider subtitles,
            IFrameExtractor frames,
            IReactionSink sink,
            IConversationContextFeed feed,
            IDeviceGate gate,
            ICadencePolicy cadence,
            string diagnosticPrompt,
            TurnLock turnLock,
            DeviceClientFactory clientFactory,
            IClock? clock = null,
            DevicePairingService? pairing = null,
            ILogger<WatchCoordinator>? log = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _signal = signal ?? throw new ArgumentNullException(nameof(signal));
            _status = status ?? throw new ArgumentNullException(nameof(status));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _subtitles = subtitles ?? throw new ArgumentNullException(nameof(subtitles));
            _frames = frames ?? throw new ArgumentNullException(nameof(frames));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _feed = feed ?? throw new ArgumentNullException(nameof(feed));
            _gate = gate ?? throw new ArgumentNullException(nameof(gate));
            _cadence = cadence ?? throw new ArgumentNullException(nameof(cadence));
            _diagnosticPrompt = string.IsNullOrWhiteSpace(diagnosticPrompt)
                ? throw new ArgumentException("diagnostic prompt is required", nameof(diagnosticPrompt))
                : diagnosticPrompt;
            _turnLock = turnLock ?? throw new ArgumentNullException(nameof(turnLock));
            _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
            _clock = clock ?? SystemClock.Instance;
            _pairing = pairing;
            _log = log ?? NullLogger<WatchCoordinator>.Instance;
        }

        private sealed class Track
        {
            public required string SessionId { get; init; }

            public required string UserId { get; init; }

            public string? UserName { get; init; }

            /// <summary>Every collection-folder ("library") id the item lives in, "N" format
            /// (VirtualFolderInfo.ItemId) — the gate is any-of over this set. Mutable: a
            /// same-session item change must refresh it, or the per-tick recheck keeps
            /// gating on a PREVIOUS item's libraries (the two gate sites must never
            /// disagree about what the session is).</summary>
            public IReadOnlyCollection<string> LibraryIds { get; set; } = Array.Empty<string>();

            /// <summary>Observer-computed item-type string ("Movies"/"Episodes"/…) — the
            /// item-type gate's input at start AND on every tick recheck. Refreshed on a
            /// same-session item change for the same reason <see cref="LibraryIds"/> is.</summary>
            public string ItemType { get; set; } = string.Empty;

            public Codie.Companion.Reactions.MediaItemInfo ItemInfo { get; set; } = null!;

            /// <summary>Observer-resolved media source; null ⇒ frame-less (FrameUnavailable ⇒ silence).</summary>
            public MediaSourceRef? Source { get; set; }

            public TimeSpan Position { get; set; }

            public SessionPhase Phase { get; set; } = SessionPhase.Idle;
        }

        /* ---------------- playback events (from the host observer) ---------------- */

        /// <summary>
        /// The ONE shared observer contract (PLEX-ARCHITECTURE §3.1): the host observer
        /// maps its native playback event onto these values BEFORE the call — item identity
        /// (<paramref name="item"/>), item type (<paramref name="itemType"/>), the captured
        /// library set, and the ALREADY-RESOLVED media source (<paramref name="source"/>).
        /// A null source never drops the session: reactions skip frame capture (silence),
        /// the feed and the watch-log keep ticking.
        /// </summary>
        public void OnPlaybackStart(
            Codie.Companion.Reactions.MediaItemInfo item,
            string itemType,
            IReadOnlyCollection<string>? libraryIds,
            string sessionId,
            string userId,
            string? userName,
            MediaSourceRef? source,
            TimeSpan position)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (string.IsNullOrEmpty(sessionId))
            {
                return;
            }

            OptionSnapshot snapshot = Snapshot();
            if (!snapshot.Filter_.UserMatches(userId)
                || !snapshot.Filter_.ItemTypeMatches(itemType)
                || !snapshot.Filter_.LibraryMatches(libraryIds))
            {
                // Not an enabled user / library / item type — this session is invisible
                // to Codie. A same-session RE-start that fails the gate must also END any
                // track the session already holds (the FULL stop transition — registry
                // end + signal, never a half-end): the gate speaks for the CURRENT item,
                // and an invisible item must not inherit the previous item's reactions
                // (wrong-media comments). No track (a first start) → no-op inside.
                OnPlaybackStop(sessionId, position);
                return;
            }

            DateTimeOffset now = _clock.UtcNow;
            Track track;
            bool firstBegin;
            lock (_sync)
            {
                if (!_tracks.TryGetValue(sessionId, out track!))
                {
                    track = new Track
                    {
                        SessionId = sessionId,
                        UserId = userId,
                        UserName = userName,
                    };
                    _tracks[sessionId] = track;
                }

                track.ItemType = itemType;
                track.ItemInfo = item;
                track.Source = source;
                track.Position = position;
                // Defensive copy (the track outlives the event's capture list), REFRESHED
                // on every start: after a same-session item change the per-tick recheck
                // must gate on the CURRENT item's libraries — never item N-1's.
                track.LibraryIds = libraryIds?.ToArray() ?? Array.Empty<string>();
                firstBegin = track.Phase == SessionPhase.Idle;
                track.Phase = SessionPhase.Watching;
            }

            _registry.TryBeginSession(new WatchSessionInfo
            {
                SessionId = sessionId,
                UserId = userId,
                UserName = userName,
                Item = item,
            }, now);

            if (firstBegin)
            {
                // First refresh lands on the first tick: the Codie gets sight immediately,
                // not after the first ambient reaction (F19).
                _nextFeedAtUtc = now;
                _signal.Publish(new SessionStateEvent(
                    SessionActivity.Started, sessionId, userId, userName, item, position));
                PrewarmSubtitles(track);
            }
        }

        public void OnPlaybackProgress(string sessionId, TimeSpan position, bool isPaused)
        {
            SessionStateEvent? pending = null;
            lock (_sync)
            {
                if (!_tracks.TryGetValue(sessionId, out Track? track))
                {
                    return; // unknown session — a PlaybackStart (or the observer's first-progress recovery) decides; never invent state here
                }

                track.Position = position;
                if (isPaused && track.Phase == SessionPhase.Watching)
                {
                    track.Phase = SessionPhase.Suspended;
                    pending = new SessionStateEvent(
                        SessionActivity.Paused, track.SessionId, track.UserId, track.UserName, track.ItemInfo, position);
                }
                else if (!isPaused && track.Phase == SessionPhase.Suspended)
                {
                    track.Phase = SessionPhase.Watching;
                    pending = new SessionStateEvent(
                        SessionActivity.Resumed, track.SessionId, track.UserId, track.UserName, track.ItemInfo, position);
                }
            }

            // Published OUTSIDE the coordinator lock: subscribers do real work (feed DELETE,
            // executor grace) and must never run it under the state lock.
            if (pending is not null)
            {
                _signal.Publish(pending);
            }
        }

        /// <summary>Observability seam for tests/status: the tracked phase, null when unknown.</summary>
        public SessionPhase? GetPhase(string sessionId)
        {
            lock (_sync)
            {
                return _tracks.TryGetValue(sessionId, out Track? track) ? track.Phase : null;
            }
        }

        public void OnPlaybackStop(string sessionId, TimeSpan position)
        {
            Track? track;
            lock (_sync)
            {
                if (!_tracks.TryGetValue(sessionId, out track))
                {
                    return;
                }

                _tracks.Remove(sessionId);
            }

            // End FIRST so consumers (executor grace, feed, memory cards) see the registry
            // without this session; the 15 s series hold lives inside the registry/log (Q5).
            _registry.EndSession(sessionId, _clock.UtcNow);
            _signal.Publish(new SessionStateEvent(
                SessionActivity.Stopped, sessionId, track.UserId, track.UserName, track.ItemInfo, position));

            if (_registry.GetActiveSessions().Count == 0)
            {
                _status.ReportNowWatching(null);
            }
        }

        /* ---------------- the single cadence loop ---------------- */

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _loop = Task.Run(() => LoopAsync(_lifetime.Token), CancellationToken.None);
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _lifetime?.Cancel();
            if (_loop is not null)
            {
                try
                {
                    await _loop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private async Task LoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                bool active;
                lock (_sync)
                {
                    active = _tracks.Count > 0;
                }

                try
                {
                    await RunTickAsync(_clock.UtcNow, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // NFR: one bad tick must never take the host down (fail-silent to playback).
                    _log.LogError(ex, "cadence tick failed");
                }

                try
                {
                    await Task.Delay(active ? ActiveTickInterval : IdleTickInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// ONE cadence-loop iteration for the reaction-owner session (§2a first-wins).
        /// Public so tests can drive ticks deterministically without the background loop.
        /// </summary>
        public async Task RunTickAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            string? owner = _registry.GetReactionOwner();
            if (owner is null)
            {
                return;
            }

            Track? track;
            lock (_sync)
            {
                _tracks.TryGetValue(owner, out track);
            }

            if (track is null)
            {
                return;
            }

            ReportNowWatching(track);

            if (track.Phase != SessionPhase.Watching)
            {
                return; // suspended (paused) or idle: resume is event-driven, never tick-driven (F15)
            }

            // §2f: options are re-mapped from the CURRENT configuration at tick start —
            // ConfigurationChanged takes effect on this snapshot, never mid-tick. The
            // recheck mirrors the START gate (user → item type → library) plus the
            // tick-only schedule: a mid-watch un-pick of ANY of them stops reactions on
            // the next tick (FIX-1011 R5 — empty EnabledUsers = react to NOTHING until
            // picked). NowWatching keeps reporting through gate-blocked ticks (F19:
            // sight ≠ speech) — only the reaction path stops.
            OptionSnapshot snapshot = Snapshot();
            if (!snapshot.Filter_.UserMatches(track.UserId)
                || !snapshot.Filter_.ItemTypeMatches(track.ItemType)
                || !snapshot.Filter_.LibraryMatches(track.LibraryIds)
                || !snapshot.Filter_.ScheduleMatches(now))
            {
                return;
            }

            TimeSpan position = track.Position;
            MediaSourceRef? source = track.Source;
            Codie.Companion.Reactions.MediaItemInfo item = track.ItemInfo;

            IWatchLog? log = _registry.GetReactionOwnerLog(now);
            if (log is null)
            {
                return;
            }

            log.RecordPosition(position, now);

            // Sight ≠ speech (F19): the position record and the feed keep ticking when the
            // master toggle is off (AmbientEnabled) or F18 gates this device — only the
            // reaction (engine → decision → submit) is skipped. TestReaction is a
            // separate path and never lands here.
            TickFrameSource? frameSource = null;
            if (snapshot.Config.AmbientEnabled && _status.Snapshot().Gate != "firmware-too-old")
            {
                DialogWindow? window = null;
                if (snapshot.Config.IncludeSubtitleContext && source is not null)
                {
                    try
                    {
                        SubtitleWindow raw = await _subtitles
                            .GetWindowAsync(source, position, snapshot.Subtitles, cancellationToken)
                            .ConfigureAwait(false);
                        // Q18 boundary conversion (§0b) — only Ok becomes dialog; failures are
                        // frame-only with a logged warning (ReactionSinkImpl.ToDialogWindow).
                        window = ReactionSinkImpl.ToDialogWindow(raw, new CaptureLoggerAdapter(_log));
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning(ex, "subtitle window failed — tick continues frame-only");
                    }
                }

                frameSource = new TickFrameSource(source, snapshot.Frame, _frames, position, _log);
                var engine = new ReactionEngine(
                    _cadence,
                    new FilterPipeline(snapshot.Filter),
                    new PromptBuilder(new PromptOptions { StyleHints = EmptyToNull(snapshot.Config.ReactionStyleHints) }),
                    log,
                    _gate,
                    frameSource,
                    _clock,
                    snapshot.Engine);

                PlaybackSignal signal = new()
                {
                    SessionId = track.SessionId,
                    UserId = track.UserId,
                    UserName = track.UserName,
                    Item = item,
                    Position = position,
                    State = PlaybackState.Playing,
                };

                ReactionDecision decision = await engine
                    .DecideAsync(new ReactionInput { Signal = signal, Trigger = TriggerKind.AmbientTick, Window = window }, cancellationToken)
                    .ConfigureAwait(false);

                if (decision.Request is not null)
                {
                    ReactionRequest request = decision.Request;

                    // Device turn admission (§2d): ambient NEVER queues — losing the slot after
                    // the gate check drops this frame (never resent; the next due tick
                    // re-captures) and the cadence stays due, so the next tick retries.
                    if (!_turnLock.TryAcquireAmbient(out IDisposable? ambientLease))
                    {
                        _log.LogDebug("ambient turn dropped — device slot busy (F9/Q4)");
                    }
                    else
                    {
                        using (ambientLease)
                        {
                            _status.ReportLastReaction(new LastReactionStatusInfo(now, null, "pending"));
                            ReactionOutcome outcome = await _sink.SubmitAsync(request, cancellationToken).ConfigureAwait(false);
                            engine.RecordOutcome(request, outcome);
                            _status.ReportLastReaction(new LastReactionStatusInfo(
                                At: now,
                                Text: outcome.AssistantText,
                                TurnState: outcome.IsSuccess ? "done" : "failed"));
                        }
                    }
                }
            }

            // One tick = ONE extraction attempt (§2c): when the engine ran, the feed
            // reuses its grab; a reaction-less tick (toggle off, F18, cadence not due)
            // pulls the frame itself only when the feed refresh is due. Feed skips its
            // PUT when the grab fails (TTL backstop).
            if (snapshot.FeedEnabled && frameSource is not null && frameSource.HasFrame)
            {
                await FeedPutAsync(frameSource.Frame!, snapshot, track, now, cancellationToken).ConfigureAwait(false);
            }
            else if (snapshot.FeedEnabled && now >= _nextFeedAtUtc)
            {
                frameSource ??= new TickFrameSource(source, snapshot.Frame, _frames, position, _log);
                FrameGrab? grab = await frameSource.EnsureFrameAsync(cancellationToken).ConfigureAwait(false);
                if (grab is not null)
                {
                    await FeedPutAsync(grab, snapshot, track, now, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // Attempted (or no source): back off by the refresh interval so a dead
                    // ffmpeg or missing path cannot be hammered every tick (TTL is the backstop).
                    _nextFeedAtUtc = now + snapshot.FeedInterval;
                }
            }
        }

        private async Task FeedPutAsync(
            FrameGrab grab,
            OptionSnapshot snapshot,
            Track track,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            try
            {
                await _feed.PutAsync(grab, NowPlayingLine(track), snapshot.FeedTtlMs, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // TTL is the backstop (F19): a failed PUT is logged, never fatal.
                _log.LogWarning(ex, "context feed PUT failed — TTL keeps the context fresh");
            }
            finally
            {
                _nextFeedAtUtc = now + snapshot.FeedInterval;
            }
        }

        private void ReportNowWatching(Track track)
        {
            List<Track> active;
            lock (_sync)
            {
                active = _tracks.Values.Where(t => t.Phase != SessionPhase.Idle).ToList();
            }

            IReadOnlyList<string> ownerFirst = _registry.GetActiveSessions();
            Track display = active.FirstOrDefault(t => ownerFirst.Count > 0 && t.SessionId == ownerFirst[0]) ?? track;

            var names = active
                .Select(t => t.UserName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            string? users = names.Count switch
            {
                0 => null,
                1 => names[0],
                _ => $"{names[0]} +{names.Count - 1}",
            };

            int comments = 0;
            IWatchLog? log = _registry.GetLog(display.SessionId);
            if (log is not null)
            {
                comments = log.LatestReactions(1_000).Count;
            }

            _status.ReportNowWatching(new NowWatchingStatusInfo(
                Title: display.ItemInfo.Title,
                Year: display.ItemInfo.Year,
                Users: users,
                Count: comments));
        }

        private void PrewarmSubtitles(Track track)
        {
            if (track.Source is null)
            {
                return;
            }

            // Populate the external/embedded subtitle caches before the first TestReaction
            // (so the diagnostic request path never triggers a first-ever ffmpeg extraction).
            MediaSourceRef source = track.Source;
            TimeSpan position = track.Position;
            OptionSnapshot snapshot = Snapshot();
            _ = Task.Run(async () =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await _subtitles.GetWindowAsync(source, position, snapshot.Subtitles, cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.LogDebug(ex, "subtitle pre-warm failed");
                }
            }, CancellationToken.None);
        }

        /* ---------------- diagnostic (TestReaction) ---------------- */

        /// <summary>
        /// <c>recall_dialog(at_seconds)</c> supply (F4): subtitle lines around a timestamp
        /// from the reaction-owner session's media source — the full parsed cue cache,
        /// beyond the rolling log's look-back window.
        /// </summary>
        public async Task<IReadOnlyList<DialogLine>> RecallDialogAroundAsync(TimeSpan at, CancellationToken cancellationToken)
        {
            string? owner = _registry.GetReactionOwner();
            Track? track;
            lock (_sync)
            {
                track = owner is null ? null : (_tracks.TryGetValue(owner, out Track? t) ? t : null);
            }

            if (track?.Source is null)
            {
                return Array.Empty<DialogLine>();
            }

            OptionSnapshot snapshot = Snapshot();
            try
            {
                SubtitleWindow raw = await _subtitles
                    .GetWindowAsync(track.Source, at, snapshot.Subtitles, cancellationToken)
                    .ConfigureAwait(false);
                if (raw.Status != SubtitleWindowStatus.Ok)
                {
                    return Array.Empty<DialogLine>();
                }

                return raw.Lines
                    .Select(line => new DialogLine { Start = line.Start, End = line.End, Text = line.Text })
                    .ToList();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "recall_dialog window failed");
                return Array.Empty<DialogLine>();
            }
        }

        /// <summary>Immediate verdict of a TestReaction attempt (§0b): accepted → async lastTest; rejected → non-2xx errKind.</summary>
        public sealed record TestVerdict(bool Accepted, string? ErrKind);

        /// <summary>
        /// Starts a diagnostic turn. Local, cheap pre-checks reject IMMEDIATELY (non-2xx
        /// { errKind } — §0b: a 200-with-error would hang the UI's pending state until the
        /// 180 s deadline); everything slow (frame grab, device turn, FIFO wait) runs on a
        /// background task that lands in <c>Status.lastTest</c>.
        /// </summary>
        public async Task<TestVerdict> StartTestReactionAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            CodieSettings cfg = _config.Current;
            if (!cfg.IsPaired || string.IsNullOrWhiteSpace(cfg.DeviceBaseUrl))
            {
                return new TestVerdict(false, "other");
            }

            StatusSnapshot status = _status.Snapshot();
            if (!status.Reachable)
            {
                return new TestVerdict(false, "network");
            }

            if (status.Gate == "firmware-too-old")
            {
                return new TestVerdict(false, "other"); // F18: a gated device rejects the turn anyway
            }

            OptionSnapshot snapshot = Snapshot();
            _status.ReportLastTest(new LastTestStatusInfo(now, "pending", null, null));

            Track? track;
            string? owner = _registry.GetReactionOwner();
            lock (_sync)
            {
                track = owner is null ? null : (_tracks.TryGetValue(owner, out Track? t) ? t : null);
            }

            if (track is null || track.Phase == SessionPhase.Idle)
            {
                // No playback: a text-only diagnostic turn (no frame exists to send).
                CancellationToken background = BackgroundToken;
                _ = Task.Run(() => RunTextDiagnosticAsync(snapshot, background), CancellationToken.None);
                return new TestVerdict(true, null);
            }

            // Active playback: run the real engine path (OnDemand trigger bypasses cadence).
            try
            {
                DialogWindow? window = null;
                if (snapshot.Config.IncludeSubtitleContext && track.Source is not null)
                {
                    SubtitleWindow raw = await _subtitles
                        .GetWindowAsync(track.Source, track.Position, snapshot.Subtitles, cancellationToken)
                        .ConfigureAwait(false);
                    window = ReactionSinkImpl.ToDialogWindow(raw, new CaptureLoggerAdapter(_log));
                }

                IWatchLog? log = _registry.GetReactionOwnerLog(now);
                if (log is null)
                {
                    _status.ReportLastTest(new LastTestStatusInfo(now, "failed", null, "other"));
                    return new TestVerdict(false, "other");
                }

                var frameSource = new TickFrameSource(track.Source, snapshot.Frame, _frames, track.Position, _log);
                var engine = new ReactionEngine(
                    _cadence,
                    new FilterPipeline(snapshot.Filter),
                    new PromptBuilder(new PromptOptions { StyleHints = EmptyToNull(snapshot.Config.ReactionStyleHints) }),
                    log,
                    _gate,
                    frameSource,
                    _clock,
                    snapshot.Engine);

                PlaybackSignal signal = new()
                {
                    SessionId = track.SessionId,
                    UserId = track.UserId,
                    UserName = track.UserName,
                    Item = track.ItemInfo,
                    Position = track.Position,
                    State = PlaybackState.Playing,
                };

                ReactionDecision decision = await engine
                    .DecideAsync(new ReactionInput { Signal = signal, Trigger = TriggerKind.OnDemand, Window = window }, cancellationToken)
                    .ConfigureAwait(false);

                if (decision.Request is null)
                {
                    string errKind = MapSkip(decision.SkipReason);
                    _status.ReportLastTest(new LastTestStatusInfo(now, "failed", null, errKind));
                    return new TestVerdict(false, errKind);
                }

                ReactionRequest request = decision.Request;
                CancellationToken background = BackgroundToken;
                _ = Task.Run(() => RunEngineDiagnosticAsync(engine, request, snapshot, background), CancellationToken.None);
                return new TestVerdict(true, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Anything unexpected is an immediate rejection with a JSON errKind — the
                // UI must never see problem-details (§0b).
                _log.LogWarning(ex, "diagnostic pre-check failed");
                _status.ReportLastTest(new LastTestStatusInfo(now, "failed", null, "other"));
                return new TestVerdict(false, "other");
            }
        }

        private static string MapSkip(ReactionSkipReason reason) => reason switch
        {
            ReactionSkipReason.DeviceUnavailable => "network",
            ReactionSkipReason.DeviceBusy => "device-busy",
            ReactionSkipReason.FrameUnavailable => "ffmpeg",
            _ => "other",
        };

        private async Task RunEngineDiagnosticAsync(
            ReactionEngine engine,
            ReactionRequest request,
            OptionSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            DateTimeOffset now = _clock.UtcNow;
            try
            {
                using IDisposable? lease = await _turnLock
                    .AcquireDiagnosticAsync(Code27TurnTimeout, cancellationToken)
                    .ConfigureAwait(false);
                if (lease is null)
                {
                    // The device slot never freed inside the turn budget — busy, not failed.
                    _status.ReportLastTest(new LastTestStatusInfo(now, "busy", null, null));
                    return;
                }

                ReactionOutcome outcome = await _sink.SubmitAsync(request, cancellationToken).ConfigureAwait(false);
                engine.RecordOutcome(request, outcome);
                ReportTerminal(outcome, now, request);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "diagnostic turn failed");
                _status.ReportLastError(new LastErrorStatusInfo("other", ex.Message, _clock.UtcNow));
                _status.ReportLastTest(new LastTestStatusInfo(_clock.UtcNow, "failed", null, "other"));
            }
        }

        private async Task RunTextDiagnosticAsync(OptionSnapshot snapshot, CancellationToken cancellationToken)
        {
            DateTimeOffset now = _clock.UtcNow;
            try
            {
                using IDisposable? lease = await _turnLock
                    .AcquireDiagnosticAsync(Code27TurnTimeout, cancellationToken)
                    .ConfigureAwait(false);
                if (lease is null)
                {
                    _status.ReportLastTest(new LastTestStatusInfo(now, "busy", null, null));
                    return;
                }

                DeviceClientSet set = _clientFactory.Get();
                SlotInfo slot = await set.Client.GetSlotAsync(cancellationToken).ConfigureAwait(false);
                var turn = new ChatTurnRequest
                {
                    RequestId = Guid.NewGuid(),
                    Slot = slot.SlotNumber,
                    Input = new TextChatInput(_diagnosticPrompt),
                    Output = SpeechOutput.Device,
                    Interrupt = snapshot.Engine.DiagnosticInterrupt,
                    Retention = snapshot.Engine.DiagnosticRetention switch
                    {
                        ReactionRetention.Chat => TurnRetention.Chat,
                        ReactionRetention.Full => TurnRetention.Full,
                        _ => TurnRetention.None,
                    },
                    Tools = snapshot.Engine.Tools == ReactionTools.All
                        ? TurnTools.All
                        : TurnTools.None,
                };
                turn.Validate();
                ChatTurnSnapshot submitted =
                    await set.Client.SubmitChatTurnAsync(turn, cancellationToken).ConfigureAwait(false);
                ChatTurnSnapshot final = await set.Client.WaitForTurnAsync(
                    submitted.TurnId,
                    timeout: Code27Client.DefaultTurnTimeout,
                    pollInterval: Code27Client.DefaultPollInterval,
                    cancellationToken).ConfigureAwait(false);
                ReportTerminal(final, now, requestId: null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Code27ApiException ex)
            {
                ClockSkewInference.Record(ex, _clock.UtcNow, _status);
                string errKind = Code27ErrorClassifier.ToUiErrorKind(ex.Kind, ex.DeviceErrorCode);
                _status.ReportLastError(new LastErrorStatusInfo(errKind, ex.Message, _clock.UtcNow));
                _status.ReportLastTest(new LastTestStatusInfo(_clock.UtcNow, "failed", null, errKind));
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "text diagnostic failed");
                _status.ReportLastTest(new LastTestStatusInfo(_clock.UtcNow, "failed", null, "other"));
            }
        }

        private static readonly TimeSpan Code27TurnTimeout = TimeSpan.FromMilliseconds(180_000);

        private void ReportTerminal(ChatTurnSnapshot snapshot, DateTimeOffset now, Guid? requestId)
        {
            if (snapshot.State == TurnState.Completed)
            {
                _status.ReportLastTest(new LastTestStatusInfo(now, "success", snapshot.AssistantText, null));
                if (requestId is not null)
                {
                    _status.ReportLastReaction(new LastReactionStatusInfo(now, snapshot.AssistantText, "done"));
                }

                return;
            }

            if (snapshot.State is TurnState.Failed or TurnState.Cancelled)
            {
                var kind = Code27ErrorClassifier.Classify(null, snapshot.Error?.Code);
                string errKind = Code27ErrorClassifier.ToUiErrorKind(kind, snapshot.Error?.Code);
                _status.ReportLastError(new LastErrorStatusInfo(errKind, snapshot.Error?.Message ?? "turn failed", now));
                _status.ReportLastTest(new LastTestStatusInfo(now, "failed", null, errKind));
                if (requestId is not null)
                {
                    _status.ReportLastReaction(new LastReactionStatusInfo(now, null, "failed"));
                }

                return;
            }

            // Non-terminal at the 180 s cap: treated as heard, never resent (§3.1).
            _status.ReportLastTest(new LastTestStatusInfo(now, "timeout", null, null));
            if (requestId is not null)
            {
                _status.ReportLastReaction(new LastReactionStatusInfo(now, snapshot.AssistantText, "done"));
            }
        }

        private void ReportTerminal(ReactionOutcome outcome, DateTimeOffset now, ReactionRequest request)
        {
            if (outcome.IsSuccess)
            {
                _status.ReportLastTest(new LastTestStatusInfo(
                    now,
                    outcome.State == ReactionTurnState.TimedOut ? "timeout" : "success",
                    outcome.AssistantText,
                    null));
                _status.ReportLastReaction(new LastReactionStatusInfo(now, outcome.AssistantText, "done"));
                return;
            }

            string errKind = outcome.State == ReactionTurnState.Busy
                ? "device-busy"
                : Code27ErrorClassifier.ToUiErrorKind(
                    Code27ErrorClassifier.Classify(null, outcome.ErrorCode),
                    outcome.ErrorCode);
            _status.ReportLastError(new LastErrorStatusInfo(
                errKind,
                FirstNonEmpty(outcome.ErrorMessage, outcome.ErrorCode) ?? "turn failed",
                now));
            _status.ReportLastTest(new LastTestStatusInfo(now, "failed", null, errKind));
            _status.ReportLastReaction(new LastReactionStatusInfo(now, null, "failed"));
        }

        /* ---------------- helpers ---------------- */

        private OptionSnapshot Snapshot()
            => OptionSnapshot.From(_config.Current, _pairing?.LastAiLanguage ?? "en");

        private static string NowPlayingLine(Track track)
        {
            Codie.Companion.Reactions.MediaItemInfo item = track.ItemInfo;
            if (item.SeriesTitle is not null && item.Season is not null && item.Episode is not null)
            {
                return $"Now playing: {item.SeriesTitle} S{item.Season:00}E{item.Episode:00} — {item.Title}";
            }

            return item.Year is int year ? $"Now playing: {item.Title} ({year})" : $"Now playing: {item.Title}";
        }

        private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

        private static string? FirstNonEmpty(string? first, string? second)
            => string.IsNullOrWhiteSpace(first) ? (string.IsNullOrWhiteSpace(second) ? null : second) : first;

        public void Dispose() => _lifetime?.Dispose();

        /// <summary>Background work (diagnostic turns) rides the hosted lifetime, never the HTTP request token.</summary>
        private CancellationToken BackgroundToken => _lifetime?.Token ?? CancellationToken.None;

        /// <summary>
        /// One-tick frame memo (§2c): the engine's IReactionFrameSource and the feed's
        /// frame supply share ONE extraction attempt per tick — double extraction would be
        /// a contention bug against Capture's 1-concurrent-grab cap, not an optimization.
        /// </summary>
        private sealed class TickFrameSource : IReactionFrameSource
        {
            private readonly MediaSourceRef? _source;
            private readonly FrameOptions _options;
            private readonly IFrameExtractor _extractor;
            private readonly TimeSpan _position;
            private readonly ILogger _log;
            private FrameGrab? _frame;
            private bool _attempted;

            public TickFrameSource(
                MediaSourceRef? source,
                FrameOptions options,
                IFrameExtractor extractor,
                TimeSpan position,
                ILogger log)
            {
                _source = source;
                _options = options;
                _extractor = extractor;
                _position = position;
                _log = log;
            }

            public FrameGrab? Frame => _frame;

            public bool HasFrame => _frame is not null;

            public async Task<ReactionFrame> ExtractAsync(TimeSpan position, CancellationToken cancellationToken)
            {
                if (_frame is not null)
                {
                    return ReactionSinkImpl.ToReactionFrame(_frame);
                }

                if (_source is null)
                {
                    throw new InvalidOperationException("no media source for this playback session");
                }

                _attempted = true;
                _frame = await _extractor.ExtractAsync(_source, position, _options, cancellationToken).ConfigureAwait(false);
                return ReactionSinkImpl.ToReactionFrame(_frame);
            }

            public async Task<FrameGrab?> EnsureFrameAsync(CancellationToken cancellationToken)
            {
                if (_frame is not null)
                {
                    return _frame;
                }

                if (_attempted)
                {
                    return null; // the reaction's grab already failed this tick — one-shot (Q11), never retried in-tick
                }

                if (_source is null)
                {
                    return null;
                }

                try
                {
                    _attempted = true;
                    _frame = await _extractor.ExtractAsync(_source, _position, _options, cancellationToken).ConfigureAwait(false);
                    return _frame;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Feed skips its PUT when the grab fails (TTL is the backstop — §2c).
                    _log.LogWarning(ex, "frame extraction failed — feed PUT skipped this tick");
                    return null;
                }
            }
        }

        /// <summary>Capture's ICaptureLogger seam over the host's ILogger (§3 adapters).</summary>
        private sealed class CaptureLoggerAdapter : ICaptureLogger
        {
            private readonly ILogger _log;

            public CaptureLoggerAdapter(ILogger log) => _log = log;

            public void Warn(string message) => _log.LogWarning("{Message}", message);
        }
    }
}
