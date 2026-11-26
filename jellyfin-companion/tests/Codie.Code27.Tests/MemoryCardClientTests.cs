using System.Net;
using System.Text.Json;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Retry;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// Contract/request-shape pins for MemoryCardClient (STRUCTURE.md §3.1 IMemoryCardClient) —
/// Wave 3 wired it into MemoryCardService (F6 card write at playback start, F20 delete at
/// stop/unpair), so these pins now guard a LIVE path: the endpoint vocabulary must not
/// drift silently out from under the service.
/// </summary>
public class MemoryCardClientTests
{
    private static Code27ClientOptions Options() => new()
    {
        BaseAddress = new Uri("http://device:8081"),
        Credentials = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent },
        Clock = new TestClock(),
        NonceSource = new TestNonce(),
        Retry = RetryPolicy.None,
    };

    private static MemoryCardClient Client(FakeHttpMessageHandler handler)
        => new(Options(), handler);

    [Fact]
    public async Task Upsert_SendsPut_WithProtocolBodyShape()
    {
        var handler = new FakeHttpMessageHandler().Respond(HttpStatusCode.OK, "{\"success\":true}");
        using var client = Client(handler);

        await client.UpsertMemoryCardAsync("card 1", new MemoryCardWrite
        {
            CharacterId = "codie",
            Content = "right now we're watching Blade Runner",
            Category = "scene",
            Validity = 0,
        });

        RecordedRequest req = handler.Requests.Single();
        Assert.Equal("PUT", req.Method);
        Assert.Contains("/v1/api/data/user/memory/cards/card%201", req.RawUrl); // escaped id segment (Url decodes %20)
        Assert.Equal("application/json", req.Header("Content-Type"));
        Assert.Contains("\"characterId\":\"codie\"", req.BodyText);
        Assert.Contains("\"content\":\"right now", req.BodyText);
        Assert.Contains("\"category\":\"scene\"", req.BodyText);
        Assert.Contains("\"validity\":0", req.BodyText); // integer 0|1 on write — the device quirk
    }

    [Fact]
    public async Task Upsert_RejectsValidityOutOfRange_BeforeAnyRequest()
    {
        var handler = new FakeHttpMessageHandler();
        using var client = Client(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertMemoryCardAsync(
            "c", new MemoryCardWrite { CharacterId = "codie", Validity = 2 }));

        Assert.Empty(handler.Requests); // Validate runs inside ToJson before the transport
    }

    [Fact]
    public async Task List_SendsGetWithQuery_AndParsesPage()
    {
        var handler = new FakeHttpMessageHandler().Respond(HttpStatusCode.OK,
            "{\"success\":true,\"data\":{\"cards\":["
            + "{\"id\":\"card-1\",\"characterId\":\"codie\",\"content\":\"note\",\"validity\":\"permanent\",\"isUserEdited\":true,\"createdAt\":7}],"
            + "\"total\":1,\"page\":2,\"page_size\":10,\"total_pages\":1}}");
        using var client = Client(handler);

        MemoryCardPage page = await client.ListMemoryCardsAsync("char/1", page: 2, pageSize: 10);

        RecordedRequest req = handler.Requests.Single();
        Assert.Equal("GET", req.Method);
        Assert.Contains("/v1/api/data/user/memory/cards?characterId=char%2F1&page=2&pageSize=10", req.RawUrl);
        MemoryCard card = Assert.Single(page.Cards);
        Assert.Equal("card-1", card.Id);
        Assert.Equal("note", card.Content);
        Assert.Equal("permanent", card.Validity);
        Assert.True(card.IsUserEdited);
        Assert.Equal(7, card.CreatedAt);
        Assert.Equal(1, page.Total);
        Assert.Equal(2, page.Page);
        Assert.Equal(10, page.PageSize);
        Assert.Equal(1, page.TotalPages);
    }

    [Fact]
    public async Task List_MalformedCardsShape_YieldsEmptyPageWithDefaults()
    {
        var handler = new FakeHttpMessageHandler().Respond(HttpStatusCode.OK,
            "{\"success\":true,\"data\":{\"cards\":\"not-an-array\",\"total\":\"x\"}}");
        using var client = Client(handler);

        MemoryCardPage page = await client.ListMemoryCardsAsync("codie");

        Assert.Empty(page.Cards);
        Assert.Equal(0, page.Total);
        Assert.Equal(1, page.Page); // caller's defaults survive malformed JSON (JsonRead rule)
        Assert.Equal(20, page.PageSize);
    }

    [Fact]
    public async Task Delete_SendsDelete_ToCardPath_WithCharacterIdQuery_AndEmptyBody()
    {
        var handler = new FakeHttpMessageHandler().Respond(HttpStatusCode.OK, "{\"success\":true}");
        using var client = Client(handler);

        await client.DeleteMemoryCardAsync("card-1", "char/1");

        RecordedRequest req = handler.Requests.Single();
        Assert.Equal("DELETE", req.Method);
        Assert.Contains("/v1/api/data/user/memory/cards/card-1?characterId=char%2F1", req.RawUrl); // required query
        Assert.Empty(req.Body);
    }

    [Fact]
    public async Task Get_SendsGet_WithCharacterIdQuery()
    {
        var handler = new FakeHttpMessageHandler().Respond(HttpStatusCode.OK,
            "{\"success\":true,\"data\":{\"id\":\"card-1\",\"characterId\":\"char/1\"}}");
        using var client = Client(handler);

        MemoryCard card = await client.GetMemoryCardAsync("card-1", "char/1");

        RecordedRequest req = handler.Requests.Single();
        Assert.Equal("GET", req.Method);
        Assert.Contains("/v1/api/data/user/memory/cards/card-1?characterId=char%2F1", req.RawUrl);
        Assert.Equal("card-1", card.Id);
    }

    [Fact]
    public async Task Delete_WithoutCharacterId_FailsBeforeAnyRequest()
    {
        var handler = new FakeHttpMessageHandler();
        using var client = Client(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.DeleteMemoryCardAsync("card-1", " "));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void FromJson_NonObjectData_DefaultsInsteadOfThrowing()
    {
        var data = JsonDocument.Parse("\"scalar\"").RootElement;

        MemoryCard card = MemoryCard.FromJson(data);

        Assert.Null(card.Id);
        Assert.Null(card.Content);
        Assert.False(card.IsUserEdited);
        Assert.Null(card.CreatedAt);
    }
}
