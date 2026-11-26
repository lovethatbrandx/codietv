using Jellyfin.Plugin.CodieCompanion.Status;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §2b: producers push their slice of Status, readers get an immutable
/// snapshot — the seam the controller projects in item 2.
/// </summary>
public class RuntimeStatusPublisherTests
{
    [Fact]
    public void InitialSnapshot_MatchesTheUiFloor()
    {
        StatusSnapshot snapshot = new RuntimeStatusPublisher().Snapshot();

        Assert.False(snapshot.Paired);
        Assert.Null(snapshot.Device);
        Assert.Equal("ok", snapshot.Gate);
        Assert.Null(snapshot.Firmware);
        Assert.False(snapshot.Reachable);
        Assert.Equal("forever", snapshot.Reconnect);
        Assert.False(snapshot.ReconnectGaveUp);
        Assert.Equal("disabled", snapshot.Executor);
        Assert.False(snapshot.DeadPeer);
        Assert.Null(snapshot.NowWatching);
        Assert.Null(snapshot.LastReaction);
        Assert.Null(snapshot.LastTest);
        Assert.Null(snapshot.LastError);
        Assert.Null(snapshot.ClockSkewSeconds);
    }

    [Fact]
    public void EveryProducer_FillsItsOwnSlice()
    {
        var publisher = new RuntimeStatusPublisher();

        publisher.ReportPairing(
            paired: true,
            device: new DeviceStatusInfo("Codie", "http://192.168.1.253:8081", "user-1", "abcd1234", "permanent", null),
            gate: "firmware-too-old",
            firmware: new FirmwareStatusInfo("1.2.0", "1.4.0"));
        publisher.ReportReachability(true);
        publisher.ReportReconnectPolicy("bounded");
        publisher.ReportExecutor("connected", deadPeer: false, reconnectGaveUp: true);
        publisher.ReportNowWatching(new NowWatchingStatusInfo("Blade Runner", 1982, "Alex", 2));
        publisher.ReportLastReaction(new LastReactionStatusInfo(DateTimeOffset.UnixEpoch, "voight-kampff, huh", "done"));
        publisher.ReportLastTest(new LastTestStatusInfo(DateTimeOffset.UnixEpoch, "success", "evening", null));
        publisher.ReportLastError(new LastErrorStatusInfo("clock-skew", "device clock off", DateTimeOffset.UnixEpoch));
        publisher.ReportClockSkew(120);

        StatusSnapshot snapshot = publisher.Snapshot();
        Assert.True(snapshot.Paired);
        Assert.Equal("Codie", snapshot.Device!.Name);
        Assert.Equal("firmware-too-old", snapshot.Gate);
        Assert.Equal("1.4.0", snapshot.Firmware!.Required);
        Assert.True(snapshot.Reachable);
        Assert.Equal("bounded", snapshot.Reconnect);
        Assert.True(snapshot.ReconnectGaveUp);
        Assert.Equal("connected", snapshot.Executor);
        Assert.Equal("Blade Runner", snapshot.NowWatching!.Title);
        Assert.Equal("done", snapshot.LastReaction!.TurnState);
        Assert.Equal("success", snapshot.LastTest!.State);
        Assert.Equal("clock-skew", snapshot.LastError!.Kind);
        Assert.Equal(120, snapshot.ClockSkewSeconds);
    }

    [Fact]
    public void SnapshotsAreImmutable_LaterReportsNeverRewriteOldOnes()
    {
        var publisher = new RuntimeStatusPublisher();
        StatusSnapshot before = publisher.Snapshot();

        publisher.ReportClockSkew(90);

        Assert.Null(before.ClockSkewSeconds);
        Assert.Equal(90, publisher.Snapshot().ClockSkewSeconds);
    }

    [Fact]
    public async Task ConcurrentProducers_NeverTearTheSnapshot()
    {
        var publisher = new RuntimeStatusPublisher();
        var readers = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() =>
            {
                for (int i = 0; i < 500; i++)
                {
                    StatusSnapshot snapshot = publisher.Snapshot();

                    // Invariants that only hold when each producer's fields are applied as
                    // ONE atomic record update: a torn read could observe Paired flipped
                    // without its Gate, or DeadPeer without its Executor state. Both are
                    // consistent in the initial snapshot too, so no ordering is assumed.
                    Assert.Equal(snapshot.Paired, snapshot.Gate == "not-signed-in");
                    Assert.Equal(snapshot.DeadPeer, snapshot.Executor == "disconnected");
                }
            }))
            .ToArray();

        Task[] writers =
        {
            Task.Run(() =>
            {
                for (int i = 0; i < 500; i++)
                {
                    bool paired = (i & 1) == 1;
                    publisher.ReportPairing(
                        paired,
                        paired ? new DeviceStatusInfo("Codie", "http://codie", null, null, "permanent", null) : null,
                        paired ? "not-signed-in" : "ok",
                        null);
                }
            }),
            Task.Run(() =>
            {
                for (int i = 0; i < 500; i++)
                {
                    bool connected = (i & 1) == 1;
                    publisher.ReportExecutor(
                        connected ? "connected" : "disconnected",
                        deadPeer: !connected,
                        reconnectGaveUp: !connected);
                }
            }),
        };

        await Task.WhenAll(readers.Concat(writers));

        StatusSnapshot final = publisher.Snapshot();
        Assert.Equal(final.Paired, final.Gate == "not-signed-in");
        Assert.Equal(final.DeadPeer, final.Executor == "disconnected");
    }
}
