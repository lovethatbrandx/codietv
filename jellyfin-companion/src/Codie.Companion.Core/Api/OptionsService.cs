using Codie.Companion.Core.Config;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Codie.Companion.Core.Api
{
    /// <summary>
    /// The three GET /CodieCompanion/Options leaves, host-implemented (FIX-1011 R2):
    /// each list is built in its OWN method of the implementation, so a moved-member throw
    /// happens at that leaf's method load — catchable inside <see cref="OptionsService"/>'s
    /// try — instead of at the service's own load (which would escape every catch).
    /// Jellyfin implements this in <c>JellyfinOptionsCatalog</c>, Plex in
    /// <c>PlexOptionsCatalog</c> (PLEX-ARCHITECTURE §3.4/§3.6).
    /// </summary>
    public interface IOptionsCatalog
    {
        /// <summary>Virtual folders the config UI's library picker lists (id = host library id, verbatim).</summary>
        IReadOnlyList<IdNamePair> GetLibraries();

        /// <summary>Users the config UI's user picker lists (id = the SAME id format the observer stamps on sessions).</summary>
        IReadOnlyList<IdNamePair> GetUsers();

        /// <summary>TWO-letter ISO language codes only — three-letter codes silently fall back to English.</summary>
        IReadOnlyList<CodeNamePair> GetLanguages();
    }

    /// <summary>
    /// Fail-loud options isolation (FIX-1011 R2), shared by both hosts: each list is built
    /// in its own leaf, and ANY leaf failure answers 500 { errCode:"options-unavailable" } —
    /// never a 200 with partial/empty lists (which would silently re-anchor the UI's
    /// EnabledLibraries/EnabledUsers to blanks). <c>IntegrationId</c> is read from
    /// <see cref="IConfigSource.Current"/> and never written by GET.
    /// </summary>
    public sealed class OptionsService
    {
        private readonly IOptionsCatalog _catalog;
        private readonly IConfigSource _config;
        private readonly ILogger<OptionsService> _log;

        public OptionsService(
            IOptionsCatalog catalog,
            IConfigSource config,
            ILogger<OptionsService>? log = null)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _log = log ?? NullLogger<OptionsService>.Instance;
        }

        /// <summary>GET /CodieCompanion/Options → 200 lists | 500 { errCode:"options-unavailable" }.</summary>
        public ApiResult Get()
        {
            try
            {
                // Each list is built in its own leaf, invoked from inside this try (FIX-1011):
                // a MissingMethodException/TypeLoadException from a moved Jellyfin member
                // throws at the LEAF's method load and is catchable here, whereas a risky call
                // in this method's own body would fail at this method's load and escape the catch.
                IReadOnlyList<IdNamePair> libraries = Leaf("libraries", _catalog.GetLibraries);
                IReadOnlyList<IdNamePair> users = Leaf("users", _catalog.GetUsers);
                IReadOnlyList<CodeNamePair> languages = Leaf("languages", _catalog.GetLanguages);

                return new ApiResult(200, new OptionsResponse
                {
                    Libraries = libraries,
                    Users = users,
                    Languages = languages,
                    // Generated once at Pair/Confirm (setup); GET never writes config — a
                    // read must not race a user's save. Survives on the error path via the
                    // UI's config.IntegrationId fallback — never in the error body (§0b).
                    IntegrationId = _config.Current.IntegrationId ?? string.Empty,
                });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "options listing failed");
                return new ApiResult(500, new ActionErrorResponse { ErrCode = "options-unavailable" });
            }
        }

        /// <summary>Runs one options leaf and names it in the server log when it fails (R2).</summary>
        private T Leaf<T>(string leaf, Func<T> build)
        {
            try
            {
                return build();
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "options leaf {Leaf} failed", leaf);
                throw;
            }
        }
    }
}
