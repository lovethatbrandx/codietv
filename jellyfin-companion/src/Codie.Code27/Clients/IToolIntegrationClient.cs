using Codie.Code27.Models;

namespace Codie.Code27.Clients;

/// <summary>
/// External-tool catalog registration (STRUCTURE.md §3.1). Optimistic locking via
/// expected_revision; 404 on GET means "create at revision 0".
/// </summary>
public interface IToolIntegrationClient
{
    /// <summary>GET revision; 404 → <c>(Exists: false, Revision: 0)</c>.</summary>
    Task<ToolCatalogRevision> GetCatalogRevisionAsync(string integrationId, CancellationToken cancellationToken = default);

    /// <summary>PUT the catalog with expected_revision optimistic lock; returns the new device revision.</summary>
    Task<long> RegisterCatalogAsync(string integrationId, ToolCatalog catalog, long expectedRevision, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verify-before-reconnect: re-read the device revision via GET and re-PUT ONLY if drifted
    /// (revision changed or catalog absent) — never blindly re-PUT. Returns the current revision.
    /// </summary>
    Task<long> EnsureCatalogAsync(string integrationId, ToolCatalog catalog, long? lastWrittenRevision, CancellationToken cancellationToken = default);

    /// <summary>DELETE the catalog (unpair cleanup F20).</summary>
    Task DeleteCatalogAsync(string integrationId, CancellationToken cancellationToken = default);
}
