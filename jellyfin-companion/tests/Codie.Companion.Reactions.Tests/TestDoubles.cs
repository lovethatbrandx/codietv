using Codie.Companion.Reactions;

namespace Codie.Companion.Reactions.Tests;

public sealed class TestClock : IClock
{
    public TestClock(DateTimeOffset? start = null)
    {
        UtcNow = start ?? new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    }

    public DateTimeOffset UtcNow { get; set; }

    public void Advance(TimeSpan by) => UtcNow += by;

    public void AdvanceSeconds(double seconds) => UtcNow += TimeSpan.FromSeconds(seconds);
}

/// <summary>Seeded PRNG for deterministic jitter/angle assertions.</summary>
public sealed class SeededRandom : IRandomSource
{
    private readonly Random _random;

    public SeededRandom(int seed) => _random = new Random(seed);

    public int Next(int minInclusive, int maxExclusive) => _random.Next(minInclusive, maxExclusive);
}

/// <summary>Returns a fixed draw and records the requested range (pins jitter bounds exactly).</summary>
public sealed class FixedRandom : IRandomSource
{
    private readonly int _value;

    public FixedRandom(int value) => _value = value;

    public List<(int Min, int MaxExclusive)> Calls { get; } = new();

    public int Next(int minInclusive, int maxExclusive)
    {
        Calls.Add((minInclusive, maxExclusive));
        return Math.Clamp(_value, minInclusive, maxExclusive - 1);
    }
}

public sealed class FakeDeviceGate : IDeviceGate
{
    public DeviceGateVerdict Verdict { get; set; } = DeviceGateVerdict.Available;

    public int CallCount { get; private set; }

    public Task<DeviceGateVerdict> EvaluateAsync(CancellationToken cancellationToken)
    {
        CallCount++;
        return Task.FromResult(Verdict);
    }
}

public sealed class FakeFrameSource : IReactionFrameSource
{
    public int CallCount { get; private set; }

    public TimeSpan? LastPosition { get; private set; }

    public Exception? ThrowOnExtract { get; set; }

    public Task<ReactionFrame> ExtractAsync(TimeSpan position, CancellationToken cancellationToken)
    {
        CallCount++;
        LastPosition = position;
        if (ThrowOnExtract is not null)
        {
            throw ThrowOnExtract;
        }

        return Task.FromResult(new ReactionFrame
        {
            Jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 },
            Width = 640,
            Height = 360,
            Position = position,
        });
    }
}

public sealed class FakeReactionSink : IReactionSink
{
    public List<ReactionRequest> Requests { get; } = new();

    public ReactionOutcome? NextOutcome { get; set; }

    public Task<ReactionOutcome> SubmitAsync(ReactionRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        ReactionOutcome outcome = NextOutcome ?? new ReactionOutcome
        {
            RequestId = request.RequestId,
            State = ReactionTurnState.Completed,
            AssistantText = "neat",
        };
        return Task.FromResult(outcome with { RequestId = request.RequestId });
    }
}

internal static class TestData
{
    public static MediaItemInfo Item(
        string id = "item-1",
        string title = "Blade Runner",
        string? seriesKey = null,
        string? seriesTitle = null,
        int? season = null,
        int? episode = null,
        int? year = 1982)
        => new()
        {
            Id = id,
            Title = title,
            SeriesKey = seriesKey,
            SeriesTitle = seriesTitle,
            Season = season,
            Episode = episode,
            Year = year,
        };

    public static PlaybackSignal Signal(
        PlaybackState state = PlaybackState.Playing,
        string sessionId = "session-1",
        string userId = "user-1",
        string? userName = null,
        MediaItemInfo? item = null,
        double positionSeconds = 0)
        => new()
        {
            SessionId = sessionId,
            UserId = userId,
            UserName = userName,
            Item = item ?? Item(),
            Position = TimeSpan.FromSeconds(positionSeconds),
            State = state,
        };

    public static DialogWindow Window(params (double Start, double End, string Text)[] lines)
        => new(lines.Select(l => new DialogLine
        {
            Start = TimeSpan.FromSeconds(l.Start),
            End = TimeSpan.FromSeconds(l.End),
            Text = l.Text,
        }).ToList());

    /// <summary>A window whose single line straddles the position — inside any sane quiet window.</summary>
    public static DialogWindow QuietAt(double positionSeconds)
        => Window((positionSeconds - 10, positionSeconds + 2, "quiet dialog"));

    public static WatchSessionInfo Session(
        string sessionId = "session-1",
        string userId = "user-1",
        string? userName = null,
        MediaItemInfo? item = null)
        => new()
        {
            SessionId = sessionId,
            UserId = userId,
            UserName = userName,
            Item = item ?? Item(),
        };
}
