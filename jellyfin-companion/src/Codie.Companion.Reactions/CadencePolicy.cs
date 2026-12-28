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

    public DateTimeOffset RecordAttempt(DateTimeOffset now, bool success)
    {
        lock (_sync)
        {
            PruneAttempts(now);
            _attempts.Enqueue(now);

            // Failure: one full cooldown (trigger.mjs — the cooldown gate advances on failure).
            // Success: the normal jittered interval.
            _nextDue = success ? now + DrawInterval() : now + _options.Interval;
            return _nextDue.Value;
        }
    }

    public void OnResume(DateTimeOffset now, TimeSpan position)
    {
        lock (_sync)
        {
            // Resume seam (bounce round 1): a fresh interval from the resume tick, and
            // the anchor means "last observed position change" from HERE — the first
            // post-resume drift is ≈0, so no phantom seek line appears at resume either.
            Schedule(now);
            _lastPosition = position;
            _lastPositionAt = now;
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

        // D2: the anchor means "last observed position CHANGE" — a null anchor (first tick
        // after a session reset) initializes without checking, and a Δpos of 0 skips the
        // check WITHOUT touching the anchor (this kills both the same-position-every-10s
        // client fake-seek and the slow-tick static-position false seek).
        bool positionChanged = _lastPosition is null || _lastPosition != signal.Position;
        CadenceDiagnostic? diagnostic = null;
        if (!scheduleReset
            && positionChanged
            && _lastState == PlaybackState.Playing
            && _lastPosition is TimeSpan lastPos
            && _lastPositionAt is DateTimeOffset lastAt)
        {
            double deltaSeconds = (signal.Position - lastPos).TotalSeconds;
            double elapsedSeconds = (now - lastAt).TotalSeconds;
            double drift = deltaSeconds - elapsedSeconds;
            if (Math.Abs(drift) >= _options.SeekTolerance.TotalSeconds)
            {
                Schedule(now);
                diagnostic = new CadenceDiagnostic(
                    SeekReset: true,
                    SeekDriftSeconds: drift,
                    SeekDeltaPositionSeconds: deltaSeconds,
                    SeekElapsedSeconds: elapsedSeconds,
                    QuietLineCount: 0,
                    QuietNearestOffsetSeconds: null);
            }
        }

        _lastState = PlaybackState.Playing;

        // Anchor rules: a scheduleReset re-anchors unconditionally (session reset already
        // nulled it; resume-from-pause must not measure drift ACROSS the pause), a changed
        // position re-anchors, an unchanged position leaves the anchor untouched.
        if (scheduleReset || positionChanged)
        {
            _lastPosition = signal.Position;
            _lastPositionAt = now;
        }

        PruneAttempts(now);
        if (_attempts.Count >= Math.Max(1, _options.MaxReactionsPerHour))
        {
            return SkipWith(ReactionSkipReason.HourCapReached, diagnostic);
        }

        // Schedule returns the due time, so the null case and the compare are one statement
        // (the old `_nextDue ?? now + DrawInterval()` fallback was unreachable).
        if (now < (_nextDue ?? Schedule(now)))
        {
            return SkipWith(ReactionSkipReason.NotDue, diagnostic);
        }

        if (_options.SkipWhenDialogRecent && window is not null)
        {
            QuietWindowHit? quiet = FindQuietWindowDialog(window, signal.Position);
            if (quiet is not null)
            {
                return CadenceVerdict.Skip(
                    ReactionSkipReason.DialogQuiet,
                    new CadenceDiagnostic(
                        SeekReset: false,
                        SeekDriftSeconds: 0,
                        SeekDeltaPositionSeconds: 0,
                        SeekElapsedSeconds: 0,
                        QuietLineCount: quiet.Value.LineCount,
                        QuietNearestOffsetSeconds: quiet.Value.NearestOffsetSeconds));
            }
        }

        return CadenceVerdict.Allow();
    }

    private static CadenceVerdict SkipWith(ReactionSkipReason reason, CadenceDiagnostic? diagnostic)
        => diagnostic is null ? CadenceVerdict.Skip(reason) : CadenceVerdict.Skip(reason, diagnostic);

    /// <summary>D1 quiet context: the count of lines inside the quiet window plus the
    /// signed offset (seconds, position-relative) of the line nearest the position —
    /// positive ahead, negative behind, 0 when the position sits inside a line. Null when
    /// no line falls in the window (the skip never fires then).</summary>
    private QuietWindowHit? FindQuietWindowDialog(DialogWindow window, TimeSpan position)
    {
        TimeSpan quiet = _options.DialogQuietWindow;
        TimeSpan from = position - quiet;
        TimeSpan to = position + quiet;
        int count = 0;
        double nearest = 0;
        double nearestAbs = double.MaxValue;
        foreach (DialogLine line in window.Lines)
        {
            if (line.Start <= to && line.End >= from)
            {
                double offset = line.Start > position
                    ? (line.Start - position).TotalSeconds
                    : line.End < position
                        ? (line.End - position).TotalSeconds
                        : 0;
                count++;
                if (Math.Abs(offset) < nearestAbs)
                {
                    nearest = offset;
                    nearestAbs = Math.Abs(offset);
                }
            }
        }

        return count > 0 ? new QuietWindowHit(count, nearest) : null;
    }

    private readonly record struct QuietWindowHit(int LineCount, double NearestOffsetSeconds);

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
