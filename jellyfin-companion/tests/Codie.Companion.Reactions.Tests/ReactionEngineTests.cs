using System.Collections.Concurrent;
using Codie.Companion.Reactions;
using Xunit;

namespace Codie.Companion.Reactions.Tests;

public class ReactionEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public TestClock Clock { get; } = new(T0);

        public IRandomSource Random { get; }

        public ICadencePolicy Cadence { get; }

        public FakeDeviceGate Gate { get; } = new();

        public FakeFrameSource Frames { get; } = new();

        public WatchLog Log { get; }

        public ReactionEngine Engine { get; }

        public Fixture(CadenceOptions? cadence = null, ReactionEngineOptions? engine = null, FilterOptions? filter = null, PromptOptions? prompt = null, ICadencePolicy? policy = null, IRandomSource? random = null)
        {
            Random = random ?? new FixedRandom(0);
            Cadence = policy ?? new CadencePolicy(cadence ?? CadenceOptions.Default, Random);
            Log = new WatchLog();
            Engine = new ReactionEngine(
                Cadence,
                new FilterPipeline(filter ?? FilterOptions.Default),
                new PromptBuilder(prompt ?? PromptOptions.Default, Random),
                Log,
                Gate,
                Frames,
                Clock,
                engine ?? ReactionEngineOptions.Default);
        }

        /// <summary>Brings the ambient schedule due (fresh session + full interval elapsed, draw 0).</summary>
        public void MakeDue(double elapsedSeconds = 91, string sessionId = "session-1")
        {
            Engine.DecideAsync(new ReactionInput
            {
                Signal = TestData.Signal(sessionId: sessionId, positionSeconds: 0),
                Trigger = TriggerKind.AmbientTick,
            }, CancellationToken.None).GetAwaiter().GetResult();
            Clock.AdvanceSeconds(elapsedSeconds);
        }
    }

    private static ReactionInput Ambient(DialogWindow? window = null, double positionSeconds = 91, string sessionId = "session-1")
        => new()
        {
            Signal = TestData.Signal(sessionId: sessionId, positionSeconds: positionSeconds),
            Trigger = TriggerKind.AmbientTick,
            Window = window,
        };

    private static async Task<ReactionSkipReason> SkipOfAsync(Fixture fixture, ReactionInput input)
    {
        ReactionDecision decision = await fixture.Engine.DecideAsync(input, CancellationToken.None);
        Assert.False(decision.IsReaction);
        return decision.SkipReason;
    }

    [Fact]
    public async Task Paused_SkipsBeforeAnythingElse()
    {
        var fixture = new Fixture();

        ReactionSkipReason reason = await SkipOfAsync(fixture, new ReactionInput
        {
            Signal = TestData.Signal(PlaybackState.Paused),
            Trigger = TriggerKind.AmbientTick,
        });

        Assert.Equal(ReactionSkipReason.Paused, reason);
        Assert.Equal(0, fixture.Gate.CallCount);
        Assert.Equal(0, fixture.Frames.CallCount);
    }

    [Fact]
    public async Task Stopped_Skips()
    {
        var fixture = new Fixture();

        ReactionSkipReason reason = await SkipOfAsync(fixture, new ReactionInput
        {
            Signal = TestData.Signal(PlaybackState.Stopped),
            Trigger = TriggerKind.AmbientTick,
        });

        Assert.Equal(ReactionSkipReason.Stopped, reason);
    }

    [Fact]
    public async Task NotDue_Skips_WithoutTouchingDeviceOrFrame()
    {
        var fixture = new Fixture();

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(TestData.QuietAt(0), positionSeconds: 0));

        Assert.Equal(ReactionSkipReason.NotDue, reason);
        Assert.Equal(0, fixture.Gate.CallCount); // skipped reactions cost nothing (§3.3)
        Assert.Equal(0, fixture.Frames.CallCount);
    }

    [Fact]
    public async Task DialogStillBuffers_OnTicksThatSkip()
    {
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        var window = TestData.Window((0, 5, "buffered line"));

        await SkipOfAsync(fixture, Ambient(window, positionSeconds: 0));

        Assert.Single(fixture.Log.RecentDialog(TimeSpan.FromMinutes(10), fixture.Clock.UtcNow));
        Assert.Equal("buffered line", fixture.Log.RecentDialog(TimeSpan.FromMinutes(10), fixture.Clock.UtcNow)[0].Lines[0].Text);
    }

    [Fact]
    public async Task HourCap_Skips()
    {
        var fixture = new Fixture();
        fixture.MakeDue();
        for (int i = 0; i < 40; i++)
        {
            fixture.Cadence.RecordAttempt(fixture.Clock.UtcNow - TimeSpan.FromSeconds(1), success: true);
        }

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient());

        Assert.Equal(ReactionSkipReason.HourCapReached, reason);
        Assert.Equal(0, fixture.Frames.CallCount);
    }

    [Fact]
    public async Task DialogQuiet_Skips()
    {
        var fixture = new Fixture();
        fixture.MakeDue();

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(TestData.QuietAt(91)));

        Assert.Equal(ReactionSkipReason.DialogQuiet, reason);
        Assert.Equal(0, fixture.Frames.CallCount);
    }

    [Fact]
    public async Task NoDialog_SkipsWhenContextOnButWindowEmpty()
    {
        var fixture = new Fixture();
        fixture.MakeDue();

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(DialogWindow.Empty));

        Assert.Equal(ReactionSkipReason.NoDialog, reason);
        Assert.Equal(0, fixture.Gate.CallCount); // filter runs before the device pre-check
    }

    [Fact]
    public async Task BlockedContent_Skips()
    {
        var fixture = new Fixture(filter: new FilterOptions { BlockedWords = new[] { "forbidden" } });
        fixture.MakeDue();

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(TestData.Window((61, 70, "a forbidden word"))));

        Assert.Equal(ReactionSkipReason.BlockedContent, reason);
        Assert.Equal(0, fixture.Gate.CallCount);
    }

    [Fact]
    public async Task DeviceUnavailable_SkipsBeforeFrameExtraction()
    {
        var fixture = new Fixture();
        fixture.MakeDue();
        fixture.Gate.Verdict = DeviceGateVerdict.Unavailable;

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(TestData.Window((61, 70, "dialog"))));

        Assert.Equal(ReactionSkipReason.DeviceUnavailable, reason);
        Assert.Equal(1, fixture.Gate.CallCount);
        Assert.Equal(0, fixture.Frames.CallCount); // no ffmpeg spend on an unavailable device
    }

    [Fact]
    public async Task FrameFailure_SkipsAsFrameUnavailable()
    {
        var fixture = new Fixture();
        fixture.MakeDue();
        fixture.Frames.ThrowOnExtract = new InvalidOperationException("ffmpeg exploded");

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(TestData.Window((61, 70, "dialog"))));

        Assert.Equal(ReactionSkipReason.FrameUnavailable, reason);
    }

    [Fact]
    public async Task AmbientBuiltRequest_CarriesCleanDefaultsAndFrame()
    {
        var fixture = new Fixture();
        fixture.MakeDue();

        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "we're going in"))), CancellationToken.None);

        Assert.True(decision.IsReaction);
        ReactionRequest request = decision.Request!;
        Assert.Equal(ReactionRetention.None, request.Retention); // F8/Q13
        Assert.False(request.Interrupt); // F9
        Assert.Equal(ReactionTools.None, request.Tools); // §6 decision 4
        Assert.Equal(ReactionRequest.TextBudgetChars, request.TextBudget);
        Assert.Equal(TriggerKind.AmbientTick, request.Trigger);
        Assert.Equal(640, request.FrameGrab.Width);
        Assert.True(request.PromptText.Length <= ReactionRequest.TextBudgetChars);
        Assert.Equal("en", request.Context.Language);
        Assert.Equal("Blade Runner", request.Context.Title);
        Assert.NotEqual(Guid.Empty, request.RequestId);
        Assert.Equal(1, fixture.Frames.CallCount);
    }

    [Fact]
    public async Task Diagnostic_BypassesCadence_UsesDiagnosticPolicy()
    {
        var fixture = new Fixture(engine: ReactionEngineOptions.Default with
        {
            DiagnosticRetention = ReactionRetention.Chat,
            DiagnosticInterrupt = true,
        });

        // Fresh session — not due — yet a diagnostic must go out immediately.
        ReactionDecision decision = await fixture.Engine.DecideAsync(new ReactionInput
        {
            Signal = TestData.Signal(positionSeconds: 0),
            Trigger = TriggerKind.Diagnostic,
            Window = TestData.Window((0, 5, "opening scene")),
        }, CancellationToken.None);

        Assert.True(decision.IsReaction);
        Assert.Equal(ReactionRetention.Chat, decision.Request!.Retention);
        Assert.True(decision.Request.Interrupt);
        Assert.Equal(TriggerKind.Diagnostic, decision.Request.Trigger);
    }

    [Fact]
    public async Task OnDemand_BypassesCadenceToo()
    {
        var fixture = new Fixture();

        ReactionDecision decision = await fixture.Engine.DecideAsync(new ReactionInput
        {
            Signal = TestData.Signal(positionSeconds: 0),
            Trigger = TriggerKind.OnDemand,
            Window = TestData.Window((0, 5, "hi")),
        }, CancellationToken.None);

        Assert.True(decision.IsReaction);
    }

    [Fact]
    public async Task Request_PromptQuotesRecentReactionsFromWatchLog()
    {
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.Log.RecordMoment(T0, TimeSpan.FromSeconds(10), "my earlier remark", ReactionAngle.Mood, Array.Empty<DialogLine>());
        fixture.MakeDue();

        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);

        Assert.Contains("my earlier remark", decision.Request!.PromptText, StringComparison.Ordinal);
        Assert.Contains("my earlier remark", decision.Request.Context.LastReactions);
    }

    [Fact]
    public async Task RecordOutcome_Success_AdancesSceneStateAndSchedulesJitteredNext()
    {
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.MakeDue();
        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);
        ReactionRequest request = decision.Request!;

        fixture.Engine.RecordOutcome(request, new ReactionOutcome
        {
            RequestId = request.RequestId,
            State = ReactionTurnState.Completed,
            AssistantText = "here it comes",
        });

        WatchMoment moment = Assert.Single(fixture.Log.LatestMoments(10));
        Assert.Equal("here it comes", moment.CodieLine);
        Assert.Equal(ReactionAngle.Moment, moment.Angle);
        Assert.Equal(request.Position, moment.Position);

        // Jittered next interval: draw 0 → 90 s from the outcome.
        Assert.Equal(ReactionSkipReason.NotDue, await SkipOfAsync(fixture, Ambient(positionSeconds: 92)));
    }

    [Fact]
    public async Task RecordOutcome_Failure_AdvancesCooldownButNotSceneState()
    {
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.MakeDue();
        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);
        ReactionRequest request = decision.Request!;

        fixture.Engine.RecordOutcome(request, new ReactionOutcome
        {
            RequestId = request.RequestId,
            State = ReactionTurnState.Busy,
            ErrorCode = "DEVICE_BUSY",
        });

        Assert.Empty(fixture.Log.LatestMoments(10)); // scene state untouched on failure (trigger.mjs)

        // One full cooldown: not due at +89 s...
        Assert.Equal(ReactionSkipReason.NotDue, await SkipOfAsync(fixture, Ambient(positionSeconds: 91)));

        // ...due at +90 s: a fresh attempt, free to build again.
        fixture.Clock.AdvanceSeconds(90);
        ReactionDecision retry = await fixture.Engine.DecideAsync(Ambient(TestData.Window((151, 160, "dialog")), positionSeconds: 181), CancellationToken.None);
        Assert.True(retry.IsReaction);
        Assert.Empty(fixture.Log.LatestMoments(10)); // still no scene advance until a success lands
    }

    [Fact]
    public async Task RecordOutcome_TimedOut_CountsAsHeard()
    {
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.MakeDue();
        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);

        fixture.Engine.RecordOutcome(decision.Request!, new ReactionOutcome
        {
            RequestId = decision.Request!.RequestId,
            State = ReactionTurnState.TimedOut,
        });

        Assert.Single(fixture.Log.LatestMoments(10)); // treated as heard — never resent (§3.1)
    }

    [Fact]
    public async Task RecordOutcome_Failure_ThenSuccess_KeepsLastFiveAccurate()
    {
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.MakeDue();

        ReactionDecision first = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "d"))), CancellationToken.None);
        fixture.Engine.RecordOutcome(first.Request!, new ReactionOutcome
        {
            RequestId = first.Request!.RequestId,
            State = ReactionTurnState.Failed,
            ErrorCode = "DEVICE_BUSY",
        });

        // Failure must not appear as a reaction in the anti-repetition feed.
        Assert.DoesNotContain(fixture.Log.LatestMoments(10), m => m.Kind == WatchMomentKind.Reaction);

        fixture.Clock.AdvanceSeconds(91);
        ReactionDecision second = await fixture.Engine.DecideAsync(Ambient(TestData.Window((151, 160, "d")), positionSeconds: 182), CancellationToken.None);
        fixture.Engine.RecordOutcome(second.Request!, new ReactionOutcome
        {
            RequestId = second.Request!.RequestId,
            State = ReactionTurnState.Completed,
            AssistantText = "spoken line",
        });

        Assert.Equal("spoken line", fixture.Log.LatestMoments(10).First().CodieLine);
    }

    [Fact]
    public async Task SeekMoment_FromWatchLog_DoesNotPolluteReactionQuotes()
    {
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.Log.RecordPosition(TimeSpan.FromSeconds(10), T0);
        fixture.Log.RecordPosition(TimeSpan.FromSeconds(900), T0 + TimeSpan.FromSeconds(1)); // jump → seek moment
        fixture.MakeDue();

        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);

        Assert.Empty(decision.Request!.Context.LastReactions); // no Codie lines yet
        Assert.Contains("<recent_dialog>", decision.Request.PromptText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeviceBusy_SkipsAsDeviceBusy_NotDeviceUnavailable()
    {
        var fixture = new Fixture();
        fixture.MakeDue();
        fixture.Gate.Verdict = DeviceGateVerdict.Busy;

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(TestData.Window((61, 70, "dialog"))));

        Assert.Equal(ReactionSkipReason.DeviceBusy, reason); // F9/Q4 turn lock ≠ unreachable
        Assert.Equal(1, fixture.Gate.CallCount);
        Assert.Equal(0, fixture.Frames.CallCount); // skip before the expensive grab
    }

    [Fact]
    public async Task NoDialog_AppliesToDiagnosticTrigger_Pinned()
    {
        // Pinned: NoDialog is part of the filter contract (§3.3), not a cadence rule —
        // diagnostics bypass cadence but still skip when context is on and nothing is in range.
        var fixture = new Fixture();

        ReactionSkipReason reason = await SkipOfAsync(fixture, new ReactionInput
        {
            Signal = TestData.Signal(positionSeconds: 0),
            Trigger = TriggerKind.Diagnostic,
            Window = DialogWindow.Empty,
        });

        Assert.Equal(ReactionSkipReason.NoDialog, reason);
        Assert.Equal(0, fixture.Gate.CallCount);
    }

    [Fact]
    public async Task NoDialog_AppliesToOnDemandTrigger_Pinned()
    {
        var fixture = new Fixture();

        ReactionSkipReason reason = await SkipOfAsync(fixture, new ReactionInput
        {
            Signal = TestData.Signal(positionSeconds: 0),
            Trigger = TriggerKind.OnDemand,
            Window = DialogWindow.Empty,
        });

        Assert.Equal(ReactionSkipReason.NoDialog, reason);
    }

    [Fact]
    public async Task BlockedDialog_NeverEntersWatchLog_FilterOnWrite()
    {
        // F10 filter-on-write: blocked content must not reach any recall read surface.
        var fixture = new Fixture(filter: new FilterOptions { BlockedWords = new[] { "forbidden" } });
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.MakeDue();

        ReactionSkipReason reason = await SkipOfAsync(fixture, Ambient(TestData.Window(
            (61, 65, "a clean line"),
            (65, 70, "a forbidden word")), positionSeconds: 91));

        Assert.Equal(ReactionSkipReason.BlockedContent, reason);
        Assert.Empty(fixture.Log.RecentDialog(TimeSpan.FromMinutes(10), fixture.Clock.UtcNow)); // raw window dropped whole
        Assert.DoesNotContain(
            fixture.Log.RecentMoments(TimeSpan.FromMinutes(10), fixture.Clock.UtcNow),
            m => m.Dialog.Any(l => l.Text.Contains("forbidden", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task CleanDialog_StillBuffersOnSkippingTicks_AfterFilterOnWrite()
    {
        var fixture = new Fixture(filter: new FilterOptions { BlockedWords = new[] { "forbidden" } });
        fixture.Log.TryBeginSession(TestData.Session(), T0);

        // NotDue tick (skips) — the clean window must still buffer for recall.
        await SkipOfAsync(fixture, Ambient(TestData.Window((0, 5, "buffered line")), positionSeconds: 0));

        IReadOnlyList<WatchDialogEntry> recall = fixture.Log.RecentDialog(TimeSpan.FromMinutes(10), fixture.Clock.UtcNow);
        Assert.Single(recall);
        Assert.Equal("buffered line", recall[0].Lines[0].Text);
    }

    [Fact]
    public async Task SeekStorm_PromptStillQuotesReactions_AndAngleBlacklistNonEmpty()
    {
        // 20 seek moments interleaved with 3 reactions (23 total > the engine's read window):
        // quotes and the angle blacklist must come from the reaction-only feed.
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);

        DateTimeOffset posWall = T0;
        TimeSpan pos = TimeSpan.FromSeconds(10);
        fixture.Log.RecordPosition(pos, posWall); // baseline so every subsequent call flags the jump
        for (int i = 0; i < 3; i++)
        {
            fixture.Log.RecordMoment(posWall, pos, $"reaction number {i}", AngleFor(i), Array.Empty<DialogLine>());

            int seeks = i switch { 0 => 6, 1 => 7, _ => 7 }; // 6+7+7 = 20 seeks
            for (int s = 0; s < seeks; s++)
            {
                posWall += TimeSpan.FromSeconds(1);
                pos += TimeSpan.FromSeconds(600); // |moved − wall| ≫ 5 s → auto Seek moment
                fixture.Log.RecordPosition(pos, posWall);
            }
        }

        Assert.Equal(23, fixture.Log.LatestMoments(50).Count); // the storm is real
        fixture.MakeDue();

        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);

        ReactionRequest request = decision.Request!;
        Assert.Equal(3, request.Context.LastReactions.Count);
        Assert.Contains("reaction number 0", request.Context.LastReactions);
        Assert.Contains("reaction number 1", request.Context.LastReactions);
        Assert.Contains("reaction number 2", request.Context.LastReactions);
        Assert.Contains("reaction number 2", request.PromptText, StringComparison.Ordinal);
        Assert.Contains("reaction number 0", request.PromptText, StringComparison.Ordinal);

        // Angles newest-first [Moment, Mood, Genre] → blacklist {Moment, Mood} → open = [World, Genre]
        // → FixedRandom(0) picks World. With an EMPTY blacklist open would start at Moment —
        // so Angle == World proves the reaction-only feed carried the angle history through.
        Assert.Equal(ReactionAngle.World, request.Angle);
    }

    [Fact]
    public async Task EngineLocale_DrivesPromptInstruction_AndContextLanguage()
    {
        // REVIEW-LAURIE 🟡10: locale lives ONLY on the engine — the prompt's Speak-only
        // instruction and the device context must derive from the same value.
        var fixture = new Fixture(engine: ReactionEngineOptions.Default with { Locale = "ja" });
        fixture.MakeDue();

        ReactionDecision decision = await fixture.Engine.DecideAsync(Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);

        ReactionRequest request = decision.Request!;
        Assert.Equal("ja", request.Context.Language);
        Assert.Contains("Speak only Japanese", request.PromptText, StringComparison.Ordinal);
        Assert.DoesNotContain("Speak only English", request.PromptText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecordOutcome_ConcurrentWithCadenceEvaluate_NoExceptions()
    {
        // REVIEW-LAURIE 🟡5 reach path: TestReaction completion calls RecordOutcome on one
        // task while the ambient loop Evaluates on another (ReactionEngine.cs:64,169,173).
        var fixture = new Fixture();
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        var request = HandBuiltRequest();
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
            Worker(() => { for (int i = 0; i < 2_000; i++) _ = fixture.Cadence.Evaluate(TestData.Signal(), null, T0); }),
            Worker(() =>
            {
                for (int i = 0; i < 2_000; i++)
                {
                    fixture.Engine.RecordOutcome(request, new ReactionOutcome
                    {
                        RequestId = request.RequestId,
                        State = ReactionTurnState.Completed,
                        AssistantText = $"line-{i}",
                    });
                }
            }),
        };

        start.Set();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(errors); // locked WatchLog + locked CadencePolicy survive the cross-task race
        Assert.NotEmpty(fixture.Log.LatestReactions(50));
    }

    private static ReactionRequest HandBuiltRequest() => new()
    {
        RequestId = Guid.NewGuid(),
        FrameGrab = new ReactionFrame { Jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, Width = 640, Height = 360, Position = TimeSpan.Zero },
        PromptText = "x",
        Context = new ReactionContext { Title = "t", Language = "en" },
        Retention = ReactionRetention.None,
        Interrupt = false,
        Tools = ReactionTools.None,
        TextBudget = ReactionRequest.TextBudgetChars,
        Angle = ReactionAngle.Moment,
        ItemId = "item-1",
        Position = TimeSpan.Zero,
        Trigger = TriggerKind.AmbientTick,
    };

    [Fact]
    public async Task SinkContract_FakeSink_ReceivesEngineBuiltRequestIntact()
    {
        // REVIEW-SLOP group 3: IReactionSink/FakeReactionSink were orphaned — one real test
        // pins the ReactionRequest shape that crosses the engine→sink boundary (§3.5).
        var fixture = new Fixture();
        fixture.MakeDue();
        ReactionDecision decision = await fixture.Engine.DecideAsync(
            Ambient(TestData.Window((61, 70, "we're going in"))), CancellationToken.None);
        ReactionRequest request = decision.Request!;

        var sink = new FakeReactionSink();
        ReactionOutcome outcome = await sink.SubmitAsync(request, CancellationToken.None);

        ReactionRequest delivered = Assert.Single(sink.Requests);
        Assert.Same(request, delivered); // the built request crosses intact — not rebuilt at the seam
        Assert.Equal(request.RequestId, outcome.RequestId); // outcome correlates via the idempotency key
        Assert.NotEqual(Guid.Empty, delivered.RequestId);
        Assert.Equal(ReactionRequest.TextBudgetChars, delivered.TextBudget);
        Assert.True(delivered.PromptText.Length <= delivered.TextBudget);
        Assert.Equal(640, delivered.FrameGrab.Width);
        Assert.NotEmpty(delivered.FrameGrab.Jpeg);
        Assert.Equal("Blade Runner", delivered.Context.Title);
        Assert.Equal("en", delivered.Context.Language);
        Assert.Equal(TriggerKind.AmbientTick, delivered.Trigger);
        Assert.Equal("item-1", delivered.ItemId);
    }

    [Fact]
    public async Task RecentReactionCount_IsTheSingleQuoteKnob_BuilderDoesNotRecap()
    {
        // One-knob ruling (REVIEW-SLOP group 6): the engine trims to RecentReactionCount and
        // the builder quotes exactly what it receives — a config N above 5 used to be silently
        // re-capped at 5 inside the builder.
        var fixture = new Fixture(engine: ReactionEngineOptions.Default with { RecentReactionCount = 7 });
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        for (int i = 0; i < 9; i++)
        {
            fixture.Log.RecordMoment(T0 + TimeSpan.FromTicks(i), TimeSpan.FromSeconds(i), $"line-{i}", ReactionAngle.Moment, Array.Empty<DialogLine>());
        }

        fixture.MakeDue();
        ReactionDecision decision = await fixture.Engine.DecideAsync(
            Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);

        ReactionRequest request = decision.Request!;
        Assert.Equal(7, request.Context.LastReactions.Count); // engine knob
        Assert.Contains("7) line-2", request.PromptText); // builder quoted all 7 (pre-fix: 5)
        Assert.DoesNotContain("line-1", request.PromptText); // engine cap still applies
        Assert.DoesNotContain("line-0", request.PromptText);
    }

    // --- Wave A (FIX-CADENCE-SPEC D1/Seam 2): diagnostic copy + outcome next-due ---

    [Fact]
    public async Task NotDueAfterSeek_CarriesSeekDiagnosticThroughEngine()
    {
        // D1: the seek event must survive the engine onto the decision — a seek tick IS
        // NotDue by construction (the reset re-pushes nextDue), and WatchCoordinator logs
        // from the diagnostic, not the reason.
        var fixture = new Fixture();
        fixture.MakeDue(); // anchors at (0, T0), clock now T0+91

        ReactionDecision decision = await fixture.Engine.DecideAsync(
            Ambient(TestData.Window((61, 70, "dialog")), positionSeconds: 600), CancellationToken.None);

        Assert.Equal(ReactionSkipReason.NotDue, decision.SkipReason);
        Assert.NotNull(decision.Diagnostic);
        Assert.True(decision.Diagnostic!.SeekReset);
        Assert.Equal(600d, decision.Diagnostic.SeekDeltaPositionSeconds, 3);
        Assert.Equal(91d, decision.Diagnostic.SeekElapsedSeconds, 3);
        Assert.Equal(509d, decision.Diagnostic.SeekDriftSeconds, 3); // 600 − 91
    }

    [Fact]
    public async Task BuiltRequest_CarriesCadenceDiagnostic_WhenVerdictHasOne()
    {
        // The copy-through seam: an Allowed verdict that carries a diagnostic lands on the
        // BUILT decision (the shipped CadencePolicy never produces one — Allow() is null —
        // so this pins the engine's plumbing with a stub verdict).
        var diagnostic = new CadenceDiagnostic(
            SeekReset: true, SeekDriftSeconds: 7, SeekDeltaPositionSeconds: 12,
            SeekElapsedSeconds: 5, QuietLineCount: 0, QuietNearestOffsetSeconds: null);
        var fixture = new Fixture(policy: new StubCadencePolicy(
            new CadenceVerdict(true, ReactionSkipReason.None, diagnostic)));

        ReactionDecision decision = await fixture.Engine.DecideAsync(
            Ambient(TestData.Window((61, 70, "dialog"))), CancellationToken.None);

        Assert.True(decision.IsReaction);
        Assert.Same(diagnostic, decision.Diagnostic);
    }

    [Fact]
    public async Task EngineOriginSkips_CarryNoDiagnostic()
    {
        // Paused returns BEFORE cadence evaluates; BlockedContent runs after an Allowed
        // (null-diagnostic) verdict — both must stay null so the logger never invents
        // numbers for a non-cadence skip.
        var fixture = new Fixture();

        ReactionDecision paused = await fixture.Engine.DecideAsync(new ReactionInput
        {
            Signal = TestData.Signal(PlaybackState.Paused),
            Trigger = TriggerKind.AmbientTick,
        }, CancellationToken.None);
        Assert.Equal(ReactionSkipReason.Paused, paused.SkipReason);
        Assert.Null(paused.Diagnostic);

        var filtered = new Fixture(filter: new FilterOptions { BlockedWords = new[] { "forbidden" } });
        filtered.MakeDue();
        ReactionDecision blocked = await filtered.Engine.DecideAsync(
            Ambient(TestData.Window((61, 70, "a forbidden word"))), CancellationToken.None);
        Assert.Equal(ReactionSkipReason.BlockedContent, blocked.SkipReason);
        Assert.Null(blocked.Diagnostic);
    }

    [Fact]
    public async Task RecordOutcome_ReturnsNextDue_JitteredOnSuccess_ExactIntervalOnFailure()
    {
        // Seam 2: the returned next-due feeds the operator attempt log. With draw −30 a
        // SUCCESS lands at now+60 (jittered) while a FAILURE lands at exactly now+90
        // (one full Interval, no jitter reduction) — the values are distinguishable.
        var fixture = new Fixture(random: new FixedRandom(-30));
        fixture.Log.TryBeginSession(TestData.Session(), T0);
        fixture.MakeDue(); // clock at T0+91

        ReactionDecision first = await fixture.Engine.DecideAsync(
            Ambient(TestData.Window((61, 70, "dialog")), positionSeconds: 91), CancellationToken.None);
        DateTimeOffset successNextDue = fixture.Engine.RecordOutcome(first.Request!, new ReactionOutcome
        {
            RequestId = first.Request!.RequestId,
            State = ReactionTurnState.Completed,
            AssistantText = "spoken",
        });
        Assert.Equal(fixture.Clock.UtcNow + TimeSpan.FromSeconds(60), successNextDue);

        // Next due is T0+151: advance there, build again, fail the turn. The window sits
        // fully BEHIND the 15 s quiet window (end 135 < position−15) so DialogQuiet can't
        // mask the assertion.
        fixture.Clock.AdvanceSeconds(60);
        ReactionDecision second = await fixture.Engine.DecideAsync(
            Ambient(TestData.Window((125, 135, "dialog")), positionSeconds: 151), CancellationToken.None);
        Assert.True(second.IsReaction);
        DateTimeOffset failureNextDue = fixture.Engine.RecordOutcome(second.Request!, new ReactionOutcome
        {
            RequestId = second.Request!.RequestId,
            State = ReactionTurnState.Busy,
            ErrorCode = "DEVICE_BUSY",
        });
        Assert.Equal(fixture.Clock.UtcNow + TimeSpan.FromSeconds(90), failureNextDue);
    }

    /// <summary>Cadence stub: hands the engine a fixed verdict (diagnostic plumbing pin).</summary>
    private sealed class StubCadencePolicy : ICadencePolicy
    {
        private readonly CadenceVerdict _verdict;

        public StubCadencePolicy(CadenceVerdict verdict) => _verdict = verdict;

        public CadenceVerdict Evaluate(PlaybackSignal signal, DialogWindow? window, DateTimeOffset now) => _verdict;

        public DateTimeOffset RecordAttempt(DateTimeOffset now, bool success) => now + TimeSpan.FromSeconds(90);

        public void OnResume(DateTimeOffset now, TimeSpan position)
        {
            // Fixed-verdict stub: there is no cadence state to restart.
        }
    }

    /// <summary>Reactions carry Genre (oldest) → Mood → Moment (newest) so the last-two ban is observable.</summary>
    private static ReactionAngle AngleFor(int reactionIndex)
        => reactionIndex switch
        {
            0 => ReactionAngle.Genre,
            1 => ReactionAngle.Mood,
            _ => ReactionAngle.Moment,
        };
}
