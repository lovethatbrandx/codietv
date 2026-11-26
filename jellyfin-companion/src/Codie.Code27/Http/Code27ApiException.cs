using System.Text;

namespace Codie.Code27.Http;

/// <summary>
/// Typed device error carrying everything the config UI needs (CONFIG-UI-SPEC §11):
/// HTTP status, device error code, and a classification with a distinct signature-rejection
/// state (clock-skew hint) vs credential rejection vs device-busy.
/// </summary>
public sealed class Code27ApiException : Exception
{
    public Code27ApiException(
        string message,
        int? statusCode,
        string? deviceErrorCode,
        Code27ErrorKind kind,
        string? reason = null,
        bool? serverRetryable = null,
        string? responseBody = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        DeviceErrorCode = deviceErrorCode;
        Kind = kind;
        Reason = reason;
        ServerRetryable = serverRetryable;
        ResponseBody = responseBody;
    }

    public int? StatusCode { get; }

    /// <summary>Machine-readable device code (e.g. INVALID_SIGNATURE, DEVICE_BUSY).</summary>
    public string? DeviceErrorCode { get; }

    public Code27ErrorKind Kind { get; }

    /// <summary>Diagnostic reason string from the device error envelope, when present.</summary>
    public string? Reason { get; }

    /// <summary>Server retry hint; never overrides the hard rules (409 / 401 / INVALID_INPUT).</summary>
    public bool? ServerRetryable { get; }

    /// <summary>Raw (truncated) response body for diagnostics.</summary>
    public string? ResponseBody { get; }

    /// <summary>
    /// True for signature rejections: the device validates within ±300 s of its own clock,
    /// so a rejected signature is most often server clock skew, not a wrong secret.
    /// </summary>
    public bool ClockSkewHint => Kind == Code27ErrorKind.SignatureRejection;

    /// <summary>CONFIG-UI-SPEC §11 lastError.kind value.</summary>
    public string UiErrorKind => Code27ErrorClassifier.ToUiErrorKind(Kind, DeviceErrorCode);

    /// <summary>CONFIG-UI-SPEC §11 pair.err-* value (pairing actions only).</summary>
    public string UiPairErrCode => Code27ErrorClassifier.ToUiPairErrCode(Kind, DeviceErrorCode);

    public bool IsRetryable => Code27ErrorClassifier.IsRetryable(Kind, ServerRetryable);

    public static Code27ApiException FromTurnError(int? statusCode, string? code, string? message, string? reason, bool? retryable)
    {
        var kind = Code27ErrorClassifier.Classify(statusCode, code);
        var text = new StringBuilder("chat turn failed");
        if (!string.IsNullOrEmpty(code))
        {
            text.Append(" [").Append(code).Append(']');
        }

        if (!string.IsNullOrEmpty(reason))
        {
            text.Append(" (").Append(reason).Append(')');
        }

        if (!string.IsNullOrEmpty(message))
        {
            text.Append(": ").Append(message);
        }

        return new Code27ApiException(text.ToString(), statusCode, code, kind, reason, retryable);
    }
}
