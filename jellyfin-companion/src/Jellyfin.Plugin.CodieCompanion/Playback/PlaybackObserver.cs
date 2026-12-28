using Codie.Companion.Capture;
using Codie.Companion.Core.Playback;
using Jellyfin.Plugin.CodieCompanion.Api;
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
    /// Per PLEX-ARCHITECTURE §3.1 the observer is also the MAPPING layer of the shared
    /// coordinator contract: it builds the <c>MediaItemInfo</c>, the item-type string and
    /// the already-resolved <c>MediaSourceRef?</c> the coordinator takes — the coordinator
    /// itself never sees a Jellyfin type.
    /// </summary>
    public sealed class PlaybackObserver : IHostedService
    {
        private readonly ISessionManager _sessions;
        private readonly ILibraryManager _library;
        private readonly IMediaSourceResolver _resolver;
        private readonly WatchCoordinator _coordinator;
        private readonly ILogger<PlaybackObserver> _log;
        private readonly object _sync = new();
        private readonly HashSet<string> _known = new(StringComparer.Ordinal);

        public PlaybackObserver(
            ISessionManager sessions,
            ILibraryManager library,
            IMediaSourceResolver resolver,
            WatchCoordinator coordinator,
            ILogger<PlaybackObserver>? log = null)
        {
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _library = library ?? throw new ArgumentNullException(nameof(library));
            _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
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

            string userId = string.Empty;
            string? userName = null;
            try
            {
                // FIX-1011 (R0): Jellyfin 10.11 moved the user entity, so e.Users is taken
                // through the probe — never spelled in C#, whose get_Users signature would bind
                // the moved type at this method's load. The id string comes from the SAME
                // canonical path as GetOptions' EnabledUsers ids (UserInfoProbe), so the
                // per-user gate can never miss on an id-format mismatch.
                if (UserInfoProbe.FirstUser(e) is object user)
                {
                    (userId, userName) = UserInfoProbe.ReadIdUsername(user);
                }
            }
            catch (Exception ex)
            {
                // NFR: playback events must never break the host pipeline — an unreadable
                // user degrades to an empty id, which every EnabledUsers gate rejects (an
                // empty selection is NONE too, owner-ratified FIX-1011 — fail-closed).
                _log.LogDebug(ex, "user id unresolved for {ItemId} — per-user gate stays fail-closed", e.Item.Id);
            }
            IReadOnlyCollection<string> libraryIds;
            try
            {
                // STRUCTURE §2g: the options list stores each library's
                // VirtualFolderInfo.ItemId — the CollectionFolder id in "N" format
                // (LibraryManager.GetVirtualFolderInfo) — so the capture formats
                // GetCollectionFolders' CollectionFolder ids exactly that way. An item
                // can live in several collection folders: the WHOLE set is captured and
                // the gate is any-of. GetCollectionFolders(BaseItem) is VERIFIED-stable:
                // THIS declaration is identical in the 10.10 and 10.11 branches (checked
                // member-by-member for the USED surface only — ILibraryManager as a whole
                // is NOT identical: 10.11 drifted GetPeople/GetPeopleNames/GetItemIds
                // List→IReadOnlyList, GetSeasonNumberFromPath, and the User namespace
                // move). A direct call per FIX-1011 anti-corruption discipline, no
                // reflection probe (same stability posture as JellyfinMediaSourceResolver's
                // members).
                // NEVER GetTopParent(): a real library (CollectionFolder under
                // UserRootFolder) is no one's top parent — that capture was null for
                // every real library item and the strict gate rejected all playback.
                libraryIds = _library.GetCollectionFolders(e.Item)
                    .Select(folder => folder.Id.ToString("N"))
                    .ToArray();
            }
            catch (Exception ex)
            {
                // NFR: playback events must never break the host pipeline — an
                // unresolvable library degrades to NO ids, which the EnabledLibraries
                // gate rejects (fail-closed; an empty selection is NONE too,
                // owner-ratified FIX-1011 — never silently un-gated).
                _log.LogDebug(ex, "library ids unresolved for {ItemId} — per-library gate stays fail-closed", e.Item.Id);
                libraryIds = Array.Empty<string>();
            }

            try
            {
                // PLEX-ARCHITECTURE §3.1 observer obligations: the shared contract takes
                // values, not Jellyfin entities — map first, then resolve the source, then
                // call. A resolver that THROWS degrades to a null source (frame-less
                // reactions, the feed and log keep ticking) — never to a dropped session:
                // fail-to-silence, not fail-to-invisible.
                MediaSourceRef? source;
                try
                {
                    source = _resolver.Resolve(e.Item, e.MediaSourceId);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "media source resolution failed for {ItemId} — reactions run frame-less", e.Item.Id);
                    source = null;
                }

                Codie.Companion.Reactions.MediaItemInfo mediaItem = JellyfinMediaSourceResolver.ToMediaItem(e.Item);

                _coordinator.OnPlaybackStart(
                    mediaItem,
                    ItemTypeName(e.Item),
                    libraryIds,
                    sessionId,
                    userId,
                    userName,
                    source,
                    PositionOf(e));
            }
            catch (Exception ex)
            {
                // NFR: playback events must never break the host pipeline.
                _log.LogError(ex, "playback start handling failed");
            }
        }

        /// <summary>
        /// The item-type gate vocabulary (moved from the coordinator, PLEX-ARCHITECTURE
        /// §2.5): Movie → "Movies", Episode → "Episodes", else the kind name — the exact
        /// switch the start gate and the tick recheck have always applied. The observer
        /// computes it per event; the coordinator gates on the resulting string.
        /// </summary>
        internal static string ItemTypeName(BaseItem item) => item.GetBaseItemKind() switch
        {
            Jellyfin.Data.Enums.BaseItemKind.Movie => "Movies",
            Jellyfin.Data.Enums.BaseItemKind.Episode => "Episodes",
            _ => item.GetBaseItemKind().ToString(),
        };

        /// <summary>PlaySessionId is the Jellyfin play-session key; a null degrades to device+item.</summary>
        private static string SessionIdOf(PlaybackProgressEventArgs e)
            => !string.IsNullOrEmpty(e.PlaySessionId)
                ? e.PlaySessionId
                : $"{e.DeviceId}:{e.Item?.Id}";

        private static TimeSpan PositionOf(PlaybackProgressEventArgs e)
            => e.PlaybackPositionTicks is long ticks ? TimeSpan.FromTicks(ticks) : TimeSpan.Zero;
    }
}
