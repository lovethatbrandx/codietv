using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.CodieCompanion.Playback
{
    /// <summary>
    /// ISessionManager events → <see cref="WatchCoordinator"/> (STRUCTURE §2 /
    /// PLATFORM-NOTES §4). Owns no state beyond the set of sessions it has seen: the
    /// coordinator's state machine does the rest. A plugin installed MID-PLAYBACK sees no
    /// PlaybackStart — the first progress event for an unknown session recovers it
    /// (progress args carry everything a start does).
    /// </summary>
    public sealed class PlaybackObserver : IHostedService
    {
        private readonly ISessionManager _sessions;
        private readonly WatchCoordinator _coordinator;
        private readonly ILogger<PlaybackObserver> _log;
        private readonly object _sync = new();
        private readonly HashSet<string> _known = new(StringComparer.Ordinal);

        public PlaybackObserver(
            ISessionManager sessions,
            WatchCoordinator coordinator,
            ILogger<PlaybackObserver>? log = null)
        {
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _log = log ?? NullLogger<PlaybackObserver>.Instance;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _sessions.PlaybackStart += OnPlaybackStart;
            _sessions.PlaybackProgress += OnPlaybackProgress;
            _sessions.PlaybackStopped += OnPlaybackStopped;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _sessions.PlaybackStart -= OnPlaybackStart;
            _sessions.PlaybackProgress -= OnPlaybackProgress;
            _sessions.PlaybackStopped -= OnPlaybackStopped;
            return Task.CompletedTask;
        }

        private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
            => HandleStart(e);

        private void OnPlaybackProgress(object? sender, PlaybackProgressEventArgs e)
        {
            string sessionId = SessionIdOf(e);
            bool known;
            lock (_sync)
            {
                known = _known.Contains(sessionId);
            }

            if (!known)
            {
                // Plugin loaded mid-playback: adopt the session from its first progress.
                HandleStart(e);
                return;
            }

            _coordinator.OnPlaybackProgress(sessionId, PositionOf(e), e.IsPaused);
        }

        private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
        {
            string sessionId = SessionIdOf(e);
            lock (_sync)
            {
                if (!_known.Remove(sessionId))
                {
                    return;
                }
            }

            _coordinator.OnPlaybackStop(sessionId, PositionOf(e));
        }

        private void HandleStart(PlaybackProgressEventArgs e)
        {
            if (e.Item is null)
            {
                return;
            }

            string sessionId = SessionIdOf(e);
            lock (_sync)
            {
                _known.Add(sessionId);
            }

            Jellyfin.Data.Entities.User? user = e.Users is { Count: > 0 } ? e.Users[0] : null;
            string userId = user?.Id.ToString() ?? string.Empty;
            string? userName = user?.Username;
            string? libraryId = null;
            try
            {
                // VirtualFolderInfo.ItemId is the library folder id in "N" format
                // (LibraryManager.GetVirtualFolderInfo) — match that exactly (§2g).
                libraryId = e.Item.GetTopParent()?.Id.ToString("N");
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "library id unresolved for {ItemId} — library filter allows it", e.Item.Id);
            }

            try
            {
                _coordinator.OnPlaybackStart(
                    e.Item,
                    libraryId,
                    sessionId,
                    userId,
                    userName,
                    e.MediaSourceId,
                    PositionOf(e));
            }
            catch (Exception ex)
            {
                // NFR: playback events must never break the host pipeline.
                _log.LogError(ex, "playback start handling failed");
            }
        }

        /// <summary>PlaySessionId is the Jellyfin play-session key; a null degrades to device+item.</summary>
        private static string SessionIdOf(PlaybackProgressEventArgs e)
            => !string.IsNullOrEmpty(e.PlaySessionId)
                ? e.PlaySessionId
                : $"{e.DeviceId}:{e.Item?.Id}";

        private static TimeSpan PositionOf(PlaybackProgressEventArgs e)
            => e.PlaybackPositionTicks is long ticks ? TimeSpan.FromTicks(ticks) : TimeSpan.Zero;
    }
}
