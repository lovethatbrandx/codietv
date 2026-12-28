using System;
using System.Threading;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.CodieCompanion
{
    /// <summary>
    /// Composition root (WAVE3-SPEC §1.1). Jellyfin types stay quarantined here; none reach
    /// Codie.Code27 / Capture / Reactions (STRUCTURE.md §3).
    /// </summary>
    public class CodieCompanionPlugin : BasePlugin<PluginConfiguration>, IHasWebPages
    {
        /// <summary>
        /// Embedded config-page resource name. Pinned exactly: DashboardController resolves
        /// PluginPageInfo.EmbeddedResourcePath through Assembly.GetManifestResourceStream as
        /// an exact string (PLATFORM-NOTES §2); the csproj embeds the generated page under
        /// this same logical name.
        /// </summary>
        public const string EmbeddedConfigPagePath = "Jellyfin.Plugin.CodieCompanion.Configuration.configPage.html";

        private static CodieCompanionPlugin? _instance;

        public CodieCompanionPlugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
            : base(applicationPaths, xmlSerializer)
        {
            _instance = this;
        }

        /// <summary>
        /// The live plugin instance (Jellyfin constructs plugins with no DI — the standard
        /// plugin-side access pattern). Services reach configuration through
        /// <see cref="Config.PluginConfigSource"/>, which subscribes to
        /// <c>ConfigurationChanged</c> so a Dashboard save re-maps options on the next
        /// cadence tick (WAVE3-SPEC §2f — one sentence: saves flow through this instance's
        /// ConfigurationChanged event, never through a cached copy).
        /// </summary>
        public static CodieCompanionPlugin? Instance => Volatile.Read(ref _instance);

        /// <summary>Stable plugin identity (matches build.yaml; generated into the assembly GuidAttribute from the csproj PluginGuid property).</summary>
        public static readonly Guid PluginGuid = Guid.Parse("7f3c9d21-5b8e-4a64-9c0f-2d4e8b1a6f37");

        public override string Name => "CodieTV";

        public override Guid Id => PluginGuid;

        public override string Description => "Watch-together companion for the Codie CODE27 device.";

        /// <summary>
        /// Dashboard configuration page (WAVE3-SPEC §0). Page Name equals the plugin Name so
        /// the link works whichever of PluginPageInfo.Name / ConfigurationPageInfo.Name the
        /// dashboard passes to GET /web/ConfigurationPage?name=... (matched case-insensitively).
        /// </summary>
        public IEnumerable<PluginPageInfo> GetPages()
        {
            yield return new PluginPageInfo
            {
                Name = Name,
                DisplayName = Name,
                EmbeddedResourcePath = EmbeddedConfigPagePath,
            };
        }

        /// <summary>
        /// F20 / PLATFORM-NOTES §9: the same device-side cleanup as unpair (tool catalog +
        /// managed memory cards) runs here, before the DLL disappears. No DI exists at this
        /// point, so the cleanup builds its own client set from the saved configuration.
        /// </summary>
        public override void OnUninstalling()
        {
            try
            {
                // The shared schema is one hop behind the Jellyfin wrapper (PLEX-ARCHITECTURE
                // §3.3): read every uninstall gate through configuration.Settings.
                CodieSettings configuration = Configuration.Settings;
                if (configuration.IsPaired
                    && !string.IsNullOrWhiteSpace(configuration.DeviceBaseUrl)
                    && !string.IsNullOrWhiteSpace(configuration.IntegrationId))
                {
                    using DeviceClientSet set = DeviceClientFactory.Build(configuration);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    try
                    {
                        set.Tools
                            .DeleteCatalogAsync(configuration.IntegrationId, timeout.Token)
                            .GetAwaiter()
                            .GetResult();
                    }
                    catch (Exception)
                    {
                        // Best effort: uninstall must proceed even if the device is offline.
                    }

                    try
                    {
                        MemoryCardService
                            .DeleteManagedCardsAsync(set, configuration, timeout.Token)
                            .GetAwaiter()
                            .GetResult();
                    }
                    catch (Exception)
                    {
                        // Best effort: uninstall must proceed even if the device is offline.
                    }
                }
            }
            catch (Exception)
            {
                // Never block the host's uninstall path on plugin cleanup.
            }

            base.OnUninstalling();
        }
    }
}
