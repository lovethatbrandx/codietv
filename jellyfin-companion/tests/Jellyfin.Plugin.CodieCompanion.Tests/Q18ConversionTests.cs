using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Reactions;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §0b Q18 mapping, pinned in PLUGIN tests: only SubtitleWindowStatus.Ok
/// becomes dialog; the four other statuses are frame-only, and the two FAILURE statuses
/// carry a logged warning (an empty window would mean NoDialog forever — one bad
/// extraction must not kill the whole movie).
/// </summary>
public class Q18ConversionTests
{
    private readonly RecordingCaptureLogger Log = new();

    private static SubtitleWindow Window(SubtitleWindowStatus status, string? detail = null) => new()
    {
        Status = status,
        Detail = detail,
        Lines = status == SubtitleWindowStatus.Ok
            ? new[] { new SubtitleLine { Start = TimeSpan.FromSeconds(1), End = TimeSpan.FromSeconds(2), Text = "hello" } }
            : Array.Empty<SubtitleLine>(),
    };

    [Fact]
    public void Ok_MapsToADialogWindow()
    {
        DialogWindow? result = ReactionSinkImpl.ToDialogWindow(Window(SubtitleWindowStatus.Ok), Log);

        Assert.NotNull(result);
        DialogLine line = Assert.Single(result!.Lines);
        Assert.Equal("hello", line.Text);
        Assert.Equal(TimeSpan.FromSeconds(1), line.Start);
    }

    [Fact]
    public void NoSubtitleFound_MapsToNull_FrameOnly_Silently()
    {
        Log.Warnings.Clear();

        Assert.Null(ReactionSinkImpl.ToDialogWindow(Window(SubtitleWindowStatus.NoSubtitleFound), Log));

        Assert.Empty(Log.Warnings); // subs-off users are not warned every tick
    }

    [Fact]
    public void BitmapSkipped_MapsToNull_FrameOnly_Silently()
    {
        Log.Warnings.Clear();

        Assert.Null(ReactionSinkImpl.ToDialogWindow(Window(SubtitleWindowStatus.BitmapSkipped), Log));

        Assert.Empty(Log.Warnings); // PGS/VobSub: skip is expected, not an error
    }

    [Fact]
    public void ExtractionFailed_MapsToNull_FrameOnly_WithWarning()
    {
        Log.Warnings.Clear();

        var result = ReactionSinkImpl.ToDialogWindow(Window(SubtitleWindowStatus.ExtractionFailed, "embedded subrip stream 2"), Log);

        Assert.Null(result);
        Assert.Single(Log.Warnings, w => w.Contains("ExtractionFailed") && w.Contains("frame-only"));
    }

    [Fact]
    public void ParseFailed_MapsToNull_FrameOnly_WithWarning()
    {
        Log.Warnings.Clear();

        var result = ReactionSinkImpl.ToDialogWindow(Window(SubtitleWindowStatus.ParseFailed, "external subrip /x/y.srt"), Log);

        Assert.Null(result);
        Assert.Single(Log.Warnings, w => w.Contains("ParseFailed") && w.Contains("frame-only"));
    }

    [Fact]
    public void NullWindow_MapsToNull_ContextOffIsFrameOnly()
    {
        Assert.Null(ReactionSinkImpl.ToDialogWindow(null, Log));
    }

    [Fact]
    public void BoundaryConversions_RoundTripBothDirections()
    {
        var grab = new Codie.Companion.Capture.FrameGrab
        {
            Jpeg = new byte[] { 1, 2, 3 },
            Width = 640,
            Height = 360,
            Position = TimeSpan.FromSeconds(42),
        };

        ReactionFrame frame = ReactionSinkImpl.ToReactionFrame(grab);
        Codie.Companion.Capture.FrameGrab back = ReactionSinkImpl.ToFrameGrab(frame);

        Assert.Same(grab.Jpeg, frame.Jpeg);
        Assert.Same(grab.Jpeg, back.Jpeg);
        Assert.Equal(grab.Position, back.Position);

        var window = new DialogWindow(new[] { new DialogLine { Start = TimeSpan.FromSeconds(1), End = TimeSpan.FromSeconds(2), Text = "hi" } });
        SubtitleWindow? subtitle = ReactionSinkImpl.ToSubtitleWindow(window);
        Assert.NotNull(subtitle);
        Assert.Equal(SubtitleWindowStatus.Ok, subtitle!.Status);
        Assert.Equal("hi", Assert.Single(subtitle.Lines).Text);

        Assert.Null(ReactionSinkImpl.ToSubtitleWindow(null));
    }
}
