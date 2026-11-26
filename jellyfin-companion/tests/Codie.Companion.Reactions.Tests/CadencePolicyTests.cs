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

        // Roll-off coherent too: past the hour the cap clears and the scheduler still runs
        // (FixedRandom under the lock → exact 90 s interval → NotDue, not a corrupted state).
        Assert.Equal(
            ReactionSkipReason.NotDue,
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
