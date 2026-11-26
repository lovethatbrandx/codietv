namespace Codie.Code27.Http;

/// <summary>
/// Failure classification for device calls. Distinct categories required by
/// CONFIG-UI-SPEC §11: signature rejection (clock-skew hint) vs credential
/// rejection vs device-busy are separate states, never collapsed into "auth error".
/// </summary>
public enum Code27ErrorKind
{
    Unknown = 0,

    /// <summary>Transport-level failure (refused, DNS, reset, TLS). Retryable.</summary>
    Network,

    /// <summary>Request exceeded the client-side request timeout. Retryable.</summary>
    Timeout,

    /// <summary>
    /// The device rejected the signature itself (INVALID_SIGNATURE / REQUEST_EXPIRED /
    /// NONCE_REUSED). Prime suspect is clock skew — the device tolerance is ±300 s. Not retryable.
    /// </summary>
    SignatureRejection,

    /// <summary>
    /// The credential is wrong or no longer valid (UNAUTHORIZED, LOCAL_SECRET_MISMATCH,
    /// LOCAL_SESSION_EXPIRED, LOCAL_USER_MISMATCH, DEVICE_PROOF_MISMATCH). Re-pair. Not retryable.
    /// </summary>
    CredentialRejection,

    /// <summary>
    /// DEVICE_BUSY / DEVICE_INTERRUPTED / DEVICE_BLOCKED / AMBIENT_MODE_BLOCKED:
    /// the device runs one turn at a time and refuses or kills turns. Ambient reactions
    /// drop silently and back off one full cooldown. Not retryable within the request.
    /// </summary>
    DeviceBusy,

    /// <summary>409: idempotency conflict (REQUEST_ID_CONFLICT) or revision conflict. NEVER transport-retried.</summary>
    Conflict,

    /// <summary>Terminal validation failure (INVALID_INPUT / INVALID_BODY / UNSUPPORTED_* / INVALID_TURN_STATE). Not retryable.</summary>
    InvalidInput,

    /// <summary>
    /// PAYLOAD_MODE_MISMATCH: the device disagrees about how the body was signed —
    /// the Q1 multipart probe surface. Not retryable (retrying the same shape loses again).
    /// </summary>
    PayloadModeMismatch,

    /// <summary>413 family (IMAGE_TOO_LARGE / ATTACHMENT_TOO_LARGE / BODY_TOO_LARGE / REQUEST_TOO_LARGE).</summary>
    ImageTooLarge,

    /// <summary>403 CAPABILITY_REQUIRED: firmware floor (F18) or capability gate.</summary>
    CapabilityRequired,

    /// <summary>503 SERVICE_NOT_READY / 5xx family: transient device-side state. Retryable.</summary>
    ServiceNotReady,

    /// <summary>429 / TURN_LIMIT: transient. Retryable with backoff.</summary>
    RateLimited,

    /// <summary>404 (TURN_NOT_FOUND, unknown integration, missing card).</summary>
    NotFound,
}
