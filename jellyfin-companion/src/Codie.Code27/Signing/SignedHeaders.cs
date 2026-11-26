namespace Codie.Code27.Signing;

/// <summary>
/// The signed request identity: canonical string plus the values that travel in
/// X-Local-* headers (HTTP) or query params (WebSocket).
/// </summary>
public sealed record SignedHeaders(
    string Signature,
    string Timestamp,
    string Nonce,
    string PayloadMode,
    string BodyHash,
    string UserId,
    string? SessionId,
    string Canonical);
