namespace Codie.Code27.Http;

/// <summary>
/// One device request as exact bytes. The body is serialized ONCE (including the
/// request_id) and reused byte-identically across retry attempts; only the nonce,
/// timestamp, and signature change per attempt.
/// </summary>
public sealed class Code27Request
{
    public required HttpMethod Method { get; init; }

    /// <summary>Absolute path including /v1/api, optional query. Query is excluded from the signature.</summary>
    public required string PathAndQuery { get; init; }

    public PayloadMode Mode { get; init; } = PayloadMode.Empty;

    /// <summary>Exact body bytes. Null means an empty body (sha256("") body hash).</summary>
    public byte[]? Body { get; init; }

    public string? ContentType { get; init; }

    /// <summary>False for the pairing endpoints (public, unsigned) — local_api.py public=True.</summary>
    public bool Signed { get; init; } = true;

    /// <summary>
    /// False for non-idempotent writes (pair/request, pair/confirm, turn cancel): a lost
    /// response must not be retried — the reference never auto-retries writes
    /// (local_api.py:216). Idempotent bodies (chat turns carry request_id) stay true.
    /// </summary>
    public bool Idempotent { get; init; } = true;

    /// <summary>Per-request override of the client-level multipart hash mode (Q1).</summary>
    public MultipartBodyHashMode? MultipartHashMode { get; init; }
}

public sealed record Code27Response(int StatusCode, byte[] BodyBytes)
{
    public string BodyText => System.Text.Encoding.UTF8.GetString(BodyBytes);
}
