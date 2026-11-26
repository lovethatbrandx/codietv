using Codie.Companion.Reactions;

namespace Jellyfin.Plugin.CodieCompanion.Playback
{
    /// <summary>What happened to a playback session, as the coordinator observes it.</summary>
    public enum SessionActivity
    {
        /// <summary>PlaybackStart — consumers start work (feed refresh, executor WS, memory card).</summary>
        Started = 0,

        /// <summary>First progress event with IsPaused=true — feed DELETEs, WS stays open (§2e).</summary>
        Paused,

        /// <summary>Progress resumed after pause — cadence restarts (F15), feed resumes.</summary>
        Resumed,

        /// <summary>PlaybackStopped — the 15 s same-series grace begins for consumers (§2e).</summary>
        Stopped,
    }

    /// <summary>
    /// Coordinator → host/feed notification (WAVE3-SPEC §1.2). Position is the event's
    /// playback position when known (final position on stop).
    /// </summary>
    public sealed record SessionStateEvent(
        SessionActivity Activity,
        string SessionId,
        string UserId,
        string? UserName,
        MediaItemInfo Item,
        TimeSpan? Position);

    /// <summary>
    /// The session-state signal: a one-way pub/sub the WatchCoordinator publishes to and
    /// ToolIntegrationHost / ContextFeedService / MemoryCardService subscribe to.
    /// </summary>
    /// <remarks>
    /// Fail-silent by design (STRUCTURE §1.2 safety): handlers run from a snapshot of the
    /// subscriber list, outside the lock (a handler may subscribe, unsubscribe, or publish
    /// re-entrantly without deadlock), and a throwing handler is reported to
    /// <paramref name="onHandlerError"/> and skipped — one consumer's failure must never
    /// kill the coordinator loop or the playback pipeline.
    /// </remarks>
    public sealed class SessionStateSignal
    {
        private readonly object _sync = new();
        private readonly List<Action<SessionStateEvent>> _handlers = new();
        private readonly Action<Exception>? _onHandlerError;

        public SessionStateSignal(Action<Exception>? onHandlerError = null)
        {
            _onHandlerError = onHandlerError;
        }

        /// <summary>Subscribe; dispose to unsubscribe (idempotent).</summary>
        public IDisposable Subscribe(Action<SessionStateEvent> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            lock (_sync)
            {
                _handlers.Add(handler);
            }

            return new Subscription(this, handler);
        }

        /// <summary>Deliver to every current subscriber; never throws (fail-silent, §1.2).</summary>
        public void Publish(SessionStateEvent e)
        {
            ArgumentNullException.ThrowIfNull(e);
            Action<SessionStateEvent>[] handlers;
            lock (_sync)
            {
                handlers = _handlers.ToArray();
            }

            foreach (Action<SessionStateEvent> handler in handlers)
            {
                try
                {
                    handler(e);
                }
                catch (Exception ex)
                {
                    ReportHandlerFailure(ex);
                }
            }
        }

        private void Unsubscribe(Action<SessionStateEvent> handler)
        {
            lock (_sync)
            {
                _handlers.Remove(handler);
            }
        }

        private void ReportHandlerFailure(Exception ex)
        {
            try
            {
                _onHandlerError?.Invoke(ex);
            }
            catch
            {
                // The error reporter itself failing must not propagate into the publisher
                // (NFR: never crash or block the host).
            }
        }

        private sealed class Subscription : IDisposable
        {
            private readonly SessionStateSignal _owner;
            private readonly Action<SessionStateEvent> _handler;
            private bool _disposed;

            public Subscription(SessionStateSignal owner, Action<SessionStateEvent> handler)
            {
                _owner = owner;
                _handler = handler;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _owner.Unsubscribe(_handler);
            }
        }
    }
}
