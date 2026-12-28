using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Reactions;
using Codie.Companion.Core.Playback;
using Codie.Companion.Core.Config;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.4 / §2: coordinator state machine, the single global cadence loop
/// (first-wins), one-tick-one-extraction (§2c), the 15 s series hold, stop-clears, and
/// the per-tick config snapshot (§2f).
/// </summary>
public class WatchCoordinatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private static CoordinatorWorld FastCadenceWorld(Action<CodieSettings>? configure = null)
    {
        var world = new CoordinatorWorld(cfg =>
        {
            cfg.AmbientIntervalSeconds = 1;
            cfg.AmbientJitterSeconds = 0;
            configure?.Invoke(cfg);
        });
        world.Clock.UtcNow = T0;
        return world;
    }

    [Fact]
    public void StateMachine_StartPauseResumeStop_PublishesInOrder()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        var events = new List<SessionStateEvent>();
        using IDisposable sub = world.Signal.Subscribe(events.Add);

        world.StartSession("s1", TimeSpan.FromMinutes(10));
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));
        Assert.Equal("s1", world.Registry.GetReactionOwner());

        world.Coordinator.OnPlaybackProgress("s1", TimeSpan.FromMinutes(11), isPaused: true);
        Assert.Equal(SessionPhase.Suspended, world.Coordinator.GetPhase("s1"));

        world.Coordinator.OnPlaybackProgress("s1", TimeSpan.FromMinutes(11), isPaused: false);
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));

        world.Coordinator.OnPlaybackStop("s1", TimeSpan.FromMinutes(12));
        Assert.Null(world.Coordinator.GetPhase("s1"));
        Assert.Null(world.Registry.GetReactionOwner());

        Assert.Equal(
            new[] { SessionActivity.Started, SessionActivity.Paused, SessionActivity.Resumed, SessionActivity.Stopped },
            events.Select(e => e.Activity).ToArray());
    }

    [Fact]
    public async Task SuspendedSession_TickDoesNothing()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10));
        world.Coordinator.OnPlaybackProgress("s1", TimeSpan.FromMinutes(10), isPaused: true);

        world.Clock.Advance(TimeSpan.FromSeconds(5));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Empty(world.Sink.Requests);
        Assert.Equal(0, world.Frames.ExtractCount);
    }

    [Fact]
    public async Task MovieStop_ClearsTheLogImmediately()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10));
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.NotEmpty(world.Registry.GetLog("s1")!.RecentPositions(TimeSpan.FromHours(1), world.Clock.UtcNow));

        world.Coordinator.OnPlaybackStop("s1", TimeSpan.FromMinutes(12));

        // Movie stop (no SeriesKey): entries are gone at once (Q5 "any other stop clears").
        Assert.Empty(world.Registry.GetLog("s1")!.RecentPositions(TimeSpan.FromHours(1), world.Clock.UtcNow));
    }

    [Fact]
    public async Task SeriesStopThenStartWithin15s_ResumesTheSameLogWithItsEntries()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            Name = "The One With The Test",
            SeriesName = "Test Show",
            SeriesId = Guid.NewGuid(),
            ParentIndexNumber = 1,
            IndexNumber = 2,
        };
        world.StartSession("s1", TimeSpan.FromMinutes(10), episode);
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        world.Coordinator.OnPlaybackStop("s1", TimeSpan.FromMinutes(12));

        world.Clock.Advance(TimeSpan.FromSeconds(5)); // inside the 15 s hold
        world.StartSession("s1", TimeSpan.FromMinutes(0), episode);

        Assert.Equal("s1", world.Registry.GetReactionOwner());
        Assert.True(
            world.Registry.GetLog("s1")!.RecentPositions(TimeSpan.FromHours(1), world.Clock.UtcNow).Count > 0,
            "the series hold must keep the log's entries across the stop→start (Q5)");
    }

    [Fact]
    public async Task TwoSessions_OnlyTheOwnerDrivesTheSingleCadenceLoop()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10));
        world.StartSession("s2", TimeSpan.FromMinutes(50));

        Assert.Equal("s1", world.Registry.GetReactionOwner());
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s2"));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Single(world.Sink.Requests);
        Assert.Equal(TimeSpan.FromMinutes(10), world.Sink.Requests[0].Position);

        // The non-owner's session still has its own recording log (§2a).
        Assert.NotNull(world.Registry.GetLog("s2"));
    }

    [Fact]
    public async Task OneTickOneExtraction_ReactionFeedAndMomentShareTheSameFrame()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        // Tick 1: cadence not yet due, feed refresh due → exactly one extraction, for the feed.
        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);
        Assert.Equal(1, world.Frames.ExtractCount);
        Assert.Single(world.Feed.Puts);

        // Tick 2: cadence due → the reaction extracts ONCE; the feed reuses that grab.
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Single(world.Sink.Requests);
        Assert.Equal(2, world.Frames.ExtractCount); // one per tick — never two
        Assert.Equal(2, world.Feed.Puts.Count);
        Assert.True(
            ReferenceEquals(
                world.Sink.Requests[0].FrameGrab.Jpeg,
                world.Feed.Puts[1].Frame.Jpeg),
            "the feed must consume the tick's shared FrameGrab (§2c)");
    }

    [Fact]
    public async Task ReactionSkippedByDialogQuiet_StillExtractsAndFeedsWhenFeedIsDue()
    {
        using CoordinatorWorld world = FastCadenceWorld(cfg =>
        {
            cfg.IncludeSubtitleContext = true;
            cfg.SkipWhenDialogRecent = true;
        });
        world.Subtitles.Window = new SubtitleWindow
        {
            Status = SubtitleWindowStatus.Ok,
            Lines = new[] { new SubtitleLine { Start = TimeSpan.FromMinutes(9), End = TimeSpan.FromMinutes(11), Text = "they are talking" } },
        };
        world.StartSession("s1", TimeSpan.FromMinutes(10));
        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules cadence + first feed PUT
        int framesAfterFirst = world.Frames.ExtractCount;

        world.Clock.Advance(TimeSpan.FromSeconds(11)); // cadence due AND feed refresh due
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Empty(world.Sink.Requests); // dialog-quiet: the reaction itself skipped
        Assert.Equal(framesAfterFirst + 1, world.Frames.ExtractCount);
        Assert.Equal(2, world.Feed.Puts.Count); // …but the tick's frame still feeds F19
    }

    [Fact]
    public async Task FeedSkipsItsPut_WhenTheGrabFails()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10));
        world.Frames.ThrowOnNext = true;

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);

        Assert.Equal(1, world.Frames.ExtractCount);
        Assert.Empty(world.Feed.Puts); // TTL is the backstop (§2c)
        Assert.Empty(world.Sink.Requests);
    }

    [Fact]
    public async Task ConfigurationChange_AppliesOnTheNextTick_NotMidTick()
    {
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.ContextFeedEnabled = false);
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);
        Assert.Empty(world.Feed.Puts); // snapshot said disabled

        // A Dashboard save (ConfigurationChanged → IConfigSource.Changed → new Current).
        world.Config.Current.ContextFeedEnabled = true;
        world.Config.RaiseChanged();

        await world.Coordinator.RunTickAsync(T0.AddSeconds(1), CancellationToken.None);
        Assert.Single(world.Feed.Puts); // next tick uses the new snapshot
    }

    [Fact]
    public async Task OutsideTheEnabledSchedule_TheTickDoesNothing()
    {
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.EnabledDays = Array.Empty<string>());
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);

        Assert.Empty(world.Feed.Puts);
        Assert.Empty(world.Sink.Requests);
        Assert.Equal(0, world.Frames.ExtractCount);
    }

    [Fact]
    public async Task SubtitleQueryFailure_ContinuesTheTickFrameOnly()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.Subtitles.ThrowOnQuery = new InvalidOperationException("canned parse failure");
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);

        Assert.Single(world.Feed.Puts); // the tick survived the subtitle failure
        Assert.Equal(1, world.Frames.ExtractCount);
    }

    [Fact]
    public async Task RecallDialogAround_ReadsTheOwnerSessionsSource()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.Subtitles.Window = new SubtitleWindow
        {
            Status = SubtitleWindowStatus.Ok,
            Lines = new[] { new SubtitleLine { Start = TimeSpan.FromSeconds(60), End = TimeSpan.FromSeconds(62), Text = "near this line" } },
        };
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        IReadOnlyList<DialogLine> lines = await world.Coordinator
            .RecallDialogAroundAsync(TimeSpan.FromSeconds(61), CancellationToken.None);

        Assert.Single(lines);
        Assert.Equal("near this line", lines[0].Text);
        // The session-start pre-warm fires its own query (fire-and-forget Task.Run) —
        // wait for it instead of counting the recall's own hit.
        await CoordinatorWorld.EventuallyAsync(() => world.Subtitles.QueryCount >= 2);
    }

    [Fact]
    public async Task AmbientDisabled_TheEngineNeverRuns_ButPositionAndFeedKeepTicking()
    {
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.AmbientEnabled = false);
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        // Tick 1 (T0): feed refresh due — sight keeps running while Codie stays quiet.
        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);
        Assert.Single(world.Feed.Puts);
        Assert.Empty(world.Sink.Requests);

        // Tick 2 (T0+2 s): cadence due — AmbientEnabled=false must still submit NOTHING.
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Empty(world.Sink.Requests);
        Assert.Equal(1, world.Frames.ExtractCount); // the engine never extracted a frame
        Assert.NotEmpty(world.Registry.GetLog("s1")!.RecentPositions(TimeSpan.FromHours(1), world.Clock.UtcNow));
        Assert.NotNull(world.Status.Snapshot().NowWatching);

        // Tick 3 (T0+11 s): feed refresh due again — the feed keeps ticking (sight ≠ speech).
        world.Clock.Advance(TimeSpan.FromSeconds(9));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Equal(2, world.Feed.Puts.Count);
        Assert.Equal(2, world.Frames.ExtractCount);
        Assert.Empty(world.Sink.Requests);

        // §2f: the toggle flips back on — the engine resumes on the next ticks.
        world.Config.Current.AmbientEnabled = true;
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Empty(world.Sink.Requests); // first cadence evaluation only schedules
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests);
    }

    [Fact]
    public async Task FirmwareGatedDevice_SkipsTheEngine_ButSightKeepsTicking()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.Status.ReportPairing(true, null, "firmware-too-old", null);
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        // Tick 1: feed refresh due — the feed still feeds a gated device (F19).
        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);
        Assert.Single(world.Feed.Puts);
        Assert.Empty(world.Sink.Requests);

        // Tick 2 (cadence due): F18 is a HARD gate — no engine, no submit, no extraction.
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Empty(world.Sink.Requests);
        Assert.Equal(1, world.Frames.ExtractCount);
        Assert.NotEmpty(world.Registry.GetLog("s1")!.RecentPositions(TimeSpan.FromHours(1), world.Clock.UtcNow));

        // The next Status refresh proves the floor met → the engine resumes.
        world.Status.ReportPairing(true, null, "ok", null);
        world.Clock.Advance(TimeSpan.FromSeconds(9)); // T0+11 s: feed refresh due too
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Empty(world.Sink.Requests); // first cadence evaluation only schedules
        Assert.Equal(2, world.Feed.Puts.Count);

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests);
    }

    /// <summary>Guid "N" — the exact shape of VirtualFolderInfo.ItemId (32 hex, no dashes).</summary>
    private const string LibraryIdNFormat = "0f9c2f8a1b3d4e5a8b7c6d5e4f3a2b1c";

    [Fact]
    public void UnselectedLibrary_TheSessionIsInvisible()
    {
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.EnabledLibraries = new[] { "lib-kids" });
        world.StartSession("s1", TimeSpan.FromMinutes(10), libraryId: "lib-adult");

        Assert.Null(world.Coordinator.GetPhase("s1"));
        Assert.Null(world.Registry.GetReactionOwner());
        Assert.Null(world.Status.Snapshot().NowWatching);
    }

    [Fact]
    public async Task SelectedLibrary_TheSessionIsVisibleAndTicks()
    {
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.EnabledLibraries = new[] { LibraryIdNFormat });
        world.StartSession("s1", TimeSpan.FromMinutes(10), libraryId: LibraryIdNFormat);

        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None);
        Assert.Single(world.Feed.Puts); // a selected library's session ticks
    }

    [Fact]
    public void EmptyLibrarySet_WatchesNothing()
    {
        // Owner-ratified FIX-1011 bounce: empty EnabledLibraries = NONE (was ALL) — react
        // to nothing until a library is picked. EnabledUsers stays selected so the
        // rejection is attributable to the library gate alone.
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.EnabledLibraries = Array.Empty<string>());
        world.StartSession("s1", TimeSpan.FromMinutes(10), libraryId: "any-library");

        Assert.Null(world.Coordinator.GetPhase("s1"));
    }

    [Fact]
    public async Task DeselectingTheLibraryMidSession_StopsTheEngineOnTheNextTick()
    {
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.EnabledLibraries = new[] { "lib-1" });
        world.StartSession("s1", TimeSpan.FromMinutes(10), libraryId: "lib-1");

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules + feed
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests); // control: the selected library reacts
        int frames = world.Frames.ExtractCount;
        int puts = world.Feed.Puts.Count;

        // Dashboard save: a DIFFERENT library stays selected (§2f — next tick, never mid-tick).
        world.Config.Current.EnabledLibraries = new[] { "lib-other" };
        world.Config.RaiseChanged();

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Single(world.Sink.Requests); // no new reaction for a deselected library
        Assert.Equal(frames, world.Frames.ExtractCount);
        Assert.Equal(puts, world.Feed.Puts.Count);
    }

    [Fact]
    public async Task DeselectingTheUserMidSession_StopsTheEngineOnTheNextTick()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10)); // default "user-1" is picked

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules + feed
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests); // control: the picked user reacts
        int frames = world.Frames.ExtractCount;
        int puts = world.Feed.Puts.Count;

        // Dashboard save: a DIFFERENT user stays picked (§2f — next tick, never mid-tick).
        world.Config.Current.EnabledUsers = new[] { "user-other" };
        world.Config.RaiseChanged();

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Single(world.Sink.Requests); // no new reaction for a deselected user
        Assert.Equal(frames, world.Frames.ExtractCount);
        Assert.Equal(puts, world.Feed.Puts.Count);
    }

    [Fact]
    public async Task EmptyUserSetMidSession_ReactsToNothing()
    {
        // FIX-1011 R5 (owner-ratified): empty EnabledUsers = NONE — react to NOTHING
        // until picked. The live bench shape: the user un-picked mid-watch must stop
        // submissions within ONE tick (the tick recheck consults the CURRENT snapshot).
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules + feed
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests); // control: the picked user reacts
        int frames = world.Frames.ExtractCount;
        int puts = world.Feed.Puts.Count;

        world.Config.Current.EnabledUsers = Array.Empty<string>(); // R5: un-pick = NONE
        world.Config.RaiseChanged();

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Single(world.Sink.Requests); // stopped within one tick
        Assert.Equal(frames, world.Frames.ExtractCount);
        Assert.Equal(puts, world.Feed.Puts.Count);
    }

    [Fact]
    public async Task ChangingItemTypesMidSession_StopsUntilTheTypeIsRepicked()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10)); // a Movie → type "Movies"

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules + feed
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests); // control: the picked item type reacts
        int frames = world.Frames.ExtractCount;
        int puts = world.Feed.Puts.Count;

        // The playing item's TYPE is no longer picked — same gap shape as the user gate.
        world.Config.Current.ItemTypes = new[] { "Episodes" };
        world.Config.RaiseChanged();

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Single(world.Sink.Requests); // no new reaction for an unpicked item type
        Assert.Equal(frames, world.Frames.ExtractCount);
        Assert.Equal(puts, world.Feed.Puts.Count);

        // Re-pick the type: reactions resume (the cadence state survives the config
        // flip — ItemTypes is not part of ConfigCadencePolicy's fingerprint).
        world.Config.Current.ItemTypes = new[] { "Movies", "Episodes" };
        world.Config.RaiseChanged();

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Equal(2, world.Sink.Requests.Count); // resumed
    }

    [Fact]
    public async Task RepickingTheUserMidSession_ResumesTheEngine()
    {
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules + feed
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests); // control: the picked user reacts

        world.Config.Current.EnabledUsers = Array.Empty<string>(); // R5: un-pick = NONE
        world.Config.RaiseChanged();

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Single(world.Sink.Requests); // stopped

        // Re-pick the SAME user: reactions resume — the symmetric behavior the library
        // gate already had (DeselectingTheLibraryMidSession…).
        world.Config.Current.EnabledUsers = new[] { "user-1" };
        world.Config.RaiseChanged();

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Equal(2, world.Sink.Requests.Count); // resumed
    }

    // --- Wave A (FIX-CADENCE-SPEC D4): the signal reads the FRESH track position ---

    [Fact]
    public async Task StalePosition_ProgressDuringSubtitleFetch_ReactsAtTheFreshPosition()
    {
        // D4: OnPlaybackProgress lands while the tick's subtitle fetch is in flight (a
        // real extraction stalls up to 60 s). The reaction must build against the track's
        // FRESH position — the tick-start snapshot is a minute stale by submit time.
        using CoordinatorWorld world = FastCadenceWorld();
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules cadence, not due
        Assert.Empty(world.Sink.Requests);

        // Armed AFTER tick 1 so it fires only on the due tick's subtitle query — the hook
        // runs mid-fetch, between the tick-start position read and the signal build.
        world.Subtitles.OnQuery = (_, _) =>
            world.Coordinator.OnPlaybackProgress("s1", TimeSpan.FromSeconds(602), isPaused: false);

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.Single(world.Sink.Requests);
        Assert.Equal(TimeSpan.FromSeconds(602), world.Sink.Requests[0].Position); // fresh — not the 600 tick-start value
    }

    [Fact]
    public void PlaybackStart_ResetsTheSubtitleBackoff_EveryStartIncludingSameSessionRestarts()
    {
        // D3(b): the call sits BEFORE the firstBegin guard — a same-session restart (item
        // change) clears negative extraction state too, not just a fresh session.
        using CoordinatorWorld world = FastCadenceWorld();

        world.StartSession("s1", TimeSpan.FromMinutes(10));
        Assert.Equal(1, world.Subtitles.ResetBackoffCount);

        world.StartSession("s1", TimeSpan.FromMinutes(10)); // same session id, new item
        Assert.Equal(2, world.Subtitles.ResetBackoffCount);
    }
}
