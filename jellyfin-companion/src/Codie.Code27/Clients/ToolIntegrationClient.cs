using Codie.Code27.Http;
using Codie.Code27.Models;

namespace Codie.Code27.Clients;

/// <summary>HTTP client for external-tool catalog registration (PUT/GET/DELETE tool-integrations).</summary>
public sealed class ToolIntegrationClient : IToolIntegrationClient, IDisposable
{
    private readonly Code27Transport _transport;

    public ToolIntegrationClient(Code27ClientOptions options, HttpMessageHandler? handler = null, Func<Code27Credentials?>? credentialProvider = null)
    {
        _transport = new Code27Transport(options, handler, credentialProvider);
    }

    public async Task<ToolCatalogRevision> GetCatalogRevisionAsync(string integrationId, CancellationToken cancellationToken = default)
    {
        try
        {
            var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
            {
                Method = HttpMethod.Get,
                PathAndQuery = Path(integrationId),
                Mode = PayloadMode.Empty,
            }, cancellationToken).ConfigureAwait(false));
            return new ToolCatalogRevision(true, JsonRead.GetLong(data, "revision") ?? 0);
        }
        catch (Code27ApiException ex) when (ex.Kind == Code27ErrorKind.NotFound)
        {
            return new ToolCatalogRevision(false, 0);
        }
    }

    public async Task<long> RegisterCatalogAsync(string integrationId, ToolCatalog catalog, long expectedRevision, CancellationToken cancellationToken = default)
    {
        var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Put,
            PathAndQuery = Path(integrationId),
            Mode = PayloadMode.Json,
            Body = ToolCatalogJson.EncodeRegister(catalog, expectedRevision),
            ContentType = "application/json",
        }, cancellationToken).ConfigureAwait(false));
        return JsonRead.GetLong(data, "revision") ?? expectedRevision;
    }

    public async Task<long> EnsureCatalogAsync(string integrationId, ToolCatalog catalog, long? lastWrittenRevision, CancellationToken cancellationToken = default)
    {
        // Verify-before-reconnect: re-read the revision and re-PUT ONLY if drifted.
        var current = await GetCatalogRevisionAsync(integrationId, cancellationToken).ConfigureAwait(false);
        bool drifted = !current.Exists || lastWrittenRevision is null || current.Revision != lastWrittenRevision.Value;
        if (!drifted)
        {
            return current.Revision;
        }

        return await RegisterCatalogAsync(integrationId, catalog, current.Exists ? current.Revision : 0, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteCatalogAsync(string integrationId, CancellationToken cancellationToken = default)
    {
        try
        {
            await _transport.SendAsync(new Code27Request
            {
                Method = HttpMethod.Delete,
                PathAndQuery = Path(integrationId),
                Mode = PayloadMode.Empty,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Code27ApiException ex) when (ex.Kind == Code27ErrorKind.NotFound)
        {
            // Already gone — unpair cleanup is idempotent (F20).
        }
    }

    private static string Path(string integrationId) => "/v1/api/data/user/tool-integrations/" + Uri.EscapeDataString(integrationId);

    public void Dispose() => _transport.Dispose();
}
