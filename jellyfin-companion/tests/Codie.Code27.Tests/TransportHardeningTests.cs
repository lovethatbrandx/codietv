using System.Net;
using System.Net.Http;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Retry;
using Codie.Code27.Signing;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// Regression pins for REVIEW-WAVE1 🔴1/🔴4 and 🟡6/🟡8/🟡14: the signed header set as it
/// exits SendOnceAsync, 2xx success:false, response caps, timeout classification,
/// redirect refusal, and non-idempotent retry limits.
/// </summary>
public class TransportHardeningTests
{
    private const string Secret = "s3cr3t-key-ünïcode";

    private static Code27ClientOptions Options(RetryPolicy? retry = null, Code27Credentials? creds = null) => new()
    {
        BaseAddress = new Uri("http://device:8081"),
        Credentials = creds ?? new Code27Credentials { LocalSecret = Secret, UserId = "user-1", AuthScope = AuthScope.Permanent },
        Clock = new TestClock(1_700_000_000),
        NonceSource = new TestNonce(),
        Retry = retry ?? RetryPolicy.None,
    };

    private static string SigOverRecordedRequest(RecordedRequest request, string payloadMode, string bodyHash)
    {
        string pathAndQuery = new Uri(request.Url).PathAndQuery;
        string canonical = string.Join(
            '|',
            request.Method,
            RequestSigner.DecodePath(pathAndQuery),
            "1700000000",
            "nonce-0001",
            payloadMode,
            bodyHash,
            "user-1");
        return RequestSigner.SignHex(canonical, Secret);
    }

    [Fact]
    public async Task Transport_EmptyModeGet_SendsHeadersMatchingIndependentSignature()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
        using var transport = new Code27Transport(Options(), handler);

        await transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/slot?x=%2F1",
            Mode = PayloadMode.Empty,
        }, default);

        var req = Assert.Single(handler.Requests);
        Assert.Equal(Array.Empty<byte>(), req.Body); // empty mode ships no body bytes
        Assert.Equal("1700000000", req.Header("X-Local-Timestamp"));
        Assert.Equal("nonce-0001", req.Header("X-Local-Nonce"));
        Assert.Equal("empty", req.Header("X-Local-Payload-Mode"));
        Assert.Equal(RequestSigner.EmptyBodyHash, req.Header("X-Local-Body-Hash"));
        Assert.Equal("user-1", req.Header("X-Local-User-Id"));
        Assert.Null(req.Header("X-Local-Session-Id"));
        Assert.Equal(
            SigOverRecordedRequest(req, "empty", RequestSigner.EmptyBodyHash),
            req.Header("X-Local-Sig"));
    }

    [Fact]
    public async Task Transport_JsonMode_SignsSha256OfExactBodyBytes()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
        byte[] body = "{\"request_id\":\"same-id\"}"u8.ToArray();
        using var transport = new Code27Transport(Options(), handler);

        await transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Post,
            PathAndQuery = "/v1/api/data/user/chat/turns",
            Mode = PayloadMode.Json,
            Body = body,
            ContentType = "application/json",
        }, default);

        var req = Assert.Single(handler.Requests);
        Assert.Equal("json", req.Header("X-Local-Payload-Mode"));
        // Three-way pin against a FRESH copy of the intended bytes: sent == intended ==
        // hashed/signed. A mutation before hashing fails the copy compare; a mutation
        // between hashing and sending fails header-vs-copy.
        byte[] expected = "{\"request_id\":\"same-id\"}"u8.ToArray();
        Assert.Equal(expected, req.Body);
        Assert.Equal(RequestSigner.Sha256Hex(expected), req.Header("X-Local-Body-Hash"));
        Assert.Equal(
            SigOverRecordedRequest(req, "json", RequestSigner.Sha256Hex(expected)),
            req.Header("X-Local-Sig"));
    }

    [Fact]
    public async Task Transport_SessionCredential_SendsSessionHeader_ExcludedFromSignature()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
        var withSession = Options(creds: new Code27Credentials
        {
            LocalSecret = Secret,
            UserId = "user-1",
            LocalSessionId = "sess-42",
            AuthScope = AuthScope.Session,
        });
        using var transport = new Code27Transport(withSession, handler);

        await transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/system",
            Mode = PayloadMode.Empty,
        }, default);

        var req = Assert.Single(handler.Requests);
        Assert.Equal(Array.Empty<byte>(), req.Body);
        Assert.Equal("sess-42", req.Header("X-Local-Session-Id"));
        // The session id travels as a header only; the canonical excludes it.
        Assert.Equal(SigOverRecordedRequest(req, "empty", RequestSigner.EmptyBodyHash), req.Header("X-Local-Sig"));
    }

    [Fact]
    public async Task MultipartTurn_SignsUnsignedPayloadLiteral_EndToEnd()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{\"turn_id\":\"t1\",\"state\":\"queued\"}}");
        var client = new Code27Client(Options(), handler);
        var request = new ChatTurnRequest
        {
            RequestId = Guid.Parse("2f0e6a4e-9c9e-4b0a-9d4e-1a2b3c4d5e6f"),
            Slot = 1,
            Input = new ImageTextChatInput(ChatTurnJsonTests.Jpeg(), "look"),
            Output = SpeechOutput.Device,
        };

        await client.SubmitChatTurnAsync(request);

        var req = Assert.Single(handler.Requests);
        Assert.Equal("multipart", req.Header("X-Local-Payload-Mode"));
        Assert.Equal(RequestSigner.UnsignedPayload, req.Header("X-Local-Body-Hash"));
        // UNSIGNED-PAYLOAD never covers the body: byte-compare is the only mutation guard.
        Assert.Equal(MultipartChatTurnBody.Build(request).Body, req.Body);
        Assert.Equal(SigOverRecordedRequest(req, "multipart", RequestSigner.UnsignedPayload), req.Header("X-Local-Sig"));
    }

    [Fact]
    public async Task PairConfirm_SuccessFalseAt200_MapsDeviceCodeToWrongCode()
    {
        // clt01.test.mjs:66-72 — the wrong pairing code arrives as HTTP 200 {success:false, code}.
        var handler = new FakeHttpMessageHandler()
            .RespondAlways(request => request.RequestUri!.AbsolutePath switch
            {
                "/v1/api/auth/bootstrap" => FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK, "{\"success\":true,\"data\":{\"user_id\":\"u-1\"}}"),
                "/v1/api/auth/pair/request" => FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK, "{\"success\":true,\"data\":{\"challenge_id\":\"ch-1\",\"expires_at_ms\":1}}"),
                _ => FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK,
                    "{\"success\":false,\"code\":\"PAIR_CODE_INVALID\",\"message\":\"Wrong verification code\",\"data\":{}}"),
            });
        var client = new Code27Client(Options(retry: new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.Zero }), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => client.PairAsync("000000", AuthScope.Permanent));

        Assert.Equal("PAIR_CODE_INVALID", ex.DeviceErrorCode);
        Assert.Equal(Code27ErrorKind.InvalidInput, ex.Kind);
        Assert.Equal("wrong-code", ex.UiPairErrCode);
        Assert.Contains("Wrong verification code", ex.Message);
        // bootstrap + pair/request + exactly one confirm: success:false is terminal.
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task DeviceState_SuccessFalseAt200_ThrowsInsteadOfParsingHealthyGate()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":false,\"code\":\"DEVICE_BUSY\",\"message\":\"busy\"}");
        var client = new Code27Client(Options(), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => client.GetDeviceStateAsync());

        Assert.Equal("DEVICE_BUSY", ex.DeviceErrorCode);
        Assert.Equal(Code27ErrorKind.DeviceBusy, ex.Kind);
        Assert.Equal("device-busy", ex.UiErrorKind);
    }

    [Fact]
    public async Task SuccessFalse_WithNoCode_SurfacesDeviceMessage()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":false,\"message\":\"device said no\"}");
        using var transport = new Code27Transport(Options(), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/system",
            Mode = PayloadMode.Empty,
        }, default));

        Assert.Equal(Code27ErrorKind.Unknown, ex.Kind);
        Assert.Contains("device said no", ex.Message);
        Assert.False(ex.IsRetryable);
    }

    [Fact]
    public async Task EmptyAndNonJson2xx_PassThrough()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var transport = new Code27Transport(Options(), handler);

        var response = await transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Delete,
            PathAndQuery = "/v1/api/data/user/conversation/context",
            Mode = PayloadMode.Empty,
        }, default);

        Assert.Equal(204, response.StatusCode);
    }

    [Fact]
    public async Task HandlerCancellation_WithoutCallerCancel_ClassifiesAsTimeout()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => throw new TaskCanceledException());
        using var transport = new Code27Transport(Options(), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/system",
            Mode = PayloadMode.Empty,
        }, default));

        Assert.Equal(Code27ErrorKind.Timeout, ex.Kind);
        Assert.True(ex.IsRetryable);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CallerCancellation_PropagatesAsCancellation_NotATypedException()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
        using var transport = new Code27Transport(Options(), handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/system",
            Mode = PayloadMode.Empty,
        }, cts.Token));

        Assert.IsNotType<Code27ApiException>(ex);
    }

    [Fact]
    public async Task ResponseOverCap_DeclaredContentLength_ThrowsWithoutReading()
    {
        var payload = new string('x', (8 * 1024 * 1024) + 1);
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, payload);
        using var transport = new Code27Transport(Options(), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/system",
            Mode = PayloadMode.Empty,
        }, default));

        Assert.Equal("RESPONSE_TOO_LARGE", ex.DeviceErrorCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ResponseOverCap_ChunkedWithoutContentLength_ThrowsMidRead()
    {
        var payload = new byte[(8 * 1024 * 1024) + 1];
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ChunkedContent(payload) });
        using var transport = new Code27Transport(Options(), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/system",
            Mode = PayloadMode.Empty,
        }, default));

        Assert.Equal("RESPONSE_TOO_LARGE", ex.DeviceErrorCode);
    }

    [Fact]
    public async Task ErrorResponse_ResponseBody_MatchesTruncatedComment()
    {
        var longBody = "{\"code\":\"INVALID_INPUT\",\"message\":\"" + new string('m', 2000) + "\"}";
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.BadRequest, longBody);
        using var transport = new Code27Transport(Options(), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/system",
            Mode = PayloadMode.Empty,
        }, default));

        Assert.NotNull(ex.ResponseBody);
        Assert.True(ex.ResponseBody!.Length <= 512, $"ResponseBody was {ex.ResponseBody.Length} chars");
    }

    [Fact]
    public void Transport_RejectsRedirectingHandlers()
    {
        var options = Options();
        Assert.Throws<ArgumentException>(() => new Code27Transport(options, new SocketsHttpHandler { AllowAutoRedirect = true }));
        Assert.Throws<ArgumentException>(() => new Code27Transport(options, new HttpClientHandler { AllowAutoRedirect = true }));
    }

    [Fact]
    public void Transport_AcceptsNonRedirectingInjectedHandler_WithoutOwningIt()
    {
        var handler = new TrackingHandler();
        using (var transport = new Code27Transport(Options(), new SocketsHttpHandler { AllowAutoRedirect = false }))
        {
            _ = transport;
        }

        using (var transport = new Code27Transport(Options(), handler))
        {
            transport.Dispose();
        }

        Assert.False(handler.Disposed, "an injected handler belongs to the caller, not the transport");
    }

    [Fact]
    public async Task PairConfirm_TransientFailure_IsNeverRetried()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondAlways(request => request.RequestUri!.AbsolutePath switch
            {
                "/v1/api/auth/bootstrap" => FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK, "{\"success\":true,\"data\":{\"user_id\":\"u-1\"}}"),
                "/v1/api/auth/pair/request" => FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK, "{\"success\":true,\"data\":{\"challenge_id\":\"ch-1\",\"expires_at_ms\":1}}"),
                _ => FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\"}"),
            });
        var client = new Code27Client(
            Options(retry: new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.Zero }), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => client.PairAsync("123456", AuthScope.Permanent));

        Assert.Equal(Code27ErrorKind.ServiceNotReady, ex.Kind);
        // A lost confirm response must not be replayed: bootstrap + request + ONE confirm.
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task CancelTurn_TransientFailure_IsNeverRetried()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\"}");
        var client = new Code27Client(
            Options(retry: new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.Zero }), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => client.CancelChatTurnAsync("t"));

        Assert.Equal(Code27ErrorKind.ServiceNotReady, ex.Kind);
        Assert.Single(handler.Requests);
    }

    /// <summary>HttpContent with unknown length so the streaming cap path (not Content-Length) is exercised.</summary>
    private sealed class ChunkedContent : HttpContent
    {
        private readonly byte[] _payload;

        public ChunkedContent(byte[] payload) => _payload = payload;

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
            => stream.WriteAsync(_payload, 0, _payload.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    private sealed class TrackingHandler : HttpMessageHandler
    {
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("not used");

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
