using System.Net;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Retry;
using Xunit;

namespace Codie.Code27.Tests;

public class Code27ClientTests
{
    private static Code27Client Client(FakeHttpMessageHandler handler, TestClock? clock = null)
    {
        var options = new Code27ClientOptions
        {
            BaseAddress = new Uri("http://device:8081"),
            Credentials = new Code27Credentials { LocalSecret = "secret", UserId = "user-1", AuthScope = AuthScope.Permanent },
            Retry = RetryPolicy.None,
            Clock = clock ?? new TestClock(),
            NonceSource = new TestNonce(),
        };
        return new Code27Client(options, handler);
    }

    private static ChatTurnRequest TextTurn()
        => new() { RequestId = Guid.NewGuid(), Slot = 1, Input = new TextChatInput("hello"), Output = SpeechOutput.Device };

    private static string Snap(string turnId, string state, string text = "")
        => $"{{\"success\":true,\"data\":{{\"turn_id\":\"{turnId}\",\"state\":\"{state}\",\"assistant_text\":\"{text}\"}}}}";

    [Fact]
    public async Task SubmitTextTurn_Posts200WithSnapshot_JsonMode()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, Snap("turn-1", "queued"));
        using var client = Client(handler);

        var snapshot = await client.SubmitChatTurnAsync(TextTurn());

        Assert.Equal("turn-1", snapshot.TurnId);
        Assert.Equal(TurnState.Queued, snapshot.State);
        var req = Assert.Single(handler.Requests);
        Assert.Equal("POST", req.Method);
        Assert.EndsWith("/v1/api/data/user/chat/turns", req.Url);
        Assert.Equal("json", req.Header("X-Local-Payload-Mode"));
        Assert.Contains("\"type\":\"text\"", req.BodyText);
    }

    [Fact]
    public async Task SubmitImageTextTurn_UsesMultipart_WithRequestAndImageParts()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, Snap("turn-2", "thinking"));
        using var client = Client(handler);

        var request = new ChatTurnRequest
        {
            RequestId = Guid.NewGuid(),
            Slot = 1,
            Input = new ImageTextChatInput(ChatTurnJsonTests.Jpeg(), "look at this"),
            Output = SpeechOutput.Device,
        };
        var snapshot = await client.SubmitChatTurnAsync(request);

        Assert.Equal("turn-2", snapshot.TurnId);
        var req = Assert.Single(handler.Requests);
        Assert.Equal("multipart", req.Header("X-Local-Payload-Mode"));
        Assert.StartsWith("multipart/form-data; boundary=", req.Header("Content-Type"));
        Assert.Contains("name=\"request\"", req.BodyText);
        Assert.Contains("name=\"image\"", req.BodyText);
        Assert.Contains("\"type\":\"image_text\"", req.BodyText);
        // Multipart body-hash is the UNSIGNED-PAYLOAD literal (media_session.py) by default.
        Assert.Equal("UNSIGNED-PAYLOAD", req.Header("X-Local-Body-Hash"));
    }

    [Fact]
    public async Task WaitForTurn_PollsToTerminalState()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, Snap("t", "queued"))
            .Respond(HttpStatusCode.OK, Snap("t", "thinking"))
            .Respond(HttpStatusCode.OK, Snap("t", "responding"))
            .Respond(HttpStatusCode.OK, Snap("t", "completed", "done"));
        using var client = Client(handler);

        var snapshot = await client.WaitForTurnAsync("t", timeout: TimeSpan.FromSeconds(5), pollInterval: TimeSpan.Zero);

        Assert.Equal(TurnState.Completed, snapshot.State);
        Assert.Equal("done", snapshot.AssistantText);
        Assert.True(snapshot.IsTerminal);
        Assert.Equal(4, handler.Requests.Count); // queued + 3 polls
        Assert.All(handler.Requests.Skip(1), r => Assert.EndsWith("/chat/turns/t", r.Url));
    }

    [Fact]
    public async Task WaitForTurn_TimesOut_ReturnsNonTerminalSnapshot_TreatedAsHeard()
    {
        // Always "thinking": the auto-advancing clock drives the loop past the budget deterministically.
        var handler = new FakeHttpMessageHandler();
        for (int i = 0; i < 20; i++)
        {
            handler.Respond(HttpStatusCode.OK, Snap("t", "thinking"));
        }

        var clock = new TestClock(autoAdvance: TimeSpan.FromSeconds(1));
        using var client = Client(handler, clock);

        var snapshot = await client.WaitForTurnAsync("t", timeout: TimeSpan.FromSeconds(1), pollInterval: TimeSpan.Zero);

        Assert.False(snapshot.IsTerminal); // non-terminal = heard, NOT an error
        Assert.Equal(TurnState.Thinking, snapshot.State);
    }

    [Fact]
    public async Task WaitForTurn_FailedTerminal_EnsureSuccessThrows()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{\"turn_id\":\"t\",\"state\":\"failed\",\"error\":{\"code\":\"CONVERSATION_FAILED\",\"message\":\"boom\"}}}");
        using var client = Client(handler);

        var snapshot = await client.WaitForTurnAsync("t", timeout: TimeSpan.FromSeconds(5), pollInterval: TimeSpan.Zero);

        Assert.Equal(TurnState.Failed, snapshot.State);
        var ex = Assert.Throws<Code27ApiException>(() => snapshot.EnsureSuccess());
        Assert.Equal("CONVERSATION_FAILED", ex.DeviceErrorCode);
    }

    [Fact]
    public async Task CancelChatTurn_PostsCancel()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, Snap("t", "cancelled"));
        using var client = Client(handler);

        var snapshot = await client.CancelChatTurnAsync("t");

        Assert.Equal(TurnState.Cancelled, snapshot.State);
        var req = Assert.Single(handler.Requests);
        Assert.Equal("POST", req.Method);
        Assert.EndsWith("/chat/turns/t/cancel", req.Url);
    }

    [Fact]
    public async Task GetSystem_ParsesCapabilities()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"capabilities\":{\"retention\":true,\"tool_integrations\":false}}}");
        using var client = Client(handler);

        var system = await client.GetSystemAsync();

        Assert.Equal("u1", system.UserId);
        Assert.True(system.Capabilities["retention"]);
        Assert.False(system.Capabilities["tool_integrations"]);
        var req = Assert.Single(handler.Requests);
        Assert.EndsWith("/data/user/system", req.Url);
    }

    [Fact]
    public async Task GetDeviceState_ParsesConversationBlocked()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{\"conversation_blocked\":true}}");
        using var client = Client(handler);

        var state = await client.GetDeviceStateAsync();

        Assert.True(state.ConversationBlocked);
    }

    [Fact]
    public async Task WaitForTurn_BudgetTimerBoundsPolling_ReturnsLastSnapshot()
    {
        // Frozen clock: only the monotonic budget timer can end the wait — before this fix
        // the transport could burn ~93s in retries past the 180s contract cap.
        var handler = new FakeHttpMessageHandler();
        for (int i = 0; i < 50; i++)
        {
            handler.Respond(request => FakeHttpMessageHandler.JsonResponse(
                HttpStatusCode.OK, Snap("t", "thinking")));
        }

        using var client = Client(handler, new TestClock());
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        var snapshot = await client.WaitForTurnAsync(
            "t", timeout: TimeSpan.FromMilliseconds(300), pollInterval: TimeSpan.FromMilliseconds(50), safety.Token);

        Assert.False(snapshot.IsTerminal);
        Assert.Equal(TurnState.Thinking, snapshot.State);
        Assert.True(handler.Requests.Count >= 1);
    }

    [Fact]
    public async Task WaitForTurn_CallerCancellation_PropagatesAsCancellation()
    {
        var handler = new FakeHttpMessageHandler();
        for (int i = 0; i < 50; i++)
        {
            handler.Respond(request => FakeHttpMessageHandler.JsonResponse(
                HttpStatusCode.OK, Snap("t", "thinking")));
        }

        using var client = Client(handler, new TestClock());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.WaitForTurnAsync(
            "t", timeout: TimeSpan.FromSeconds(10), pollInterval: TimeSpan.FromMilliseconds(50), cts.Token));

        Assert.IsNotType<Code27ApiException>(ex);
    }
}
