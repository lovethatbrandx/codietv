using Codie.Companion.Reactions;

namespace Jellyfin.Plugin.CodieCompanion.Reactions
{
    /// <summary>
    /// Owns the per-session <see cref="IWatchLog"/> collection (WAVE3-SPEC §1.2 / §2a).
    /// Every active session gets its OWN log — the other session's log still records —
    /// while reaction OWNERSHIP is first-wins (Q5): the earliest active session drives the
    /// ONE cadence loop, and tool reads always resolve to the owner's log, so concurrent
    /// sessions never interleave their answers.
    /// </summary>
    /// <remarks>
    /// Thread safety: playback events arrive on Jellyfin event threads while tool handlers
    /// read on the executor-WS thread — every member guards state with one private lock
    /// (WatchLog pattern). Held (ended-but-resumable) logs are kept until the 15 s series
    /// hold can no longer resume them, then purged lazily on the next call, so a long-lived
    /// server never accumulates stale session logs.
    /// </remarks>
    public sealed class WatchLogRegistry
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, IWatchLog> _logs = new(StringComparer.Ordinal);
        private readonly List<string> _activeOrder = new(); // first-begin first; index 0 = owner
        private readonly Dictionary<string, DateTimeOffset> _endedAt = new(StringComparer.Ordinal);
        private readonly WatchLogOptions _options;
        private readonly Func<WatchLogOptions>? _optionsFactory;

        /// <param name="options">Fixed options (tests, defaults).</param>
        /// <param name="optionsFactory">
        /// Re-reads the config-driven options (lookback / max entries) when a NEW session
        /// log is created (WAVE3-SPEC §2f: config changes apply to the next session, never
        /// mid-log). HoldSeconds stays fixed at 15 s either way (Q5).
        /// </param>
        public WatchLogRegistry(WatchLogOptions? options = null, Func<WatchLogOptions>? optionsFactory = null)
        {
            _options = options ?? WatchLogOptions.Default;
            _optionsFactory = optionsFactory;
        }

        /// <summary>
        /// Begin (or continue) a session's log. Returns true when this session IS (or
        /// remains) the reaction owner — first-wins: the earliest active session owns the
        /// cadence (§2a); later sessions still get a recording log of their own.
        /// </summary>
        public bool TryBeginSession(WatchSessionInfo session, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(session);
            lock (_sync)
            {
                PurgeExpired(now);

                if (!_logs.TryGetValue(session.SessionId, out IWatchLog? log))
                {
                    log = new WatchLog(_optionsFactory?.Invoke() ?? _options);
                    _logs[session.SessionId] = log;
                }

                if (!log.TryBeginSession(session, now))
                {
                    // Per-session instances make this unreachable (WatchLog's own
                    // first-wins rejects only foreign sessions on one instance), but the
                    // shipped contract says false = not begun, so ownership must not flip.
                    return false;
                }

                _endedAt.Remove(session.SessionId);
                if (!_activeOrder.Contains(session.SessionId))
                {
                    _activeOrder.Add(session.SessionId);
                }

                return _activeOrder[0] == session.SessionId;
            }
        }

        /// <summary>
        /// End a session: delegates to the log (series stop holds entries for the 15 s
        /// grace, movie stop clears — Q5) and drops the session from ownership order so the
        /// next active session promotes. The instance stays until the hold can no longer
        /// resume it.
        /// </summary>
        public void EndSession(string sessionId, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(sessionId);
            lock (_sync)
            {
                PurgeExpired(now);
                if (_logs.TryGetValue(sessionId, out IWatchLog? log))
                {
                    log.EndSession(now);
                }

                _activeOrder.Remove(sessionId);
                _endedAt[sessionId] = now;
            }
        }

        /// <summary>Current reaction-owner session id; null when nothing is active (§2a).</summary>
        public string? GetReactionOwner()
        {
            lock (_sync)
            {
                return _activeOrder.Count > 0 ? _activeOrder[0] : null;
            }
        }

        /// <summary>
        /// The owner's log — the single read path for recall tools and reaction context
        /// (first-wins, Q5). Null when no session is active.
        /// </summary>
        public IWatchLog? GetReactionOwnerLog(DateTimeOffset now)
        {
            lock (_sync)
            {
                PurgeExpired(now);
                return _activeOrder.Count > 0 ? _logs[_activeOrder[0]] : null;
            }
        }

        /// <summary>A specific session's own log (coordinator writes); null if unknown.</summary>
        public IWatchLog? GetLog(string sessionId)
        {
            ArgumentNullException.ThrowIfNull(sessionId);
            lock (_sync)
            {
                _logs.TryGetValue(sessionId, out IWatchLog? log);
                return log;
            }
        }

        /// <summary>Active session ids, owner first — status "who's watching" fuel (Q5).</summary>
        public IReadOnlyList<string> GetActiveSessions()
        {
            lock (_sync)
            {
                return _activeOrder.ToList();
            }
        }

        /// <summary>
        /// Drops ended logs once the series-hold window can no longer resume them. Runs
        /// under _sync on every mutating/reading entry point.
        /// </summary>
        private void PurgeExpired(DateTimeOffset now)
        {
            if (_endedAt.Count == 0)
            {
                return;
            }

            List<string>? expired = null;
            foreach (KeyValuePair<string, DateTimeOffset> entry in _endedAt)
            {
                if (!_activeOrder.Contains(entry.Key)
                    && now > entry.Value + TimeSpan.FromSeconds(_options.HoldSeconds))
                {
                    (expired ??= new List<string>()).Add(entry.Key);
                }
            }

            if (expired is null)
            {
                return;
            }

            foreach (string sessionId in expired)
            {
                _endedAt.Remove(sessionId);
                _logs.Remove(sessionId);
            }
        }
    }
}
