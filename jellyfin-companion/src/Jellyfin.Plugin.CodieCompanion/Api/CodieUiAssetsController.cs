using System.Reflection;
using Codie.Companion.Core.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CodieCompanion.Api
{
    /// <summary>
    /// Serves the config-ui assets referenced by the embedded configuration page. Outside the
    /// §0b JSON-body contract: consumers are the browser's &lt;script src&gt;/&lt;link&gt; fetches,
    /// which never read response bodies — a whitelisted hit answers the exact embedded bytes,
    /// anything else answers 404.
    /// </summary>
    [ApiController]
    // AllowAnonymous is required and intentional: the dashboard loads these assets via
    // <script src>/<link> requests that cannot carry the X-Emby-Token header (Jellyfin auth is
    // header-only — no cookies), and the assets are static UI code containing no secrets — the
    // same bytes are already embedded in the authenticated config page.
    [AllowAnonymous]
    [Route(UiAssets.RoutePrefix)]
    public class CodieUiAssetsController : ControllerBase
    {
        private static readonly Assembly PluginAssembly = typeof(CodieUiAssetsController).Assembly;

        /// <summary>GET /CodieCompanion/ui/{name} — exact-filename whitelist, embedded bytes.</summary>
        [HttpGet("{name}")]
        public IActionResult Get(string? name)
        {
            if (name is null || !UiAssets.ContentTypes.TryGetValue(name, out string? contentType))
            {
                return NotFound();
            }

            using Stream stream = PluginAssembly.GetManifestResourceStream(CodieUiAssets.ResourceNameFor(name))
                ?? throw new InvalidOperationException(
                    $"embedded UI asset '{CodieUiAssets.ResourceNameFor(name)}' is missing — csproj EmbeddedResource drift");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return File(buffer.ToArray(), contentType);
        }
    }
}
