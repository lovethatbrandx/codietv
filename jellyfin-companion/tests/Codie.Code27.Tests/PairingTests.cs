using System.Net;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Retry;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// Regression pins for REVIEW-WAVE1 🔴2: user_id comes from bootstrap and survives the
/// Begin→Confirm split (CONFIG-UI-SPEC §11), signed-out is derived from an empty bootstrap
/// user_id, and a failed confirm keeps the flow retryable on the same challenge.
/// </summary>
public class PairingTests
{
    private static Code27Client Client(FakeHttpMessageHandler handler) => new(
        new Code27ClientOptions
        {
            BaseAddress = new Uri("http://device:8081"),
            Clock = new TestClock(),
            NonceSource = new TestNonce(),
            Retry = RetryPolicy.None,
        },
        handler);

    private static FakeHttpMessageHandler PairingFlow(
        string bootstrapBody,
        string confirmBody,
        Func<int, HttpResponseMessage>? confirm = null)
    {
        var handler = new FakeHttpMessageHandler();
        int confirms = 0;
        handler.RespondAlways(request => request.RequestUri!.AbsolutePath switch
        {
            "/v1/api/auth/bootstrap" => FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, bootstrapBody),
            "/v1/api/auth/pair/request" => FakeHttpMessageHandler.JsonResponse(
                HttpStatusCode.OK, "{\"success\":true,\"data\":{\"challenge_id\":\"ch-1\",\"expires_at_ms\":1}}"),
            _ => confirm is null
                ? FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, confirmBody)
                : confirm(++confirms),
        });
        return handler;
    }

    private const string Bootstrap =
        "{\"success\":true,\"data\":{\"user_id\":\"u-1\"}}";

    // clt01.test.mjs:33 — the confirm payload never carries user_id.
    private const string ConfirmOk =
        "{\"success\":true,\"data\":{\"local_secret\":\"sec\",\"local_session_id\":\"sid\",\"local_session_expires_at_ms\":9,\"auth_scope\":\"permanent\"}}";

    [Fact]
    public async Task BeginThenConfirm_TakesUserIdFromBootstrap()
    {
        var client = Client(PairingFlow(Bootstrap, ConfirmOk));

        var challenge = await client.BeginPairingAsync();
        var creds = await client.ConfirmPairingAsync(challenge.ChallengeId, "123456", AuthScope.Permanent);

        Assert.Equal("u-1", challenge.UserId);
        Assert.Equal("u-1", creds.UserId);
        Assert.Equal("sec", creds.LocalSecret);
    }

    [Fact]
    public async Task CombinedPair_TakesUserIdFromBootstrap()
    {
        var client = Client(PairingFlow(Bootstrap, ConfirmOk));

        var creds = await client.PairAsync("123456", AuthScope.Permanent);

        Assert.Equal("u-1", creds.UserId);
    }

    [Fact]
    public async Task Begin_BootstrapWithoutUser_ThrowsNotSignedIn()
    {
        // The real signed-out signal:200 bootstrap with no user_id (clt01.test.mjs:98-104).
        var client = Client(PairingFlow("{\"success\":true,\"data\":{}}", ConfirmOk));

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => client.BeginPairingAsync());

        Assert.Equal("DEVICE_NOT_SIGNED_IN", ex.DeviceErrorCode);
        Assert.Equal(Code27ErrorKind.CredentialRejection, ex.Kind);
        Assert.Equal("not-signed-in", ex.UiPairErrCode);
    }

    [Fact]
    public async Task Confirm_WithoutBegin_FailsLoudly()
    {
        var client = Client(PairingFlow(Bootstrap, ConfirmOk));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.ConfirmPairingAsync("ch-1", "123456", AuthScope.Permanent));
    }

    [Fact]
    public async Task FailedConfirm_KeepsSameChallengeRetryable()
    {
        // §3.1 wrong-code overlay: the user re-enters the code on the SAME challenge —
        // the bootstrap identity must survive a failed confirm.
        var handler = PairingFlow(
            Bootstrap,
            confirmBody: string.Empty,
            confirm: attempt => attempt == 1
                ? FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK,
                    "{\"success\":false,\"code\":\"PAIRING_CODE_INVALID\",\"message\":\"Wrong verification code\",\"data\":{}}")
                : FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, ConfirmOk));
        var client = Client(handler);

        var challenge = await client.BeginPairingAsync();
        var ex = await Assert.ThrowsAsync<Code27ApiException>(
            () => client.ConfirmPairingAsync(challenge.ChallengeId, "000000", AuthScope.Permanent));
        Assert.Equal("wrong-code", ex.UiPairErrCode);

        var creds = await client.ConfirmPairingAsync(challenge.ChallengeId, "123456", AuthScope.Permanent);

        Assert.Equal("u-1", creds.UserId);
    }

    [Fact]
    public async Task Begin_ClearsStalePendingIdentity()
    {
        int bootstraps = 0;
        var handler = new FakeHttpMessageHandler();
        handler.RespondAlways(request => request.RequestUri!.AbsolutePath switch
        {
            "/v1/api/auth/bootstrap" => FakeHttpMessageHandler.JsonResponse(
                HttpStatusCode.OK, ++bootstraps == 1 ? Bootstrap : "{\"success\":true,\"data\":{}}"),
            "/v1/api/auth/pair/request" => FakeHttpMessageHandler.JsonResponse(
                HttpStatusCode.OK, "{\"success\":true,\"data\":{\"challenge_id\":\"ch-1\",\"expires_at_ms\":1}}"),
            _ => FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, ConfirmOk),
        });
        var client = Client(handler);

        await client.BeginPairingAsync(); // pending = u-1

        // A second Begin that fails must not leave the first flow's identity pending.
        await Assert.ThrowsAsync<Code27ApiException>(() => client.BeginPairingAsync());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.ConfirmPairingAsync("ch-1", "123456", AuthScope.Permanent));
    }
}
