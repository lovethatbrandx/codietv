using System.Net;
using System.Text.Json;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Retry;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// Contract/request-shape pins for ConversationContextClient (F19 / STRUCTURE.md §3.5) —
/// wired by Wave 3's ContextFeedService (REVIEW-SLOP group 3): PUT/DELETE shape and the
/// image-size guard are pinned before anything depends on them.
/// </summary>
public class ConversationContextClientTests
{
    private static Code27ClientOptions Options() => new()
    {
        BaseAddress = new Uri("http://device:8081"),
        Credentials = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent },
        Clock = new TestClock(),
        NonceSource = new TestNonce(),
        Retry = RetryPolicy.None,
    };

    [Fact]
    public async Task SetContext_SendsPut_WithImageBase64TextAndTtl()
    {
        var handler = new FakeHttpMessageHandler().Respond(HttpStatusCode.OK, "{\"success\":true}");
        using var client = new ConversationContextClient(Options(), handler);
        byte[] image = { 0xFF, 0xD8, 0xFF, 0xD9 };

        await client.SetContextAsync(new ConversationContext
        {
            Image = image,
            Text = "Blade Runner (1982)",
            TtlMs = 20_000,
        });

        RecordedRequest req = handler.Requests.Single();
        Assert.Equal("PUT", req.Method);
        Assert.EndsWith("/v1/api/data/user/conversation/context", req.Url);
        Assert.Equal("application/json", req.Header("Content-Type"));
        using var body = JsonDocument.Parse(req.BodyText);
        Assert.Equal(Convert.ToBase64String(image), body.RootElement.GetProperty("image_base64").GetString());
        Assert.Equal("Blade Runner (1982)", body.RootElement.GetProperty("text").GetString());
        Assert.Equal(20_000, body.RootElement.GetProperty("ttl_ms").GetInt64());
    }

    [Fact]
    public async Task SetContext_OversizedImage_ThrowsBeforeAnyRequest()
    {
        var handler = new FakeHttpMessageHandler();
        using var client = new ConversationContextClient(Options(), handler);

        var ex = await Assert.ThrowsAsync<Code27ApiException>(() => client.SetContextAsync(new ConversationContext
        {
            Image = new byte[ConversationContext.MaxImageBytes + 1],
            Text = "too big",
        }));

        Assert.Equal("IMAGE_TOO_LARGE", ex.DeviceErrorCode);
        Assert.Empty(handler.Requests); // Validate runs before the transport — no bytes leave
    }

    [Fact]
    public async Task ClearContext_SendsDelete_WithEmptyBody()
    {
        var handler = new FakeHttpMessageHandler().Respond(HttpStatusCode.OK, "{\"success\":true}");
        using var client = new ConversationContextClient(Options(), handler);

        await client.ClearContextAsync();

        RecordedRequest req = handler.Requests.Single();
        Assert.Equal("DELETE", req.Method);
        Assert.EndsWith("/v1/api/data/user/conversation/context", req.Url);
        Assert.Empty(req.Body);
    }
}
