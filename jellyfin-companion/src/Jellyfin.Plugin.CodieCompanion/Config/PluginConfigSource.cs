namespace Jellyfin.Plugin.CodieCompanion.Config
{
    /// <summary>
    /// Configuration access seam (WAVE3-SPEC §2f): services read the CURRENT configuration
    /// through this instead of caching it, so a Dashboard save is picked up on the next
    /// tick / next connection cycle. <see cref="Changed"/> mirrors Jellyfin's
    /// <c>ConfigurationChanged</c> event (PLATFORM-NOTES §2/§10).
    /// </summary>
    public interface IConfigSource
    {
        /// <summary>Current configuration snapshot — never null; defaults when no plugin instance exists (tests).</summary>
        PluginConfiguration Current { get; }

        /// <summary>Persist a new configuration (fires ConfigurationChanged, which raises <see cref="Changed"/>).</summary>
        void Save(PluginConfiguration configuration);

        /// <summary>Raised after a configuration change is persisted.</summary>
        event EventHandler? Changed;
    }

    /// <summary>
    /// Production <see cref="IConfigSource"/> over the live plugin instance.
    /// <c>BasePlugin&lt;T&gt;</c> is constructed by Jellyfin's PluginManager with no DI
    /// (PLATFORM-NOTES §1), so the instance is reached through
    /// <see cref="CodieCompanionPlugin.Instance"/> — the standard plugin-side pattern.
    /// The <c>ConfigurationChanged</c> subscription is established once, the first time
    /// the plugin instance is materialized.
    /// </summary>
    public sealed class PluginConfigSource : IConfigSource
    {
        private readonly object _sync = new();
        private CodieCompanionPlugin? _attached;

        public event EventHandler? Changed;

        public PluginConfiguration Current
        {
            get
            {
                CodieCompanionPlugin? plugin = CodieCompanionPlugin.Instance;
                if (plugin is null)
                {
                    return new PluginConfiguration();
                }

                Attach(plugin);
                return plugin.Configuration;
            }
        }

        public void Save(PluginConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            CodieCompanionPlugin? plugin = CodieCompanionPlugin.Instance
                ?? throw new InvalidOperationException("no plugin instance — configuration cannot be saved");
            Attach(plugin);
            plugin.UpdateConfiguration(configuration);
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
