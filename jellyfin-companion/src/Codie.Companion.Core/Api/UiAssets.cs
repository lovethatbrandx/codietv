namespace Codie.Companion.Core.Api
{
    /// <summary>
    /// Catalog of the config-ui assets served at GET /CodieCompanion/ui/{name} on every
    /// host (PLEX-ARCHITECTURE §3.4 — one test-pinned copy of the route prefix and the
    /// exact-filename whitelist; the embedded-resource logical names are host-specific and
    /// stay in the plugin's <c>CodieUiAssets</c>).
    /// The whitelist is an exact ordinal match on filename — nothing else is ever served,
    /// so no path traversal surface exists. RoutePrefix is baked into the Jellyfin
    /// generated config page by GenerateConfigPageTask; GeneratedConfigPageTests pins both
    /// copies together.
    /// </summary>
    public static class UiAssets
    {
        /// <summary>Route the generated config page references (relative from {baseurl}/web/).</summary>
        public const string RoutePrefix = "CodieCompanion/ui";

        /// <summary>Exact filename whitelist -> response content type.</summary>
        public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["config.css"] = "text/css",
            ["strings.js"] = "application/javascript",
            ["mock.js"] = "application/javascript",
            ["app.js"] = "application/javascript",
            ["dev-preview.js"] = "application/javascript",
        };
    }
}
