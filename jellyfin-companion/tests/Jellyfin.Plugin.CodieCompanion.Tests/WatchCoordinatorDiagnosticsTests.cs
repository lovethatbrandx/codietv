using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using Codie.Companion.Core.Playback;
using Codie.Companion.Reactions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// Wave A (FIX-CADENCE-SPEC D1): the operator-facing transition logs — transitions ONLY
/// (steady 1 s ticks stay silent), the seek line reads the DIAGNOSTIC (a seek tick is
/// NotDue by construction), the gate recheck names the failing condition on its edges,
/// every attempt logs its outcome + next-due (Seam 2), and the turn drop is visible
/// (Information, was Debug).
/// </summary>
public class WatchCoordinatorDiagnosticsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private static CoordinatorWorld FastCadenceWorld(Action<CodieSettings>? configure = null, ILogger<WatchCoordinator>? log = null)
    {
        var world = new CoordinatorWorld(
            cfg =>
            {
                cfg.AmbientIntervalSeconds = 1;
                cfg.AmbientJitterSeconds = 0;
                configure?.Invoke(cfg);
            },
            log: log);
        world.Clock.UtcNow = T0;
        return world;
    }

    [Fact]
    public async Task BlockedTransition_LogsOnce_ThenStaysSilentAcrossSteadyTicks()
    {
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(log: log);
        world.Gate.Verdict = DeviceGateVerdict.Busy;
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // NotDue: never logged
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // due → DeviceBusy #1
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // due → still blocked: silent

        var blocked = log.Entries.Where(e => e.Message.Contains("ambient reaction blocked", StringComparison.Ordinal)).ToList();
        var entry = Assert.Single(blocked);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("DeviceBusy", entry.Message, StringComparison.Ordinal);

        // NotDue ticks above never produced a blocked line (spec-excluded reason).
        Assert.DoesNotContain(log.Messages, m => m.Contains("NotDue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BareNotDue_StaysSilent_ButNotDueWithSeekReset_LogsTheNumbers()
    {
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(log: log);
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // first tick: NotDue, no seek
        Assert.Empty(log.Entries); // steady not-due tick logs NOTHING

        // A real seek: +600 s of position over 2 s of wall clock (≥ 5 s tolerance).
        world.Coordinator.OnPlaybackProgress("s1", TimeSpan.FromSeconds(1200), isPaused: false);
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);

        // The seek tick IS NotDue (the reset re-pushes nextDue) — the DIAGNOSTIC drives
        // the line, never the reason.
        var seek = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Information, seek.Level);
        Assert.Contains("ambient cadence seek reset", seek.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(log.Messages, m => m.Contains("ambient reaction blocked", StringComparison.Ordinal));
        Assert.Empty(world.Sink.Requests); // NotDue: no attempt
    }

    [Fact]
    public async Task GateRecheck_LogsTheFailingCondition_OnItsEdgesOnly()
    {
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(log: log);
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // gate passes: no log
        Assert.Empty(log.Entries);

        world.Config.Current.EnabledLibraries = new[] { "lib-2" }; // track is lib-1 → first failing condition = library
        world.Config.RaiseChanged();
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // edge INTO gated
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // steady gated: silent

        world.Config.Current.EnabledLibraries = new[] { "lib-1" };
        world.Config.RaiseChanged();
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // edge OUT of gated

        string gated = Assert.Single(log.Messages, m => m.Contains("gated this tick", StringComparison.Ordinal));
        Assert.Contains("(library)", gated, StringComparison.Ordinal);
        Assert.Single(log.Messages, m => m.Contains("gate cleared", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AttemptFailure_LogsResultTurnStateAndExactNextDue()
    {
        // Seam 2: the failure cooldown (now + Interval, no jitter) was invisible before —
        // FastCadenceWorld pins Interval = 1 s / jitter = 0, so the due time is exact.
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(log: log);
        world.Sink.OnSubmit = request => new ReactionOutcome
        {
            RequestId = request.RequestId,
            State = ReactionTurnState.Busy,
            ErrorCode = "DEVICE_BUSY",
        };
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules, not due
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // due → attempt fails at T0+2

        string attempt = Assert.Single(log.Messages, m => m.Contains("ambient attempt", StringComparison.Ordinal));
        Assert.Contains("ambient attempt failed", attempt, StringComparison.Ordinal);
        Assert.Contains("turn state Busy", attempt, StringComparison.Ordinal);
        Assert.Contains("next reaction due 2026-11-24T12:00:03", attempt, StringComparison.Ordinal); // T0+2 s + 1 s interval, format :O
    }

    [Fact]
    public async Task TurnDrop_LogsAtInformation_NeverQueues()
    {
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(log: log);
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        Assert.True(world.Lock.TryAcquireAmbient(out IDisposable? lease)); // device busy elsewhere
        try
        {
            await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules, not due
            world.Clock.Advance(TimeSpan.FromSeconds(2));
            await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // due → slot lost

            var drop = Assert.Single(log.Entries, e => e.Message.Contains("ambient turn dropped", StringComparison.Ordinal));
            Assert.Equal(LogLevel.Information, drop.Level); // was Debug — invisible to the shipped log level
            Assert.Empty(world.Sink.Requests); // ambient NEVER queues — the frame is dropped (F9/Q4)
            Assert.DoesNotContain(log.Messages, m => m.Contains("ambient attempt", StringComparison.Ordinal));
        }
        finally
        {
            lease!.Dispose();
        }
    }

    [Fact]
    public async Task BlockedTransition_RelogsAfterThePathGatesAndReenters_SameBlockStillActive()
    {
        // Laurie MEDIUM: the gate/ambient early-returns are LEAVE edges of the blocked
        // engagement — without the clears at those edges, a re-entered path with the SAME
        // block still active computed entered=false and stayed silent forever. The path
        // left and came back; the log must re-fire (transition-once within each
        // engagement, never steady-repeat).
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(log: log);
        world.Gate.Verdict = DeviceGateVerdict.Busy;
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        // Engagement 1: due tick → DeviceBusy logged; the steady blocked tick stays silent.
        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules, not due
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // due → block #1
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // still blocked: silent
        Assert.Single(BlockedEntries(log));

        // The path LEAVES: library un-picked → gated ticks (block state cleared at the edge).
        world.Config.Current.EnabledLibraries = new[] { "lib-2" };
        world.Config.RaiseChanged();
        for (int i = 0; i < 3; i++)
        {
            world.Clock.Advance(TimeSpan.FromSeconds(2));
            await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        }

        Assert.Single(log.Messages, m => m.Contains("gated this tick", StringComparison.Ordinal)); // transition-once
        Assert.Single(BlockedEntries(log)); // nothing new logged while gated

        // The path RE-ENTERS with the SAME block still active (device still busy): the
        // first due tick must log block #2 — pre-fix this was the silent re-entry.
        world.Config.Current.EnabledLibraries = new[] { "lib-1" };
        world.Config.RaiseChanged();
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // gate cleared + due → block #2
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // steady again: silent

        var blocked = BlockedEntries(log);
        Assert.Equal(2, blocked.Count); // one per engagement
        Assert.All(blocked, b => Assert.Equal(LogLevel.Information, b.Level));
        Assert.All(blocked, b => Assert.Contains("DeviceBusy", b.Message, StringComparison.Ordinal));
        Assert.Single(log.Messages, m => m.Contains("gate cleared", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PausePastNextDue_ResumeTickFiresNoOverdueRequest_FreshIntervalStaysAlive()
    {
        // Bounce round 1 (BUG 1): D2's Δpos==0 skip removed the phantom-seek path that
        // used to reset cadence at resume, and production never reaches the in-policy
        // resume branch (ticks return while suspended) — so a pause past nextDue fired
        // an OVERDUE attempt at the first Watching tick (Big Head's HammerA B2: Sink
        // 1→2 at the resume tick). The resume seam (engine.OnResume, before DecideAsync)
        // must restart the interval instead.
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(log: log);
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // schedules (interval 1 s)
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // due → attempt #1 → next due T0+3
        Assert.Single(world.Sink.Requests);

        world.Coordinator.OnPlaybackProgress("s1", TimeSpan.FromSeconds(600), isPaused: true); // pause, position frozen
        world.Clock.Advance(TimeSpan.FromSeconds(8));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // suspended: early return (arms the seam); overdue since T0+3
        Assert.Single(world.Sink.Requests); // nothing evaluates during pause

        world.Coordinator.OnPlaybackProgress("s1", TimeSpan.FromSeconds(600), isPaused: false); // resume, position UNCHANGED
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // T0+11 — overdue WITHOUT the seam
        Assert.Single(world.Sink.Requests); // no immediate request at resume (pre-fix: 2)

        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // fresh interval (T0+12) now due
        Assert.Equal(2, world.Sink.Requests.Count); // cadence stayed alive after the seam
    }

    [Fact]
    public async Task AmbientOffAcrossAGateFlip_NoFalseResumeLine_SkipLogsOncePerEngagement()
    {
        // Big Head MINOR #2 (bounce round 1): ambient-off → un-pick → re-pick used to
        // print a FALSE "gate cleared — reactions resume" (reactions are still off) and
        // swallow the skip re-log — stale _lastAmbientSkip computed entered=false, so
        // the skip logged once instead of once per engagement. The enter-block
        // cross-clear re-arms the skip; the gate-cleared edge only claims resume when
        // the reaction path actually proceeds.
        var log = new RecordingLogger<WatchCoordinator>();
        using CoordinatorWorld world = FastCadenceWorld(cfg => cfg.AmbientEnabled = false, log: log);
        world.StartSession("s1", TimeSpan.FromSeconds(600));

        await world.Coordinator.RunTickAsync(T0, CancellationToken.None); // ambient off → skip #1
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // steady: silent
        Assert.Single(log.Messages, m => m.Contains("reaction path skipped", StringComparison.Ordinal));

        world.Config.Current.EnabledLibraries = new[] { "lib-2" }; // track is lib-1 → gated
        world.Config.RaiseChanged();
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // edge INTO gated
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // steady gated: silent

        world.Config.Current.EnabledLibraries = new[] { "lib-1" }; // gate clears; ambient STILL off
        world.Config.RaiseChanged();
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // re-entry
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None); // steady: silent

        // The path is still skipped: no line may claim reactions resumed.
        Assert.DoesNotContain(log.Messages, m => m.Contains("reactions resume", StringComparison.Ordinal));
        Assert.Single(log.Messages, m => m.Contains("gated this tick", StringComparison.Ordinal));
        // The skip logs once PER ENGAGEMENT: entry + re-entry after the gate flip.
        Assert.Equal(2, log.Messages.Count(m => m.Contains("reaction path skipped", StringComparison.Ordinal)));
    }

    private static List<(LogLevel Level, string Message)> BlockedEntries(RecordingLogger<WatchCoordinator> log)
        => log.Entries.Where(e => e.Message.Contains("ambient reaction blocked", StringComparison.Ordinal)).ToList();
}
