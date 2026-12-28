using Codie.Companion.Core.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Globalization;

namespace Jellyfin.Plugin.CodieCompanion.Api
{
    /// <summary>
    /// Jellyfin's <see cref="IOptionsCatalog"/> (FIX-1011 R2 / PLEX-ARCHITECTURE §3.4):
    /// the three GET /Options leaves live here, each in its OWN private method, so a
    /// moved-member throw happens at the leaf's method load — catchable inside
    /// <see cref="OptionsService"/>'s try — instead of at the service's own load (which
    /// would escape every catch). The id strings come from the SAME canonical probes the
    /// observer stamps on sessions (UserInfoProbe / GetCollectionFolders "N" format), so
    /// the per-user and per-library gates can never miss on an id-format mismatch.
    /// </summary>
    public sealed class JellyfinOptionsCatalog : IOptionsCatalog
    {
        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly ILocalizationManager _localizationManager;

        public JellyfinOptionsCatalog(
            ILibraryManager libraryManager,
            IUserManager userManager,
            ILocalizationManager localizationManager)
        {
            _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
            _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
            _localizationManager = localizationManager ?? throw new ArgumentNullException(nameof(localizationManager));
        }

        public IReadOnlyList<IdNamePair> GetLibraries() => BuildLibraries();

        public IReadOnlyList<IdNamePair> GetUsers() => BuildUsers();

        public IReadOnlyList<CodeNamePair> GetLanguages() => BuildLanguages();

        /// <summary>Users leaf (FIX-1011 R2): the user model moved in Jellyfin 10.11 — the
        /// probe reads Id/Username without binding the moved type, in the ONE canonical id
        /// format shared with PlaybackObserver's capture path (the per-user gate depends
        /// on the two being byte-identical).</summary>
        private List<IdNamePair> BuildUsers()
            => UserInfoProbe.EnumerateUsers(_userManager)
                .Select(u => new IdNamePair { Id = u.Id, Name = u.Username ?? string.Empty })
                .Where(u => u.Name.Length > 0)
                .ToList();

        /// <summary>Libraries leaf (FIX-1011 R2): ILibraryManager is stable across 10.10/10.11.</summary>
        private List<IdNamePair> BuildLibraries()
            => _libraryManager.GetVirtualFolders()
                .Where(v => !string.IsNullOrEmpty(v.ItemId))
                .Select(v => new IdNamePair { Id = v.ItemId!, Name = v.Name ?? string.Empty })
                .ToList();

        /// <summary>
        /// Languages leaf (FIX-1011 R2). One entry per language code: GetCultures() returns
        /// per-locale rows (en-us, en-gb …) and the select binds one option per code.
        /// TWO-letter ISO codes only: PromptBuilder's LanguageCap ("ja"/"zh") and the
        /// subtitle language preference both match on them — three-letter codes ("eng")
        /// silently fall back to English on every reaction.
        /// </summary>
        private List<CodeNamePair> BuildLanguages()
            => _localizationManager.GetCultures()
                .Select(c => new CodeNamePair
                {
                    Code = !string.IsNullOrEmpty(c.TwoLetterISOLanguageName)
                        ? c.TwoLetterISOLanguageName
                        : c.ThreeLetterISOLanguageName ?? c.Name ?? string.Empty,
                    Name = c.DisplayName ?? c.Name ?? string.Empty,
                })
                .GroupBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
    }
}
