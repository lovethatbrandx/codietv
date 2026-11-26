using System.Net;
using Codie.Code27.Http;
using Codie.Code27.Retry;
using Codie.Code27.Signing;
using Xunit;

namespace Codie.Code27.Tests;

public class RetryPolicyTests
{
    private static readonly Code27Credentials Creds = new()
    {
        LocalSecret = "s3cr3t-key-ünïcode",
        UserId = "user-1",
        AuthScope = AuthScope.Permanent,
    };

    private static Code27Transport Transport(FakeHttpMessageHandler handler, RetryPolicy? retry = null)
    {
        var options = new Code27ClientOptions
        {
            BaseAddress = new Uri("http://device:8081"),
            Credentials = Creds,
            Retry = retry ?? new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.Zero },
            Clock = new TestClock(),
            NonceSource = new TestNonce(),
        };
        return new Code27Transport(options, handler);
    }

    private static Code27Request JsonWrite(string body) => new()
    {
        Method = HttpMethod.Post,
        PathAndQuery = "/v1/api/data/user/chat/turns",
        Mode = PayloadMode.Json,
        Body = System.Text.Encoding.UTF8.GetBytes(body),
        ContentType = "application/json",
    };

    [Fact]
    public async Task Conflict409_IsTerminal_NoRetry()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.Conflict, "{\"code\":\"REQUEST_ID_CONFLICT\",\"message\":\"conflict\"}");
        using var transport = Transport(handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(JsonWrite("{\"request_id\":\"x\"}"), default));

        Assert.Equal(Code27ErrorKind.Conflict, ex.Kind);
        Assert.Equal(409, ex.StatusCode);
        Assert.Equal("REQUEST_ID_CONFLICT", ex.DeviceErrorCode);
        Assert.False(ex.IsRetryable);
        Assert.Single(handler.Requests); // never retried
    }

    [Fact]
    public async Task SignatureRejection401_IsTerminal_WithClockSkewHint()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.Unauthorized, "{\"code\":\"INVALID_SIGNATURE\",\"message\":\"bad sig\"}");
        using var transport = Transport(handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(JsonWrite("{}"), default));

        Assert.Equal(Code27ErrorKind.SignatureRejection, ex.Kind);
        Assert.True(ex.ClockSkewHint);
        Assert.Equal("signature", ex.UiErrorKind);
        Assert.False(ex.IsRetryable);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CredentialRejection401_IsTerminal_NoClockSkewHint()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.Unauthorized, "{\"code\":\"LOCAL_SECRET_MISMATCH\",\"message\":\"wrong secret\"}");
        using var transport = Transport(handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(JsonWrite("{}"), default));

        Assert.Equal(Code27ErrorKind.CredentialRejection, ex.Kind);
        Assert.False(ex.ClockSkewHint);
        Assert.False(ex.IsRetryable);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task InvalidInput400_IsTerminal()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.BadRequest, "{\"code\":\"INVALID_INPUT\",\"message\":\"nope\"}");
        using var transport = Transport(handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(JsonWrite("{}"), default));

        Assert.Equal(Code27ErrorKind.InvalidInput, ex.Kind);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ServiceNotReady503_Retries_WithByteIdenticalBody_AndFreshNonce()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\",\"message\":\"booting\"}")
            .Respond(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\",\"message\":\"booting\"}")
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
        using var transport = Transport(handler);

        var response = await transport.SendAsync(JsonWrite("{\"request_id\":\"same-id\"}"), default);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal(3, handler.Requests.Count);
        // Idempotent retry: byte-identical body, fresh nonce + signature per attempt.
        Assert.Equal(handler.Requests[0].Body, handler.Requests[1].Body);
        Assert.Equal(handler.Requests[1].Body, handler.Requests[2].Body);
        Assert.Equal("{\"request_id\":\"same-id\"}", handler.Requests[0].BodyText);
        Assert.NotEqual(handler.Requests[0].Header("X-Local-Nonce"), handler.Requests[1].Header("X-Local-Nonce"));
        Assert.NotEqual(handler.Requests[1].Header("X-Local-Nonce"), handler.Requests[2].Header("X-Local-Nonce"));
        Assert.NotEqual(handler.Requests[0].Header("X-Local-Sig"), handler.Requests[1].Header("X-Local-Sig"));
    }

    [Fact]
    public async Task ServiceNotReady_ExhaustsAttempts_ThenThrows()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\"}")
            .Respond(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\"}")
            .Respond(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\"}");
        using var transport = Transport(handler, new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.Zero });

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(JsonWrite("{}"), default));

        Assert.Equal(Code27ErrorKind.ServiceNotReady, ex.Kind);
        Assert.Equal(3, handler.Requests.Count); // all attempts consumed, then terminal
    }

    [Fact]
    public async Task ServerRetryableFalse_OverridesTransientStatus_ToTerminal()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\",\"retryable\":false}");
        using var transport = Transport(handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(JsonWrite("{}"), default));

        Assert.False(ex.IsRetryable);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task MaxAttemptsOne_NeverRetries_Transient()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond((HttpStatusCode)429, "{\"code\":\"TURN_LIMIT\"}");
        using var transport = Transport(handler, RetryPolicy.None);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(JsonWrite("{}"), default));

        Assert.Equal(Code27ErrorKind.RateLimited, ex.Kind);
        Assert.True(ex.IsRetryable); // policy would allow it...
        Assert.Single(handler.Requests); // ...but MaxAttempts=1 forbids the retry
    }

    [Fact]
    public void Classifier_MapsDeviceBusyFamily()
    {
        foreach (var code in new[] { "DEVICE_BUSY", "DEVICE_INTERRUPTED", "DEVICE_BLOCKED", "AMBIENT_MODE_BLOCKED" })
        {
            Assert.Equal(Code27ErrorKind.DeviceBusy, Code27ErrorClassifier.Classify(409, code));
            Assert.False(Code27ErrorClassifier.IsRetryable(Code27ErrorKind.DeviceBusy));
        }

        Assert.Equal("device-busy", Code27ErrorClassifier.ToUiErrorKind(Code27ErrorKind.DeviceBusy, "DEVICE_BUSY"));
    }
}
