using Codie.Companion.Core.Playback;
using Codie.Companion.Core.Status;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §0b TestReaction: immediate rejection = non-2xx { errKind } (never a
/// 200-with-error that would hang the UI's pending state); acceptance reports
/// <c>lastTest: pending</c> synchronously and lands the terminal state asynchronously.
/// </summary>
public class TestReactionTests
{
    private static void RespondWithTurn(CoordinatorWorld world)
    {
        world.Http
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("POST", "/data/user/chat/turns", "{\"success\":true,\"data\":{\"turn_id\":\"t-1\",\"state\":\"queued\"}}")
            .Respond("GET", "/data/user/chat/turns/t-1", "{\"success\":true,\"data\":{\"turn_id\":\"t-1\",\"state\":\"completed\",\"assistant_text\":\"hello from codie\"}}");
    }

    private static void MakeReachable(CoordinatorWorld world)
    {
        world.Status.ReportReachability(true);
        world.Status.ReportPairing(true, null, "ok", null);
    }

    [Fact]
    public async Task NotPaired_RejectedImmediately_WithErrKindOther()
    {
        using CoordinatorWorld world = new();

        WatchCoordinator.TestVerdict verdict = await world.Coordinator
            .StartTestReactionAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.False(verdict.Accepted);
        Assert.Equal("other", verdict.ErrKind);
        Assert.Null(world.Status.Snapshot().LastTest); // nothing pending was ever recorded
    }

    [Fact]
    public async Task Unreachable_RejectedImmediately_WithErrKindNetwork()
    {
        using CoordinatorWorld world = new(paired: true);
        world.Status.ReportReachability(false);
        world.Status.ReportPairing(true, null, "ok", null);

        WatchCoordinator.TestVerdict verdict = await world.Coordinator
            .StartTestReactionAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.False(verdict.Accepted);
        Assert.Equal("network", verdict.ErrKind);
    }

    [Fact]
    public async Task FirmwareGated_RejectedImmediately()
    {
        using CoordinatorWorld world = new(paired: true);
        world.Status.ReportReachability(true);
        world.Status.ReportPairing(true, null, "firmware-too-old", null);

        WatchCoordinator.TestVerdict verdict = await world.Coordinator
            .StartTestReactionAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.False(verdict.Accepted);
        Assert.Equal("other", verdict.ErrKind);
    }

    [Fact]
    public async Task AcceptedWithoutPlayback_ReportsPending_ThenLandsSuccess()
    {
        using CoordinatorWorld world = new(paired: true);
        MakeReachable(world);
        RespondWithTurn(world);

        WatchCoordinator.TestVerdict verdict = await world.Coordinator
            .StartTestReactionAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.True(verdict.Accepted);
        Assert.Null(verdict.ErrKind);
        Assert.Equal("pending", world.Status.Snapshot().LastTest?.State);

        await CoordinatorWorld.EventuallyAsync(() => world.Status.Snapshot().LastTest?.State == "success");
        Assert.Equal("hello from codie", world.Status.Snapshot().LastTest?.Text);
    }

    [Fact]
    public async Task AcceptedWithPlayback_TakesAFrame_AndLandsSuccess()
    {
        using CoordinatorWorld world = new(paired: true, configure: cfg =>
        {
            cfg.AmbientIntervalSeconds = 600; // keep ambient out of the way
        });
        MakeReachable(world);
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        int framesBefore = world.Frames.ExtractCount;
        WatchCoordinator.TestVerdict verdict = await world.Coordinator
            .StartTestReactionAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.True(verdict.Accepted);
        Assert.Equal(framesBefore + 1, world.Frames.ExtractCount); // the diagnostic grabbed its own frame

        await CoordinatorWorld.EventuallyAsync(() => world.Status.Snapshot().LastTest?.State == "success");
        Assert.Equal("done", world.Status.Snapshot().LastReaction?.TurnState);
        Assert.Equal("test-line", world.Status.Snapshot().LastReaction?.Text);
    }

    [Fact]
    public async Task TextDiagnostic_SendsTheExactJellyfinSentence()
    {
        // PLEX-ARCHITECTURE §3.2: the coordinator takes the prompt as a REQUIRED ctor
        // param (no host-branded string in Core) and the plugin injects the byte-identical
        // pre-extraction sentence — pinned here end-to-end, from the Registrator constant
        // to the actual chat-turn request body.
        using CoordinatorWorld world = new(paired: true);
        MakeReachable(world);
        RespondWithTurn(world);

        WatchCoordinator.TestVerdict verdict = await world.Coordinator
            .StartTestReactionAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.True(verdict.Accepted);
        await CoordinatorWorld.EventuallyAsync(() => world.Status.Snapshot().LastTest?.State == "success");

        Assert.Equal(
            "Test message from your Jellyfin server: reply with one short sentence confirming you received this.",
            Registrator.DiagnosticPrompt);

        (string Method, string Uri, string Body) turn = Assert.Single(
            world.Http.Requests,
            r => r.Method == "POST" && r.Uri.Contains("/data/user/chat/turns", StringComparison.Ordinal));
        Assert.Contains(Registrator.DiagnosticPrompt, turn.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EngineSkip_IsRejectedWithTheMappedErrKind()
    {
        using CoordinatorWorld world = new(paired: true, configure: cfg =>
        {
            cfg.AmbientIntervalSeconds = 600;
            cfg.IncludeSubtitleContext = true;
            cfg.BlockedWords = "talking";
        });
        MakeReachable(world);
        world.Subtitles.Window = new Codie.Companion.Capture.Subtitles.SubtitleWindow
        {
            Status = Codie.Companion.Capture.Subtitles.SubtitleWindowStatus.Ok,
            Lines = new[]
            {
                new Codie.Companion.Capture.Subtitles.SubtitleLine
                {
                    Start = TimeSpan.FromMinutes(9),
                    End = TimeSpan.FromMinutes(11),
                    Text = "talking over this",
                },
            },
        };
        world.StartSession("s1", TimeSpan.FromMinutes(10));

        // Filter runs before the gate and the grab: BlockedContent rejects immediately
        // with errKind "other" (§0b vocabulary) and no frame is ever extracted.
        WatchCoordinator.TestVerdict verdict = await world.Coordinator
            .StartTestReactionAsync(world.Clock.UtcNow, CancellationToken.None);

        Assert.False(verdict.Accepted);
        Assert.Equal("other", verdict.ErrKind);
        Assert.Equal("failed", world.Status.Snapshot().LastTest?.State);
        Assert.Equal(0, world.Frames.ExtractCount);
    }
}
