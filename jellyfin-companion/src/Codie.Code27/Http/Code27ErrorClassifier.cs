namespace Codie.Code27.Http;

/// <summary>
/// Maps HTTP status + device error code to <see cref="Code27ErrorKind"/> and the
/// retry decision. Hard rules (STRUCTURE.md §3.1 / Q12): NEVER retry on 409;
/// 401-family and INVALID_INPUT are terminal regardless of any server hint.
/// </summary>
public static class Code27ErrorClassifier
{
    public static Code27ErrorKind Classify(int? statusCode, string? deviceErrorCode)
    {
        if (!string.IsNullOrEmpty(deviceErrorCode))
        {
            switch (deviceErrorCode)
            {
                case "INVALID_SIGNATURE":
                case "REQUEST_EXPIRED":
                case "NONCE_REUSED":
                    return Code27ErrorKind.SignatureRejection;

                case "UNAUTHORIZED":
                case "LOCAL_SECRET_MISMATCH":
                case "LOCAL_SECRET_NOT_INITIALIZED":
                case "LOCAL_USER_MISMATCH":
                case "LOCAL_SESSION_EXPIRED":
                case "MASTER_CREDENTIAL_REQUIRED":
                case "DEVICE_PROOF_MISMATCH":
                    return Code27ErrorKind.CredentialRejection;

                case "DEVICE_BUSY":
                case "DEVICE_INTERRUPTED":
                case "DEVICE_BLOCKED":
                case "AMBIENT_MODE_BLOCKED":
                    return Code27ErrorKind.DeviceBusy;

                case "REQUEST_ID_CONFLICT":
                case "INTEGRATION_REVISION_CONFLICT":
                    return Code27ErrorKind.Conflict;

                case "PAYLOAD_MODE_MISMATCH":
                    return Code27ErrorKind.PayloadModeMismatch;

                case "IMAGE_TOO_LARGE":
                case "ATTACHMENT_TOO_LARGE":
                case "BODY_TOO_LARGE":
                case "REQUEST_TOO_LARGE":
                    return Code27ErrorKind.ImageTooLarge;

                case "CAPABILITY_REQUIRED":
                    return Code27ErrorKind.CapabilityRequired;

                case "SERVICE_NOT_READY":
                    return Code27ErrorKind.ServiceNotReady;

                case "TURN_LIMIT":
                    return Code27ErrorKind.RateLimited;

                case "TURN_NOT_FOUND":
                    return Code27ErrorKind.NotFound;

                case "INVALID_INPUT":
                case "INVALID_BODY":
                case "INVALID_ARGUMENT":
                case "INVALID_TURN_STATE":
                case "SLOT_MISMATCH":
                case "UNSUPPORTED_INPUT":
                case "UNSUPPORTED_OUTPUT":
                case "UNSUPPORTED_AUDIO_FORMAT":
                case "UNSUPPORTED_MEDIA_TYPE":
                case "UNSUPPORTED_FIELD":

                // Pairing-code rejections: the device answers both 400-shape and
                // 200 {success:false}-shape (clt01.test.mjs:44,67; client_test.go:27),
                // so classify by code — a 200 status must not degrade to Unknown.
                case "PAIRING_CODE_INVALID":
                case "PAIR_CODE_INVALID":
                case "INVALID_CODE":
                case "PAIRING_CODE_EXPIRED":
                case "PAIRING_CODE_USED":
                case "CHALLENGE_EXPIRED":
                    return Code27ErrorKind.InvalidInput;
            }
        }

        return statusCode switch
        {
            null => Code27ErrorKind.Unknown,
            400 => Code27ErrorKind.InvalidInput,
            401 => Code27ErrorKind.CredentialRejection,
            403 => Code27ErrorKind.CapabilityRequired,
            404 => Code27ErrorKind.NotFound,
            409 => Code27ErrorKind.Conflict,
            413 => Code27ErrorKind.ImageTooLarge,
            429 => Code27ErrorKind.RateLimited,
            503 => Code27ErrorKind.ServiceNotReady,
            >= 500 => Code27ErrorKind.ServiceNotReady,
            _ => Code27ErrorKind.Unknown,
        };
    }

    /// <summary>
    /// Transport retry decision. Hard rules win over the server's retryable hint:
    /// 409 never retries; signature/credential rejections and INVALID_INPUT never retry.
    /// </summary>
    public static bool IsRetryable(Code27ErrorKind kind, bool? serverRetryable = null)
    {
        if (serverRetryable == false)
        {
            return false;
        }

        return kind switch
        {
            Code27ErrorKind.Network => true,
            Code27ErrorKind.Timeout => true,
            Code27ErrorKind.ServiceNotReady => true,
            Code27ErrorKind.RateLimited => true,
            _ => false,
        };
    }

    /// <summary>CONFIG-UI-SPEC §11 lastError.kind values.</summary>
    public static string ToUiErrorKind(Code27ErrorKind kind, string? deviceErrorCode) => kind switch
    {
        Code27ErrorKind.Network => "network",
        Code27ErrorKind.Timeout => "timeout",
        Code27ErrorKind.DeviceBusy => "device-busy",
        Code27ErrorKind.Conflict => "conflict",
        Code27ErrorKind.SignatureRejection => deviceErrorCode == "REQUEST_EXPIRED" ? "clock-skew" : "signature",
        _ => "other",
    };

    /// <summary>
    /// CONFIG-UI-SPEC §11 pair.err-* values for the Pair/Begin and Pair/Confirm actions.
    /// Best-effort mapping: the raw status + device code stay on the exception so the
    /// controller can refine (device pairing codes vary across firmware).
    /// </summary>
    public static string ToUiPairErrCode(Code27ErrorKind kind, string? deviceErrorCode) => (kind, deviceErrorCode) switch
    {
        (Code27ErrorKind.Network or Code27ErrorKind.Timeout, _) => "unreachable",
        (Code27ErrorKind.DeviceBusy, _) => "device-busy",
        (Code27ErrorKind.RateLimited, _) => "device-busy",
        (Code27ErrorKind.SignatureRejection, _) => "clock-skew",
        (Code27ErrorKind.CapabilityRequired, _) => "firmware-too-old",
        (_, "LOCAL_SECRET_NOT_INITIALIZED" or "NOT_SIGNED_IN" or "DEVICE_NOT_SIGNED_IN") => "not-signed-in",
        (_, "REQUEST_EXPIRED" or "CHALLENGE_EXPIRED" or "PAIRING_CODE_EXPIRED" or "PAIRING_CODE_USED" or "code-expired") => "code-expired",
        (Code27ErrorKind.CredentialRejection or Code27ErrorKind.InvalidInput, _) => "wrong-code",
        _ => "other",
    };
}
