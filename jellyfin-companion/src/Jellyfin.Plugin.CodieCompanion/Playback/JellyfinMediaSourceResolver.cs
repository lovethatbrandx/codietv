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
                _mediaSources.GetStaticMediaSources(item, enablePathSubstitution: false, user: null);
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
