using System.Text.Json;
using Jellyfin.Plugin.CodieCompanion.Api;
using Jellyfin.Plugin.CodieCompanion.Status;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §11 projection: StatusSnapshot → the wire Status object. Field names are
/// the shipped app.js vocabulary (camelCase), the Initial snapshot hides every row the UI
/// cannot render, and Status NEVER carries errCode (§0b).
/// </summary>
public class StatusProjectionTests
{
    [Fact]
    public void InitialSnapshot_ProjectsToThePrePairingDefaults()
    {
        StatusResponse response = StatusResponse.From(StatusSnapshot.Initial);

        Assert.False(response.Paired);
        Assert.Null(response.Device);
        Assert.Equal("ok", response.Gate);            // hides the firmware row
        Assert.False(response.Reachable);
        Assert.Equal("forever", response.Reconnect);
        Assert.False(response.ReconnectGaveUp);
        Assert.Equal("disabled", response.Executor);  // hides the Q&A row
        Assert.False(response.DeadPeer);
        Assert.Null(response.NowWatching);
        Assert.Null(response.LastReaction);
        Assert.Null(response.LastTest);
        Assert.Null(response.LastError);
        Assert.Null(response.ClockSkewSeconds);       // no magnitude until measured (§5.1.8)
    }

    [Fact]
    public void FullSnapshot_ProjectsEverySection11Field_WithCamelCaseKeys()
    {
        var snapshot = new StatusSnapshot(
            Paired: true,
            Device: new DeviceStatusInfo("Codie", "http://192.168.1.253:8081", "u-1", "f2a9d0", "permanent", null),
            Gate: "firmware-too-old",
            Firmware: new FirmwareStatusInfo("missing tool_integrations", "retention, tool_integrations"),
            Reachable: true,
            Reconnect: "bounded",
            ReconnectGaveUp: true,
            Executor: "connected",
            DeadPeer: true,
            NowWatching: new NowWatchingStatusInfo("Test Movie", 1982, "Alex +1", 4),
            LastReaction: new LastReactionStatusInfo(DateTimeOffset.Parse("2026-11-24T12:00:00+00:00"), "a line", "done"),
            LastTest: new LastTestStatusInfo(DateTimeOffset.Parse("2026-11-24T12:01:00+00:00"), "failed", null, "clock-skew"),
            LastError: new LastErrorStatusInfo("clock-skew", "signature rejected", DateTimeOffset.Parse("2026-11-24T12:01:00+00:00")),
            ClockSkewSeconds: 420);

        string json = JsonSerializer.Serialize(StatusResponse.From(snapshot));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.GetProperty("paired").GetBoolean());
        Assert.Equal("Codie", root.GetProperty("device").GetProperty("name").GetString());
        Assert.Equal("http://192.168.1.253:8081", root.GetProperty("device").GetProperty("baseUrl").GetString());
        Assert.Equal("f2a9d0", root.GetProperty("device").GetProperty("sessionIdFragment").GetString());
        Assert.Equal("firmware-too-old", root.GetProperty("gate").GetString());
        Assert.Equal("retention, tool_integrations", root.GetProperty("firmware").GetProperty("required").GetString());
        Assert.True(root.GetProperty("reachable").GetBoolean());
        Assert.Equal("bounded", root.GetProperty("reconnect").GetString());
        Assert.True(root.GetProperty("reconnectGaveUp").GetBoolean());
        Assert.Equal("connected", root.GetProperty("executor").GetString());
        Assert.True(root.GetProperty("deadPeer").GetBoolean());
        Assert.Equal("Alex +1", root.GetProperty("nowWatching").GetProperty("users").GetString());
        Assert.Equal(4, root.GetProperty("nowWatching").GetProperty("count").GetInt32());
        Assert.Equal("done", root.GetProperty("lastReaction").GetProperty("turnState").GetString());
        Assert.Equal("failed", root.GetProperty("lastTest").GetProperty("state").GetString());
        Assert.Equal("clock-skew", root.GetProperty("lastTest").GetProperty("errKind").GetString());
        Assert.Equal("clock-skew", root.GetProperty("lastError").GetProperty("kind").GetString());
        Assert.Equal(420, root.GetProperty("clockSkewSeconds").GetInt64());

        // Status NEVER carries errCode (§0b) — and errKind lives only under lastTest.
        Assert.False(root.TryGetProperty("errCode", out _));
        Assert.False(root.TryGetProperty("errKind", out _));
    }
}
