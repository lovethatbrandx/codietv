using System.Collections.Concurrent;
using Codie.Companion.Reactions;
using Xunit;

namespace Codie.Companion.Reactions.Tests;

public class CadencePolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static CadencePolicy Policy(IRandomSource? random = null, CadenceOptions? options = null)
        => new(options ?? CadenceOptions.Default, random ?? new FixedRandom(0));

    [Fact]
    public void FirstTick_OfSession_IsNeverDue()
    {
        var policy = Policy();

        CadenceVerdict verdict = policy.Evaluate(TestData.Signal(), null, T0);

        Assert.False(verdict.Allowed);
        Assert.Equal(ReactionSkipReason.NotDue, verdict.Reason);
    }

    [Fact]
    public void JitterDraws_StayWithinConfiguredBounds()
    {
        var random = new SeededRandom(seed: 1234);
        for (int i = 0; i < 1000; i++)
        {
            Assert.InRange(random.Next(-30, 31), -30, 30);
        }

        // The cadence draws exactly from [-jitter, +jitter] inclusive.
        var recording = new RecordingRandom();
        var policy = Policy(recording);
        policy.Evaluate(TestData.Signal(), null, T0);
        policy.RecordAttempt(T0, success: true);

        (int min, int max) = recording.Calls[^1];
        Assert.Equal(-30, min);
        Assert.Equal(31, max);
    }

    [Fact]
    public void Interval_IsJitteredDownAndUp_FromTheDraw()
    {
        var shortPolicy = Policy(new FixedRandom(-30));
        shortPolicy.Evaluate(TestData.Signal(), null, T0);
        shortPolicy.RecordAttempt(T0, success: true);

        Assert.Equal(ReactionSkipReason.NotDue, shortPolicy.Evaluate(TestData.Signal(positionSeconds: 59), null, T0 + TimeSpan.FromSeconds(59)).Reason);
        Assert.True(shortPolicy.Evaluate(TestData.Signal(positionSeconds: 60), null, T0 + TimeSpan.FromSeconds(60)).Allowed);

        var longPolicy = Policy(new FixedRandom(30));
        longPolicy.Evaluate(TestData.Signal(), null, T0);
        longPolicy.RecordAttempt(T0, success: true);

        Assert.Equal(ReactionSkipReason.NotDue, longPolicy.Evaluate(TestData.Signal(positionSeconds: 119), null, T0 + TimeSpan.FromSeconds(119)).Reason);
        Assert.True(longPolicy.Evaluate(TestData.Signal(positionSeconds: 120), null, T0 + TimeSpan.FromSeconds(120)).Allowed);
    }

    [Fact]
    public void OnResume_RestartsTheIntervalAndReanchors_NoOverdueOrPhantomSeek()
    {
        // Bounce round 1 (BUG 1): production never drives the in-policy resume branch —
        // the tick loop returns while the phase is not Watching, and the engine
        // short-circuits Paused before cadence — so after D2's Δpos==0 skip NOTHING
        // reset cadence at resume: a pause past nextDue fired an OVERDUE attempt (the
        // first post-resume Evaluate came back Allowed). OnResume is the seam; the F15
        // direct-drive branch keeps its own (unmodified) tests.
        var policy = Policy();
        CadenceVerdict first = policy.Evaluate(TestData.Signal(positionSeconds: 600), null, T0);
        Assert.Equal(ReactionSkipReason.NotDue, first.Reason); // schedules nextDue = T0+90

        // The pause: the policy sees NOTHING while suspended (ticks return early) and the
        // clock runs past nextDue — resume lands with the cadence already overdue.
        DateTimeOffset resumedAt = T0 + TimeSpan.FromSeconds(100); // nextDue T0+90 is in the past
        policy.OnResume(resumedAt, TimeSpan.FromSeconds(600));

        // The resume tick, position frozen: NotDue on the FRESH interval (pre-fix this
        // verdict was Allowed — the bug), and no diagnostic facet (no phantom seek line).
        CadenceVerdict atResume = policy.Evaluate(TestData.Signal(positionSeconds: 600), null, resumedAt + TimeSpan.FromSeconds(1));
        Assert.Equal(ReactionSkipReason.NotDue, atResume.Reason);
        Assert.Null(atResume.Diagnostic);

        // Normal-pace playback after resume: Δpos == elapsed → the re-anchored drift is
        // ≈0 → no phantom reset (a reset would reschedule AND carry SeekReset).
        CadenceVerdict pace = policy.Evaluate(TestData.Signal(positionSeconds: 610), null, resumedAt + TimeSpan.FromSeconds(11));
        Assert.Equal(ReactionSkipReason.NotDue, pace.Reason);
        Assert.Null(pace.Diagnostic);

        // The fresh interval is real: due 90 s after the RESUME, not after the stale nextDue.
        CadenceVerdict due = policy.Evaluate(TestData.Signal(positionSeconds: 610), null, resumedAt + TimeSpan.FromSeconds(91));
        Assert.True(due.Allowed);
    }

    [Fact]
    public void PerHourCap_BlocksThenRollsOff()
    {
        var options = CadenceOptions.Default with { MaxReactionsPerHour = 2 };
        var policy = Policy(options: options);
        policy.Evaluate(TestData.Signal(), null, T0);
        policy.RecordAttempt(T0, success: true);
        policy.RecordAttempt(T0 + TimeSpan.FromMinutes(1), success: true);

        CadenceVerdict blocked = policy.Evaluate(TestData.Signal(positionSeconds: 600), null, T0 + TimeSpan.FromMinutes(10));
        Assert.Equal(ReactionSkipReason.HourCapReached, blocked.Reason);

        // Rolling hour: attempts older than 60 min fall out of the window.
        CadenceVerdict rolled = policy.Evaluate(TestData.Signal(positionSeconds: 3720), null, T0 + TimeSpan.FromMinutes(62));
        Assert.True(rolled.Allowed);
    }

    [Fact]
    public void Seek_ResetsCadence()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(positionSeconds: 0), null, T0);
        policy.RecordAttempt(T0, success: true);

        // Normal playback keeps position in step with the wall clock: still on the old schedule.
        Assert.Equal(ReactionSkipReason.NotDue, policy.Evaluate(TestData.Signal(positionSeconds: 89), null, T0 + TimeSpan.FromSeconds(89)).Reason);

        // Position jumps +600 s while the wall clock advanced 1 s — a seek: fresh interval.
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(positionSeconds: 689), null, T0 + TimeSpan.FromSeconds(90)).Reason);

        // No second reset: normal playback from the seek point, due 90 s after the seek.
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(positionSeconds: 778), null, T0 + TimeSpan.FromSeconds(179)).Reason);
        Assert.True(policy.Evaluate(TestData.Signal(positionSeconds: 779), null, T0 + TimeSpan.FromSeconds(180)).Allowed);
    }

    [Fact]
    public void PauseThenResume_ResetsCadence()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(positionSeconds: 0), null, T0);
        policy.RecordAttempt(T0, success: true);

        Assert.Equal(
            ReactionSkipReason.Paused,
            policy.Evaluate(TestData.Signal(PlaybackState.Paused, positionSeconds: 50), null, T0 + TimeSpan.FromSeconds(50)).Reason);

        // Resume at t0+60 would be due under the old schedule — but pause resets it.
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(positionSeconds: 60), null, T0 + TimeSpan.FromSeconds(60)).Reason);
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(positionSeconds: 149), null, T0 + TimeSpan.FromSeconds(149)).Reason);
        Assert.True(policy.Evaluate(TestData.Signal(positionSeconds: 150), null, T0 + TimeSpan.FromSeconds(150)).Allowed);
    }

    [Fact]
    public void StoppedSignal_Skips()
    {
        var policy = Policy();

        CadenceVerdict verdict = policy.Evaluate(TestData.Signal(PlaybackState.Stopped), null, T0);

        Assert.Equal(ReactionSkipReason.Stopped, verdict.Reason);
    }

    [Fact]
    public void NewSession_ResetsCadence()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(sessionId: "s1", positionSeconds: 0), null, T0);
        policy.RecordAttempt(T0, success: true);

        // A different session would be due under the old schedule — a fresh session starts a new interval.
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(sessionId: "s2", positionSeconds: 95), null, T0 + TimeSpan.FromSeconds(95)).Reason);
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(sessionId: "s2", positionSeconds: 184), null, T0 + TimeSpan.FromSeconds(184)).Reason);
        Assert.True(policy.Evaluate(TestData.Signal(sessionId: "s2", positionSeconds: 185), null, T0 + TimeSpan.FromSeconds(185)).Allowed);
    }

    [Fact]
    public void DialogQuiet_SkipsOnLookBehindSide()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(), null, T0);
        policy.RecordAttempt(T0, success: true);

        // Dialog ended 10 s ago — inside the 15 s look-behind.
        CadenceVerdict verdict = policy.Evaluate(
            TestData.Signal(positionSeconds: 200), TestData.Window((175, 190, "recent")), T0 + TimeSpan.FromSeconds(200));

        Assert.Equal(ReactionSkipReason.DialogQuiet, verdict.Reason);
    }

    [Fact]
    public void DialogQuiet_SkipsOnLookAheadSide()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(), null, T0);
        policy.RecordAttempt(T0, success: true);

        // Dialog starts 10 s in the future — inside the 15 s look-ahead (subtitle-offset hedge, §3.2).
        CadenceVerdict verdict = policy.Evaluate(
            TestData.Signal(positionSeconds: 200), TestData.Window((210, 215, "incoming")), T0 + TimeSpan.FromSeconds(200));

        Assert.Equal(ReactionSkipReason.DialogQuiet, verdict.Reason);
    }

    [Fact]
    public void DialogQuiet_DoesNotSkip_WhenDialogIsOutsideTheWindow()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(), null, T0);
        policy.RecordAttempt(T0, success: true);

        // Dialog ended 20 s ago (past the 15 s look-behind) and nothing ahead.
        CadenceVerdict verdict = policy.Evaluate(
            TestData.Signal(positionSeconds: 200), TestData.Window((160, 180, "old")), T0 + TimeSpan.FromSeconds(200));

        Assert.True(verdict.Allowed);
    }

    [Fact]
    public void DialogQuiet_DisabledByConfig()
    {
        var options = CadenceOptions.Default with { SkipWhenDialogRecent = false };
        var policy = Policy(options: options);
        policy.Evaluate(TestData.Signal(), null, T0);
        policy.RecordAttempt(T0, success: true);

        CadenceVerdict verdict = policy.Evaluate(
            TestData.Signal(positionSeconds: 200), TestData.QuietAt(200), T0 + TimeSpan.FromSeconds(200));

        Assert.True(verdict.Allowed);
    }

    [Fact]
    public void FailurePacing_OneFullCooldown_NoJitterReduction()
    {
        var random = new FixedRandom(-30); // a success would shorten the interval; a failure must not
        var policy = Policy(random);
        policy.Evaluate(TestData.Signal(), null, T0);
        int drawsBefore = random.Calls.Count;

        policy.RecordAttempt(T0, success: false);

        Assert.Equal(drawsBefore, random.Calls.Count); // failure does not draw jitter — full cooldown
        Assert.Equal(ReactionSkipReason.NotDue, policy.Evaluate(TestData.Signal(positionSeconds: 89), null, T0 + TimeSpan.FromSeconds(89)).Reason);
        Assert.True(policy.Evaluate(TestData.Signal(positionSeconds: 90), null, T0 + TimeSpan.FromSeconds(90)).Allowed);
    }

    [Fact]
    public void SuccessPacing_UsesJitteredInterval()
    {
        var policy = Policy(new FixedRandom(-30));
        policy.Evaluate(TestData.Signal(), null, T0);

        policy.RecordAttempt(T0, success: true);

        Assert.Equal(ReactionSkipReason.NotDue, policy.Evaluate(TestData.Signal(positionSeconds: 59), null, T0 + TimeSpan.FromSeconds(59)).Reason);
        Assert.True(policy.Evaluate(TestData.Signal(positionSeconds: 60), null, T0 + TimeSpan.FromSeconds(60)).Allowed);
    }

    [Fact]
    public async Task ConcurrentEvaluateAndRecordAttempt_NoExceptions_CapMathCoherent()
    {
        // REVIEW-LAURIE 🟡5: ambient Evaluate ticks race sink-completion RecordAttempt —
        // an unlocked Queue<T> corrupts or throws straight into the cadence loop.
        var policy = new CadencePolicy(CadenceOptions.Default with { MaxReactionsPerHour = 40 }, new FixedRandom(0));
        var signal = TestData.Signal();
        var start = new ManualResetEventSlim(false);
        var errors = new ConcurrentQueue<Exception>();

        Task Worker(Action body) => Task.Run(() =>
        {
            start.Wait();
            try
            {
                body();
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
        });

        var tasks = new[]
        {
            Worker(() => { for (int i = 0; i < 3_000; i++) _ = policy.Evaluate(signal, null, T0); }),
            Worker(() => { for (int i = 0; i < 3_000; i++) _ = policy.Evaluate(signal, null, T0); }),
            Worker(() => { for (int i = 0; i < 1_500; i++) policy.RecordAttempt(T0 + TimeSpan.FromTicks(i + 1), success: true); }),
            Worker(() => { for (int i = 0; i < 1_500; i++) policy.RecordAttempt(T0 + TimeSpan.FromTicks(i + 1), success: false); }),
        };

        start.Set();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(errors);

        // Cap math coherent after the storm: 3 000 attempts inside the hour ≥ 40.
        Assert.Equal(ReactionSkipReason.HourCapReached, policy.Evaluate(signal, null, T0).Reason);

        // Cap roll-off coherent too: the final eval at T0+2h is DUE — the last RecordAttempt
        // landed ≈T0 with a 90 s interval, so nextDue (T0+90 s) is long past, and the
        // hour-cap window has rolled off (every attempt sits outside the T0+2h window).
        // The old assertion (NotDue) only passed because of the false-seek bug D2 removes
        // (static position + 7200 s elapsed → |drift| ≥ 5 → phantom reset) — precisely
        // the behavior this wave kills (spec-author-ratified exception, 2026-12-27).
        Assert.Equal(
            ReactionSkipReason.None,
            policy.Evaluate(signal, null, T0 + TimeSpan.FromHours(2)).Reason);
    }

    [Fact]
    public async Task ConcurrentRecordAttempts_CountIsExact_CapNotCorrupted()
    {
        // Exactly 40 concurrent attempts must cap; 38 must not — a lost or double-enqueued
        // Queue<T> entry flips one of these two assertions.
        var capped = new CadencePolicy(CadenceOptions.Default with { MaxReactionsPerHour = 40 }, new FixedRandom(0));
        await RecordConcurrentlyAsync(capped, perWorker: 20, workers: 2);
        Assert.Equal(ReactionSkipReason.HourCapReached, capped.Evaluate(TestData.Signal(), null, T0).Reason);

        var under = new CadencePolicy(CadenceOptions.Default with { MaxReactionsPerHour = 40 }, new FixedRandom(0));
        await RecordConcurrentlyAsync(under, perWorker: 19, workers: 2);
        Assert.NotEqual(ReactionSkipReason.HourCapReached, under.Evaluate(TestData.Signal(), null, T0).Reason);
    }

    private static async Task RecordConcurrentlyAsync(CadencePolicy policy, int perWorker, int workers)
    {
        var errors = new ConcurrentQueue<Exception>();
        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < perWorker; i++)
                {
                    policy.RecordAttempt(T0 + TimeSpan.FromTicks(i + 1), success: true);
                }
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
        })).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
    }

    // --- Wave A (FIX-CADENCE-SPEC D2): anchor to observed position CHANGES only ---

    [Fact]
    public void SlowReportingClient_ReportsEvery10Seconds_NeverResetsCadence()
    {
        // D2 PROOF-OF-CAUSE: a ~10-second-report client under a 1 s tick loop. Between
        // reports the position is static; at each report it jumps +10 s in one lump.
        // Pre-fix code measured that lump against the PREVIOUS TICK (lastAt), so every
        // report read drift ≈ +9 ≥ 5 → phantom seek → _nextDue re-pushed past due on
        // EVERY report → cadence never fires (the owner's bug). Post-fix the check runs
        // only on observed position changes measured against the last CHANGE (Δpos 10 vs
        // elapsed 10 → drift 0) → the schedule survives to its due time.
        var policy = Policy(); // FixedRandom(0) → exact 90 s interval
        policy.Evaluate(TestData.Signal(positionSeconds: 0), null, T0);
        policy.RecordAttempt(T0, success: true); // due at T0 + 90 s

        for (int t = 1; t <= 89; t++)
        {
            double reported = Math.Floor(t / 10.0) * 10; // reports land at t = 10, 20, …
            CadenceVerdict tick = policy.Evaluate(
                TestData.Signal(positionSeconds: reported), null, T0 + TimeSpan.FromSeconds(t));
            Assert.Equal(ReactionSkipReason.NotDue, tick.Reason); // counting to the interval
        }

        // THE assertion: still due at exactly the interval — fails against pre-fix code
        // (the t = 90 report phantom-resets → NotDue).
        CadenceVerdict due = policy.Evaluate(
            TestData.Signal(positionSeconds: 90), null, T0 + TimeSpan.FromSeconds(90));
        Assert.True(due.Allowed);
        Assert.Null(due.Diagnostic); // no seek happened — nothing to report
    }

    [Fact]
    public void SamePositionReported_Every10Seconds_NeverResetsCadence()
    {
        // A client that reports the SAME position every 10 s (Δpos 0 at every report).
        // Pre-fix: each slow eval read drift = 0 − 10 = −10 → phantom reset per report;
        // post-fix: Δpos == 0 skips the check and leaves the anchor untouched.
        var policy = Policy();
        policy.Evaluate(TestData.Signal(positionSeconds: 42), null, T0);
        policy.RecordAttempt(T0, success: true);

        for (int t = 10; t <= 80; t += 10)
        {
            CadenceVerdict tick = policy.Evaluate(
                TestData.Signal(positionSeconds: 42), null, T0 + TimeSpan.FromSeconds(t));
            Assert.Equal(ReactionSkipReason.NotDue, tick.Reason);
            Assert.Null(tick.Diagnostic);
        }

        Assert.True(policy.Evaluate(
            TestData.Signal(positionSeconds: 42), null, T0 + TimeSpan.FromSeconds(90)).Allowed);
    }

    [Fact]
    public void SlowTickSixSecondStaticPosition_NeverResetsCadence()
    {
        // Slow loop: 6 s between evals (≥ the 5 s tolerance), position static (a client
        // that reports nothing). Pre-fix: drift = 0 − 6 = −6 → phantom seek EVERY tick;
        // post-fix: Δpos == 0 → the check never runs and the schedule survives.
        var policy = Policy();
        policy.Evaluate(TestData.Signal(positionSeconds: 300), null, T0);
        policy.RecordAttempt(T0, success: true);

        for (int t = 6; t <= 84; t += 6)
        {
            Assert.Equal(
                ReactionSkipReason.NotDue,
                policy.Evaluate(TestData.Signal(positionSeconds: 300), null, T0 + TimeSpan.FromSeconds(t)).Reason);
        }

        Assert.True(policy.Evaluate(
            TestData.Signal(positionSeconds: 300), null, T0 + TimeSpan.FromSeconds(90)).Allowed);
    }

    [Fact]
    public void RealSeekBackward_StillResetsCadence()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(positionSeconds: 0), null, T0);
        policy.RecordAttempt(T0, success: true);

        // Normal playback keeps position in step with the wall clock.
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(positionSeconds: 89), null, T0 + TimeSpan.FromSeconds(89)).Reason);

        // Position jumps BACK 89 s while the wall clock advances 1 s — a backward seek
        // must reset exactly like a forward one (|drift|).
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(positionSeconds: 0), null, T0 + TimeSpan.FromSeconds(90)).Reason);

        // Normal playback from the seek point: due 90 s after the seek, no second reset.
        Assert.Equal(
            ReactionSkipReason.NotDue,
            policy.Evaluate(TestData.Signal(positionSeconds: 89), null, T0 + TimeSpan.FromSeconds(179)).Reason);
        Assert.True(policy.Evaluate(TestData.Signal(positionSeconds: 90), null, T0 + TimeSpan.FromSeconds(180)).Allowed);
    }

    [Fact]
    public void Seek_CarriesExactDiagnosticNumbers()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(positionSeconds: 0), null, T0);
        policy.RecordAttempt(T0, success: true);
        policy.Evaluate(TestData.Signal(positionSeconds: 89), null, T0 + TimeSpan.FromSeconds(89)); // in-step anchor

        // Position jumps +600 s while the wall clock advances 1 s.
        CadenceVerdict verdict = policy.Evaluate(
            TestData.Signal(positionSeconds: 689), null, T0 + TimeSpan.FromSeconds(90));

        Assert.Equal(ReactionSkipReason.NotDue, verdict.Reason);
        Assert.NotNull(verdict.Diagnostic);
        Assert.True(verdict.Diagnostic!.SeekReset);
        Assert.Equal(600d, verdict.Diagnostic.SeekDeltaPositionSeconds, 3); // 689 − 89
        Assert.Equal(1d, verdict.Diagnostic.SeekElapsedSeconds, 3);         // 90 − 89
        Assert.Equal(599d, verdict.Diagnostic.SeekDriftSeconds, 3);         // Δpos − elapsed
        Assert.Equal(0, verdict.Diagnostic.QuietLineCount);                 // the seek facet only
        Assert.Null(verdict.Diagnostic.QuietNearestOffsetSeconds);

        // A plain NotDue (nothing happened) carries no diagnostic.
        Assert.Null(policy.Evaluate(
            TestData.Signal(positionSeconds: 690), null, T0 + TimeSpan.FromSeconds(91)).Diagnostic);
    }

    [Fact]
    public void DialogQuiet_CarriesLineCountAndNearestOffset()
    {
        var policy = Policy();
        policy.Evaluate(TestData.Signal(), null, T0);
        policy.RecordAttempt(T0, success: true);

        // Position 200 s: (175,190) sits behind (offset −10 s), (205,215) ahead
        // (offset +5 s) — both inside the 15 s window; the NEAREST line is the ahead one.
        CadenceVerdict verdict = policy.Evaluate(
            TestData.Signal(positionSeconds: 200),
            TestData.Window((175, 190, "behind"), (205, 215, "ahead")),
            T0 + TimeSpan.FromSeconds(200));

        Assert.Equal(ReactionSkipReason.DialogQuiet, verdict.Reason);
        Assert.NotNull(verdict.Diagnostic);
        Assert.False(verdict.Diagnostic!.SeekReset); // the quiet facet, not the seek facet
        Assert.Equal(0d, verdict.Diagnostic.SeekDriftSeconds, 3);
        Assert.Equal(2, verdict.Diagnostic.QuietLineCount);
        Assert.Equal(5d, verdict.Diagnostic.QuietNearestOffsetSeconds!.Value, 3);
    }

    private sealed class RecordingRandom : IRandomSource
    {
        public List<(int Min, int MaxExclusive)> Calls { get; } = new();

        public int Next(int minInclusive, int maxExclusive)
        {
            Calls.Add((minInclusive, maxExclusive));
            return 0;
        }
    }
}
