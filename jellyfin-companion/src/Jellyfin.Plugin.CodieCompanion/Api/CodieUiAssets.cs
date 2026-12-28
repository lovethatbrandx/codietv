namespace Jellyfin.Plugin.CodieCompanion.Api
{
    /// <summary>
    /// The Jellyfin half of the config-ui asset catalog: the embedded-resource logical
    /// names (pinned by the csproj's EmbeddedResource items) for the assets served at
    /// GET /CodieCompanion/ui/{name}. The route prefix and the exact-filename whitelist
    /// are the SHARED copies in <c>Codie.Companion.Core.Api.UiAssets</c>
    /// (PLEX-ARCHITECTURE §2.2 — one test-pinned copy for both hosts); GeneratedConfigPageTests
    /// and CodieUiAssetEndpointTests pin both halves together.
    /// </summary>
    public static class CodieUiAssets
    {
        /// <summary>Embedded-resource logical-name prefix pinned by the csproj.</summary>
        public const string ResourcePrefix = "Jellyfin.Plugin.CodieCompanion.Ui.";

        /// <summary>Embedded resource holding the bytes of a whitelisted asset.</summary>
        public static string ResourceNameFor(string name) => ResourcePrefix + name;
    }
}
