using System.Text.Json;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Retry;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// REVIEW-SLOP group 4: GetString/GetLong unified into JsonRead (strictest guard —
/// ValueKind==Object everywhere). Pins per affected model: malformed device JSON yields
/// defaults instead of throwing; the one intentional throw (missing turn_id) stays loud.
/// </summary>
public class MalformedJsonTests
{
    private static JsonElement El(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void SystemInfo_NonObjectData_DefaultsInsteadOfThrowing()
    {
        SystemInfo info = SystemInfo.FromJson(El("\"not-an-object\""));

        Assert.Null(info.UserId);
        Assert.Empty(info.Capabilities);
        Assert.Null(info.BuildType);
    }

    [Fact]
    public void DeviceState_NonObjectData_DefaultsInsteadOfThrowing()
    {
        DeviceState state = DeviceState.FromJson(El("[1,2,3]"));

        Assert.False(state.ConversationBlocked);
        Assert.Null(state.BlockReason);
        Assert.Null(state.ScreenOn);
    }

    [Fact]
    public void SlotInfo_StringSlotNumber_DefaultsToZero_InsteadOfThrowing()
    {
        // The previously-unguarded site: GetInt32() on a string threw InvalidOperationException.
        Assert.Equal(0, SlotInfo.FromJson(El("{\"slot_number\":\"3\"}")).SlotNumber);
        Assert.Equal(3, SlotInfo.FromJson(El("{\"slot_number\":3}")).SlotNumber);
    }

    [Fact]
    public void ChatTurnSnapshot_NonObjectData_FailsLoudAsInvalidBody()
    {
        // Turn identity is required: the default-return rule must not mint a turnless snapshot.
        var ex = Assert.Throws<Code27ApiException>(() => ChatTurnSnapshot.FromJson(El("\"scalar\"")));
        Assert.Equal("INVALID_BODY", ex.DeviceErrorCode);
    }

    [Fact]
    public void MemoryCard_NonObjectData_DefaultsInsteadOfThrowing()
    {
        MemoryCard card = MemoryCard.FromJson(El("\"scalar\""));

        Assert.Null(card.Id);
        Assert.Null(card.Validity);
        Assert.Null(card.UpdatedAt);
    }

    [Fact]
    public async Task CatalogRevision_NonObjectData_YieldsRevisionZero()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            System.Net.HttpStatusCode.OK, "{\"success\":true,\"data\":\"weird\"}");
        using var client = new ToolIntegrationClient(new Code27ClientOptions
        {
            BaseAddress = new Uri("http://device:8081"),
            Credentials = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent },
            Clock = new TestClock(),
            NonceSource = new TestNonce(),
            Retry = RetryPolicy.None,
        }, handler);

        ToolCatalogRevision revision = await client.GetCatalogRevisionAsync("integ-1");

        Assert.True(revision.Exists); // envelope said success — only the revision read defaults
        Assert.Equal(0, revision.Revision);
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("\"scalar\"")]
    public void ParseInbound_NonObjectRoot_ReturnsNullInsteadOfThrowing(string json)
    {
        // TryGetProperty on a non-object root threw InvalidOperationException (REVIEW-SLOP R2 item 3);
        // JsonRead's Object guard makes it a parse miss → null frame.
        Assert.Null(ToolExecutorProtocol.ParseInbound(json));
    }

    [Fact]
    public void ParseInvoke_WrongKindFields_RequiredDefaultToEmpty_OptionalToNull()
    {
        var inbound = ToolExecutorProtocol.ParseInbound(
            "{\"type\":\"invoke\",\"data\":{\"invocation_id\":123,\"integration_id\":\"integ-1\",\"name\":\"echo\",\"turn_id\":\"t-1\",\"round_id\":99}}");

        ToolInvocation inv = Assert.IsType<ToolExecutorInvoke>(inbound).Invocation;
        Assert.Equal(string.Empty, inv.InvocationId);   // wrong kind → the pinned string.Empty default
        Assert.Equal("integ-1", inv.IntegrationId);
        Assert.Equal("t-1", inv.TurnId);                // well-typed optional still reads
        Assert.Null(inv.RoundId);                       // wrong-kind optional → null (JsonRead), not ""
    }
}
