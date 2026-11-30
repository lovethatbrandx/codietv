using System.Reflection;
using Codie.Companion.Capture;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.CodieCompanion.Playback
{
    /// <summary>
    /// Resolver seam so the coordinator (and its tests) depend on the mapping, not the
    /// Jellyfin service plumbing.
    /// </summary>
    public interface IMediaSourceResolver
    {
        /// <summary>Null when the item has no file-backed source (remote/transcode-only/unknown id).</summary>
        MediaSourceRef? Resolve(BaseItem item, string? mediaSourceId);
    }

    /// <summary>
    /// BaseItem + playback <c>MediaSourceId</c> → Capture's <see cref="MediaSourceRef"/>
    /// (STRUCTURE §3.2): resolves the source ACTUALLY playing (ISO / BDMV / multi-version
    /// safe), substitutes the media path through Jellyfin's network substitutions, and
    /// enumerates every subtitle stream UNFILTERED — the embedded ordinal mapping in
    /// Capture ranks global <c>MediaStream.Index</c> values against this exact list.
    /// Capture never sees a Jellyfin type.
    /// </summary>
    public sealed class JellyfinMediaSourceResolver : IMediaSourceResolver
    {
        private readonly IMediaSourceManager _mediaSources;
        private readonly ILibraryManager _library;

        private static readonly MethodInfo[] StaticSourcesMethods = typeof(IMediaSourceManager)
            .GetMethods()
            .Where(m => m.Name == "GetStaticMediaSources")
            .ToArray();

        public JellyfinMediaSourceResolver(IMediaSourceManager mediaSources, ILibraryManager library)
        {
            _mediaSources = mediaSources ?? throw new ArgumentNullException(nameof(mediaSources));
            _library = library ?? throw new ArgumentNullException(nameof(library));
        }

        /// <summary>Null when the item has no file-backed source (remote/transcode-only/unknown id).</summary>
        public MediaSourceRef? Resolve(BaseItem item, string? mediaSourceId)
        {
            ArgumentNullException.ThrowIfNull(item);

            IReadOnlyList<MediaBrowser.Model.Dto.MediaSourceInfo> sources =
                GetStaticMediaSources(_mediaSources, item);
            if (sources.Count == 0)
            {
                return null;
            }

            MediaBrowser.Model.Dto.MediaSourceInfo? source = null;
            if (!string.IsNullOrEmpty(mediaSourceId))
            {
                source = sources.FirstOrDefault(s => string.Equals(s.Id, mediaSourceId, StringComparison.Ordinal));
            }

            source ??= sources.FirstOrDefault(s => !string.IsNullOrEmpty(s.Path));
            if (source is null || string.IsNullOrEmpty(source.Path))
            {
                return null;
            }

            var subtitleStreams = new List<SubtitleStreamRef>();
            foreach (MediaStream stream in source.MediaStreams ?? Array.Empty<MediaStream>())
            {
                if (stream.Type != MediaStreamType.Subtitle)
                {
                    continue;
                }

                subtitleStreams.Add(new SubtitleStreamRef
                {
                    // Unfiltered by design: Capture derives -map 0:s:N ordinals by ranking
                    // these global indexes (STRUCTURE §3.2 accepted Wave 2 contract).
                    Codec = stream.Codec ?? string.Empty,
                    Language = stream.Language,
                    IsExternal = stream.IsExternal,
                    Path = stream.Path,
                    EmbeddedStreamIndex = stream.IsExternal ? null : stream.Index,
                });
            }

            return new MediaSourceRef
            {
                // Media path IS substituted here (ffmpeg runs on the server host); external
                // subtitle paths stay raw — Capture's provider applies IPathSubstitutor
                // per its contract ("pre path-substitution").
                Path = _library.GetPathAfterNetworkSubstitution(source.Path, item),
                Container = source.Container,
                Duration = source.RunTimeTicks is long ticks ? TimeSpan.FromTicks(ticks) : TimeSpan.Zero,
                SubtitleStreams = subtitleStreams,
            };
        }

        /// <summary>
        /// FIX-1011 (bug CLASS): the 10.10 IMediaSourceManager.GetStaticMediaSources signature
        /// carries a Jellyfin.Data.Entities.User parameter (moved in Jellyfin 10.11.8) — a
        /// direct call binds the moved type in a MemberRef whose signature embeds it, and this
        /// whole class then fails to load on 10.11.x (the same class of break as the user list;
        /// grep cannot see types hidden in other members' signatures). Invoked reflectively by
        /// name so one binary spans 10.10 / 10.11.8 / 10.11.9+: the user argument is supplied
        /// as null when the parameter exists, and MediaSourceInfo (Jellyfin.Model) is stable
        /// and casts cleanly.
        /// </summary>
        private static IReadOnlyList<MediaBrowser.Model.Dto.MediaSourceInfo> GetStaticMediaSources(
            IMediaSourceManager manager,
            BaseItem item)
        {
            // FIX-1011 follow-up: selection happens at CALL time so a drifted Jellyfin
            // signature fails as one named, loggable error — never from the static
            // initializer, whose TypeInitializationException would poison this type.
            if (StaticSourcesMethods is not [var method])
            {
                throw SignatureChanged($"found {StaticSourcesMethods.Length} GetStaticMediaSources overloads, expected 1");
            }

            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length is not (2 or 3)
                || parameters[0].ParameterType != typeof(BaseItem)
                || parameters[1].ParameterType != typeof(bool))
            {
                throw SignatureChanged(
                    $"parameters are ({string.Join(", ", parameters.Select(p => p.ParameterType.Name))})");
            }

            object?[] arguments = parameters.Length == 3
                ? new object?[] { item, false, null }
                : new object?[] { item, false };
            return (IReadOnlyList<MediaBrowser.Model.Dto.MediaSourceInfo>)method.Invoke(manager, arguments)!;
        }

        /// <summary>The one drift error for this call site: named, loggable, actionable.</summary>
        private static InvalidOperationException SignatureChanged(string detail)
            => new(
                "IMediaSourceManager.GetStaticMediaSources signature changed on this Jellyfin version "
                + $"({detail}) — update JellyfinMediaSourceResolver.GetStaticMediaSources (FIX-1011)");

        /// <summary>Item identity for the watch log — no Jellyfin types cross the seam.</summary>
        public static Codie.Companion.Reactions.MediaItemInfo ToMediaItem(BaseItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            string? seriesKey = null;
            string? seriesTitle = null;
            int? season = null;
            int? episode = null;

            if (item is Episode ep)
            {
                seriesTitle = ep.SeriesName;
                season = ep.ParentIndexNumber;
                episode = ep.IndexNumber;
                seriesKey = ep.SeriesId != Guid.Empty ? ep.SeriesId.ToString() : null;
            }
            else if (item is Series series)
            {
                seriesTitle = series.Name;
            }

            return new Codie.Companion.Reactions.MediaItemInfo
            {
                Id = item.Id.ToString(),
                Title = item.Name ?? string.Empty,
                SeriesTitle = seriesTitle,
                Season = season,
                Episode = episode,
                Year = item.ProductionYear,
                Synopsis = item.Overview,
                SeriesKey = seriesKey,
            };
        }
    }
}
