using Codie.Companion.Core.Config;

namespace Jellyfin.Plugin.CodieCompanion.Config
{
    /// <summary>
    /// Production <see cref="IConfigSource"/> over the live plugin instance.
    /// <c>BasePlugin&lt;T&gt;</c> is constructed by Jellyfin's PluginManager with no DI
    /// (PLATFORM-NOTES §1), so the instance is reached through
    /// <see cref="CodieCompanionPlugin.Instance"/> — the standard plugin-side pattern.
    /// The <c>ConfigurationChanged</c> subscription is established once, the first time
    /// the plugin instance is materialized. Reads and writes go through the wrapper's
    /// <see cref="PluginConfiguration.Settings"/> bridge so the shared schema is the one
    /// source of truth on both hosts (PLEX-ARCHITECTURE §3.3).
    /// </summary>
    public sealed class PluginConfigSource : IConfigSource
    {
        private readonly object _sync = new();
        private CodieCompanionPlugin? _attached;

        public event EventHandler? Changed;

        public CodieSettings Current
        {
            get
            {
                CodieCompanionPlugin? plugin = CodieCompanionPlugin.Instance;
                if (plugin is null)
                {
                    return new CodieSettings();
                }

                Attach(plugin);
                return plugin.Configuration.Settings;
            }
        }

        public void Save(CodieSettings configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            CodieCompanionPlugin? plugin = CodieCompanionPlugin.Instance
                ?? throw new InvalidOperationException("no plugin instance — configuration cannot be saved");
            Attach(plugin);
            plugin.UpdateConfiguration(new PluginConfiguration { Settings = configuration });
        }

        private void Attach(CodieCompanionPlugin plugin)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_attached, plugin))
                {
                    return;
                }

                _attached = plugin;
            }

            // BasePlugin<T>.ConfigurationChanged fires after every successful save
            // (PLATFORM-NOTES §2); one subscription per process, re-attach is harmless.
            plugin.ConfigurationChanged -= OnPluginConfigurationChanged;
            plugin.ConfigurationChanged += OnPluginConfigurationChanged;
        }

        private void OnPluginConfigurationChanged(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e)
            => Changed?.Invoke(this, EventArgs.Empty);
    }
}
