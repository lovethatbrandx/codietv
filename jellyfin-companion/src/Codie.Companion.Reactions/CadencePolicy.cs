namespace Codie.Companion.Reactions;

public sealed class CadencePolicy : ICadencePolicy
{
    private readonly CadenceOptions _options;
    private readonly IRandomSource _random;

    // Single lock over all mutable state: ambient Evaluate ticks (cadence loop) run
    // concurrently with RecordAttempt from sink-completion tasks (RecordOutcome) —
    // Queue<T> is not safe for concurrent Enqueue/Peek/Dequeue.
    private readonly object _sync = new();
    private readonly Queue<DateTimeOffset> _attempts = new();

    private DateTimeOffset? _nextDue;
    private string? _sessionId;
    private PlaybackState? _lastState;
    private TimeSpan? _lastPosition;
    private DateTimeOffset? _lastPositionAt;

    public CadencePolicy(CadenceOptions? options = null, IRandomSource? random = null)
    {
        _options = options ?? CadenceOptions.Default;
        _random = random ?? SystemRandomSource.Instance;
    }

    public CadenceVerdict Evaluate(PlaybackSignal signal, DialogWindow? window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(signal);
        lock (_sync)
        {
            return EvaluateLocked(signal, window, now);
        }
    }

    public void RecordAttempt(DateTimeOffset now, bool success)
    {
        lock (_sync)
        {
            PruneAttempts(now);
            _attempts.Enqueue(now);

            // Failure: one full cooldown (trigger.mjs — the cooldown gate advances on failure).
            // Success: the normal jittered interval.
            _nextDue = success ? now + DrawInterval() : now + _options.Interval;
        }
    }

    private CadenceVerdict EvaluateLocked(PlaybackSignal signal, DialogWindow? window, DateTimeOffset now)
    {
        bool scheduleReset = false;
        if (_sessionId is null || !string.Equals(_sessionId, signal.SessionId, StringComparison.Ordinal))
        {
            // New session: first tick never reacts immediately — start a fresh interval.
            _sessionId = signal.SessionId;
            _lastState = null;
            _lastPosition = null;
            _lastPositionAt = null;
            Schedule(now);
            scheduleReset = true;
        }

        if (signal.State == PlaybackState.Paused)
        {
            _lastState = PlaybackState.Paused;
            return CadenceVerdict.Skip(ReactionSkipReason.Paused);
        }

        if (signal.State == PlaybackState.Stopped)
        {
            _lastState = PlaybackState.Stopped;
            return CadenceVerdict.Skip(ReactionSkipReason.Stopped);
        }

        // Resume from pause: reactions resume with a fresh interval (F15).
        if (_lastState == PlaybackState.Paused)
        {
            Schedule(now);
            scheduleReset = true;
        }

        // Seek (position jump vs wall clock): reset cadence (F15).
        if (!scheduleReset
            && _lastState == PlaybackState.Playing
            && _lastPosition is TimeSpan lastPos
            && _lastPositionAt is DateTimeOffset lastAt)
        {
            double drift = (signal.Position - lastPos).TotalSeconds - (now - lastAt).TotalSeconds;
            if (Math.Abs(drift) >= _options.SeekTolerance.TotalSeconds)
            {
                Schedule(now);
            }
        }

        _lastState = PlaybackState.Playing;
        _lastPosition = signal.Position;
        _lastPositionAt = now;

        PruneAttempts(now);
        if (_attempts.Count >= Math.Max(1, _options.MaxReactionsPerHour))
        {
            return CadenceVerdict.Skip(ReactionSkipReason.HourCapReached);
        }

        // Schedule returns the due time, so the null case and the compare are one statement
        // (the old `_nextDue ?? now + DrawInterval()` fallback was unreachable).
        if (now < (_nextDue ?? Schedule(now)))
        {
            return CadenceVerdict.Skip(ReactionSkipReason.NotDue);
        }

        if (_options.SkipWhenDialogRecent && window is not null && HasQuietWindowDialog(window, signal.Position))
        {
            return CadenceVerdict.Skip(ReactionSkipReason.DialogQuiet);
        }

        return CadenceVerdict.Allow();
    }

    private bool HasQuietWindowDialog(DialogWindow window, TimeSpan position)
    {
        TimeSpan quiet = _options.DialogQuietWindow;
        TimeSpan from = position - quiet;
        TimeSpan to = position + quiet;
        foreach (DialogLine line in window.Lines)
        {
            if (line.Start <= to && line.End >= from)
            {
                return true;
            }
        }

        return false;
    }

    private DateTimeOffset Schedule(DateTimeOffset now)
    {
        _nextDue = now + DrawInterval();
        return _nextDue.Value;
    }

    private TimeSpan DrawInterval()
    {
        int jitterSeconds = (int)_options.Jitter.TotalSeconds;
        int jitter = jitterSeconds > 0
            ? _random.Next(-jitterSeconds, jitterSeconds + 1)
            : 0;
        return _options.Interval + TimeSpan.FromSeconds(jitter);
    }

    private void PruneAttempts(DateTimeOffset now)
    {
        DateTimeOffset cutoff = now - TimeSpan.FromHours(1);
        while (_attempts.Count > 0 && _attempts.Peek() < cutoff)
        {
            _attempts.Dequeue();
        }
    }
}
