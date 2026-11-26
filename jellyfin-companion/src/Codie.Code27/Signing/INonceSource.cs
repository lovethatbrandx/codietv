namespace Codie.Code27.Signing;

/// <summary>Injectable nonce source. One fresh nonce per request attempt (never reused).</summary>
public interface INonceSource
{
    string NextNonce();
}

/// <summary>Default source: a fresh UUID per request, matching local_api.py.</summary>
public sealed class GuidNonceSource : INonceSource
{
    public static readonly GuidNonceSource Instance = new();

    public string NextNonce() => Guid.NewGuid().ToString();
}
