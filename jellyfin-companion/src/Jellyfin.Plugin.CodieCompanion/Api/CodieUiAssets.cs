namespace Jellyfin.Plugin.CodieCompanion.Api
{
    /// <summary>
    /// Catalog of the config-ui assets served to the dashboard at GET /CodieCompanion/ui/{name}.
    /// The whitelist is an exact ordinal match on filename — nothing else is ever served, so no
    /// path traversal surface exists. RoutePrefix is baked into the generated config page by
    /// GenerateConfigPageTask; GeneratedConfigPageTests pins both copies together.
    /// </summary>
    public static class CodieUiAssets
    {
        /// <summary>Route the generated config page references (relative from {baseurl}/web/).</summary>
        public const string RoutePrefix = "CodieCompanion/ui";

        /// <summary>Embedded-resource logical-name prefix pinned by the csproj.</summary>
        public const string ResourcePrefix = "Jellyfin.Plugin.CodieCompanion.Ui.";

        /// <summary>Exact filename whitelist -> response content type.</summary>
        public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["config.css"] = "text/css",
            ["strings.js"] = "application/javascript",
            ["mock.js"] = "application/javascript",
            ["app.js"] = "application/javascript",
            ["dev-preview.js"] = "application/javascript",
        };

        /// <summary>Embedded resource holding the bytes of a whitelisted asset.</summary>
        public static string ResourceNameFor(string name) => ResourcePrefix + name;
    }
}
