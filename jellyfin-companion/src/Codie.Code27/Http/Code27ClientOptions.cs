using Codie.Code27.Retry;
using Codie.Code27.Signing;

namespace Codie.Code27.Http;

/// <summary>
/// Transport-level configuration. Credentials are nullable so the pairing flow can run
/// before any credential exists; every signed call requires them.
/// </summary>
public sealed class Code27ClientOptions
{
    /// <summary>Device base URL, e.g. http://192.168.1.253:8081 — no /v1/api prefix (local_api.py rule).</summary>
    public required Uri BaseAddress { get; init; }

    public Code27Credentials? Credentials { get; init; }

    public ICode27Clock Clock { get; init; } = SystemCode27Clock.Instance;

    public INonceSource NonceSource { get; init; } = GuidNonceSource.Instance;

    public RetryPolicy Retry { get; init; } = RetryPolicy.Default;

    /// <summary>Per-request timeout (local_api.py uses 30 s; uploads 120 s).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Q1 switch: how multipart bodies are signed (UNSIGNED-PAYLOAD vs real hash).</summary>
    public MultipartBodyHashMode MultipartHashMode { get; init; } = MultipartBodyHashMode.UnsignedPayload;

    public void Validate()
    {
        string scheme = BaseAddress.Scheme;
        if (scheme is not ("http" or "https"))
        {
            throw new ArgumentException($"device URL must be http or https, got '{scheme}'", nameof(BaseAddress));
        }

        if (!string.IsNullOrEmpty(BaseAddress.Query) || !string.IsNullOrEmpty(BaseAddress.Fragment))
        {
            throw new ArgumentException("device URL must not carry a query or fragment", nameof(BaseAddress));
        }

        // local_api.py rejects a base URL with a path outright; a silently stripped path
        // (BuildUri) would misroute every request while looking accepted.
        string path = BaseAddress.AbsolutePath;
        if (!string.IsNullOrEmpty(path) && path != "/")
        {
            throw new ArgumentException(
                $"device URL must not carry a path (got '{path}') — use http://DEVICE_IP:8081 without an API path",
                nameof(BaseAddress));
        }
    }
}
