using Codie.Code27.Http;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// REVIEW-WAVE1 🟡14: the §11 error-mapping matrices — every pair.err-* value producible,
/// code-first classification of the 2xx success:false pairing shapes, and the lastError kinds.
/// </summary>
public class ErrorMappingTests
{
    [Theory]
    [InlineData(Code27ErrorKind.Network, null, "unreachable")]
    [InlineData(Code27ErrorKind.Timeout, null, "unreachable")]
    [InlineData(Code27ErrorKind.DeviceBusy, "DEVICE_BUSY", "device-busy")]
    [InlineData(Code27ErrorKind.RateLimited, "TURN_LIMIT", "device-busy")]
    [InlineData(Code27ErrorKind.SignatureRejection, "INVALID_SIGNATURE", "clock-skew")]
    [InlineData(Code27ErrorKind.SignatureRejection, "REQUEST_EXPIRED", "clock-skew")]
    [InlineData(Code27ErrorKind.CapabilityRequired, "CAPABILITY_REQUIRED", "firmware-too-old")]
    [InlineData(Code27ErrorKind.CredentialRejection, "LOCAL_SECRET_NOT_INITIALIZED", "not-signed-in")]
    [InlineData(Code27ErrorKind.CredentialRejection, "NOT_SIGNED_IN", "not-signed-in")]
    [InlineData(Code27ErrorKind.CredentialRejection, "DEVICE_NOT_SIGNED_IN", "not-signed-in")]
    [InlineData(Code27ErrorKind.InvalidInput, "PAIRING_CODE_INVALID", "wrong-code")]
    [InlineData(Code27ErrorKind.InvalidInput, "PAIR_CODE_INVALID", "wrong-code")]
    [InlineData(Code27ErrorKind.InvalidInput, "INVALID_CODE", "wrong-code")]
    [InlineData(Code27ErrorKind.InvalidInput, null, "wrong-code")]
    [InlineData(Code27ErrorKind.CredentialRejection, "LOCAL_SECRET_MISMATCH", "wrong-code")]
    [InlineData(Code27ErrorKind.Unknown, "PAIRING_CODE_EXPIRED", "code-expired")]
    [InlineData(Code27ErrorKind.Unknown, "PAIRING_CODE_USED", "code-expired")]
    [InlineData(Code27ErrorKind.Unknown, "CHALLENGE_EXPIRED", "code-expired")]
    [InlineData(Code27ErrorKind.Unknown, "something-else", "other")]
    public void ToUiPairErrCode_MapsEverySpecValue(Code27ErrorKind kind, string? deviceCode, string expected)
    {
        Assert.Equal(expected, Code27ErrorClassifier.ToUiPairErrCode(kind, deviceCode));
    }

    [Theory]
    // The device answers wrong pairing codes as 400 AND as 200 {success:false, code} —
    // the code, not the status, must drive the classification.
    [InlineData(400, "PAIRING_CODE_INVALID")]
    [InlineData(200, "PAIRING_CODE_INVALID")]
    [InlineData(200, "PAIR_CODE_INVALID")]
    [InlineData(400, "INVALID_CODE")]
    [InlineData(200, "PAIRING_CODE_EXPIRED")]
    [InlineData(200, "CHALLENGE_EXPIRED")]
    public void Classify_PairingCodes_AreTerminalInvalidInput(int status, string code)
    {
        var kind = Code27ErrorClassifier.Classify(status, code);
        Assert.Equal(Code27ErrorKind.InvalidInput, kind);
        Assert.False(Code27ErrorClassifier.IsRetryable(kind));
    }

    [Theory]
    [InlineData(Code27ErrorKind.SignatureRejection, "REQUEST_EXPIRED", "clock-skew")]
    [InlineData(Code27ErrorKind.SignatureRejection, "INVALID_SIGNATURE", "signature")]
    [InlineData(Code27ErrorKind.SignatureRejection, "NONCE_REUSED", "signature")]
    [InlineData(Code27ErrorKind.Network, null, "network")]
    [InlineData(Code27ErrorKind.Timeout, null, "timeout")]
    [InlineData(Code27ErrorKind.DeviceBusy, "DEVICE_BUSY", "device-busy")]
    [InlineData(Code27ErrorKind.Conflict, "REQUEST_ID_CONFLICT", "conflict")]
    [InlineData(Code27ErrorKind.CredentialRejection, "LOCAL_SESSION_EXPIRED", "other")]
    public void ToUiErrorKind_StaysWithinSpecEnum(Code27ErrorKind kind, string? deviceCode, string expected)
    {
        Assert.Equal(expected, Code27ErrorClassifier.ToUiErrorKind(kind, deviceCode));
    }

    [Fact]
    public void RetryRules_409AndCredentialFamily_NeverRetry()
    {
        Assert.False(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.Conflict, serverRetryable: true));
        Assert.False(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.SignatureRejection));
        Assert.False(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.CredentialRejection));
        Assert.False(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.InvalidInput, serverRetryable: true));
        Assert.False(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.DeviceBusy));
        Assert.False(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.Unknown));
        Assert.True(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.Network));
        Assert.True(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.Timeout));
        Assert.True(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.ServiceNotReady));
        Assert.True(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.RateLimited));
    }
}
