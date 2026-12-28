namespace Codie.Companion.Core.Config
{
    /// <summary>
    /// Configuration access seam (WAVE3-SPEC §2f): services read the CURRENT configuration
    /// through this instead of caching it, so a Dashboard save is picked up on the next
    /// tick / next connection cycle. <see cref="Changed"/> mirrors Jellyfin's
    /// <c>ConfigurationChanged</c> event on the Jellyfin host (PLATFORM-NOTES §2/§10) and
    /// the post-save notification on the Plex host (PLEX-ARCHITECTURE §3.8).
    /// </summary>
    public interface IConfigSource
    {
        /// <summary>Current configuration snapshot — never null; defaults when no host config exists (tests).</summary>
        CodieSettings Current { get; }

        /// <summary>Persist a new configuration (MUST fire <see cref="Changed"/> on success — §2f next-tick semantics).</summary>
        void Save(CodieSettings configuration);

        /// <summary>Raised after a configuration change is persisted.</summary>
        event EventHandler? Changed;
    }
}
