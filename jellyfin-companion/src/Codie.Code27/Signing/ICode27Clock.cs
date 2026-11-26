using System.Diagnostics;

namespace Codie.Code27.Signing;

/// <summary>Injectable clock so signing timestamps are deterministic under test.</summary>
public interface ICode27Clock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemCode27Clock : ICode27Clock
{
    public static readonly SystemCode27Clock Instance = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>
/// Monotonic time for liveness windows: immune to NTP/wall-clock steps (the class of bug
/// the wall-clock deadline in WaitForTurnAsync already had). Production is Stopwatch-based;
/// tests inject a deterministic channel.
/// </summary>
public interface IMonotonicClock
{
    long Timestamp { get; }

    TimeSpan Elapsed(long sinceTimestamp);
}

public sealed class StopwatchMonotonicClock : IMonotonicClock
{
    public static readonly StopwatchMonotonicClock Instance = new();

    public long Timestamp => Stopwatch.GetTimestamp();

    public TimeSpan Elapsed(long sinceTimestamp) => Stopwatch.GetElapsedTime(sinceTimestamp);
}
