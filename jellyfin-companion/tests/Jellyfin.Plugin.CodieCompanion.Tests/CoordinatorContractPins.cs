using Codie.Companion.Capture;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Playback;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// PLEX-ARCHITECTURE §6.2 coordinator signature pins: the shared §3.1 contract — a
/// same-session restart refreshes ItemType/LibraryIds/Source, a null source never drops
/// the session, and a null-source reaction path is SILENT (FrameUnavailable), never a
/// crash and never an invisible session. The gate-fail ⇒ full-stop rule is pinned where
/// it already lives (EnabledIdGateTests.SameSessionReStart_RejectedByTheGate_EndsTheOldTrack).
/// </summary>
public class CoordinatorContractPins
{
    private static CoordinatorWorld FastWorld(Action<CodieSettings>? configure = null)
    {
        var world = new CoordinatorWorld(cfg =>
        {
            cfg.AmbientIntervalSeconds = 1;
            cfg.AmbientJitterSeconds = 0;
            configure?.Invoke(cfg);
        });
        world.Clock.UtcNow = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        return world;
    }

    private static int PositionCount(CoordinatorWorld world, string sessionId)
        => world.Registry.GetLog(sessionId)?.RecentPositions(TimeSpan.FromHours(1), world.Clock.UtcNow).Count ?? 0;

    [Fact]
    public async Task SameSessionRestart_RefreshesItemTypeLibraryIdsAndSource()
    {
        using CoordinatorWorld world = FastWorld();
        var sourceA = new MediaSourceRef { Path = "/media/a.mkv", Container = "mkv", Duration = TimeSpan.FromMinutes(100) };
        var sourceB = new MediaSourceRef { Path = "/media/b.mkv", Container = "mkv", Duration = TimeSpan.FromMinutes(50) };

        world.StartSessionResolved(
            "s1", TimeSpan.FromMinutes(10), new[] { "lib-1" }, world.Movie(), "user-1", "Alex", sourceA);
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));

        // The config now only accepts Episodes and only lib-2 — the SAME play session
        // lands on an episode living in lib-2 (the queue-advance shape).
        world.Config.Current.ItemTypes = new[] { "Episodes" };
        world.Config.Current.EnabledLibraries = new[] { "lib-2" };
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            Name = "Test Episode",
            SeriesName = "Test Show",
            SeriesId = Guid.NewGuid(),
            ParentIndexNumber = 1,
            IndexNumber = 2,
        };

        world.StartSessionResolved(
            "s1", TimeSpan.FromMinutes(11), new[] { "lib-2" }, episode, "user-1", "Alex", sourceB);

        // ItemType + LibraryIds refreshed: the gate accepted the session on the NEW
        // item's type and library — a stale "Movies"/[lib-1] set would have run the
        // full stop instead (and the recheck below would gate on the old set).
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));
        Assert.Equal("s1", world.Registry.GetReactionOwner());

        // Source refreshed: recall_dialog reads the track's CURRENT source.
        _ = await world.Coordinator.RecallDialogAroundAsync(TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Same(sourceB, world.Subtitles.LastQueriedSource);

        // The tick recheck gates on the REFRESHED library set: lib-2 ticks…
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.True(PositionCount(world, "s1") > 0, "the refreshed set must tick");
        int alive = PositionCount(world, "s1");

        // …and narrowing to the OLD library blocks within one tick (no stale [lib-1]).
        world.Config.Current.EnabledLibraries = new[] { "lib-1" };
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Equal(alive, PositionCount(world, "s1"));
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1")); // gated, not dropped
    }

    [Fact]
    public async Task NullSource_TheSessionIsTracked_AndTheReactionPathStaysSilent()
    {
        using CoordinatorWorld world = FastWorld();

        world.StartSessionResolved(
            "s1", TimeSpan.FromMinutes(10), new[] { "lib-1" }, world.Movie(), "user-1", "Alex", source: null);

        // §3.1 decision 4: null source ⇒ frame-less, NEVER an invisible session.
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));
        Assert.Equal("s1", world.Registry.GetReactionOwner());

        // Tick 1: feed due — no source means no extraction and no PUT (TTL backstop).
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Equal(0, world.Frames.ExtractCount);
        Assert.Empty(world.Feed.Puts);

        // Tick 2 (cadence due): the engine's grab fails with no source →
        // FrameUnavailable ⇒ silence — no submit, no crash, the session stays tracked.
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Empty(world.Sink.Requests);
        Assert.Equal(0, world.Frames.ExtractCount);
        Assert.Empty(world.Feed.Puts);
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));
    }
}
