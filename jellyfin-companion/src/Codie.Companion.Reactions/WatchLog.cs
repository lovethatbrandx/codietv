namespace Codie.Companion.Reactions;

public sealed class WatchLog : IWatchLog
{
    private readonly WatchLogOptions _options;

    // Single lock over ALL mutations and reads: recall tools (executor-WS thread) read while
    // cadence/playback-event threads write — List<T> is not safe for Insert vs ToList races.
    private readonly object _sync = new();

    // All buffers are newest-first (index 0 = newest); the oldest entry is the last element.
    private readonly List<WatchMoment> _moments = new();
    private readonly List<WatchDialogEntry> _dialog = new();
    private readonly List<WatchPositionEntry> _positions = new();

    private WatchSessionInfo? _active;
    private WatchSnapshot? _snapshot;
    private PendingStop? _pendingStop;
    private WatchPositionEntry? _lastPosition;

    private sealed record PendingStop(string SeriesKey, string UserId, DateTimeOffset Deadline);

    public WatchLog(WatchLogOptions? options = null)
    {
        _options = options ?? WatchLogOptions.Default;
    }

    public bool TryBeginSession(WatchSessionInfo session, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sync)
        {
            ExpireHold(now);

            if (_active is not null)
            {
                if (!string.Equals(_active.SessionId, session.SessionId, StringComparison.Ordinal))
                {
                    return false; // first-wins: the owning session keeps the log (Q5)
                }

                _active = session; // same session, next item (autoplay within one session)
                _snapshot = BuildSnapshot(session, _snapshot?.Position);
                return true;
            }

            bool resume = false;
            if (_pendingStop is not null)
            {
                resume = session.Item.SeriesKey is not null
                    && string.Equals(session.Item.SeriesKey, _pendingStop.SeriesKey, StringComparison.Ordinal)
                    && string.Equals(session.UserId, _pendingStop.UserId, StringComparison.Ordinal);
                _pendingStop = null;
            }

            if (!resume)
            {
                ClearEntries();
            }

            _active = session;
            _snapshot = BuildSnapshot(session, resume ? _snapshot?.Position : null);
            return true;
        }
    }

    public void EndSession(DateTimeOffset now)
    {
        lock (_sync)
        {
            if (_active is null)
            {
                return;
            }

            string? seriesKey = _active.Item.SeriesKey;
            string userId = _active.UserId;
            _active = null;

            if (seriesKey is null)
            {
                ClearAll(); // movie stop: no autoplay-next continuity — clear immediately (Q5)
                return;
            }

            _pendingStop = new PendingStop(seriesKey, userId, now + TimeSpan.FromSeconds(_options.HoldSeconds));
        }
    }

    public void RecordPosition(TimeSpan position, DateTimeOffset now)
    {
        lock (_sync)
        {
            if (_active is null)
            {
                return;
            }

            bool jumped = false;
            if (_lastPosition is not null)
            {
                double wall = (now - _lastPosition.Timestamp).TotalSeconds;
                double moved = (position - _lastPosition.Position).TotalSeconds;
                jumped = Math.Abs(moved - wall) >= _options.SeekJumpSeconds;
            }

            var entry = new WatchPositionEntry
            {
                Timestamp = now,
                Position = position,
                ItemId = _active.Item.Id,
                PositionJumped = jumped,
            };
            _positions.Insert(0, entry);
            _lastPosition = entry;
            PrunePositions(now);
            if (_snapshot is not null)
            {
                _snapshot = _snapshot with { Position = position };
            }

            if (jumped)
            {
                // F4: moments originate from reactions and position jumps.
                _moments.Insert(0, new WatchMoment
                {
                    Timestamp = now,
                    Position = position,
                    ItemId = entry.ItemId,
                    Kind = WatchMomentKind.Seek,
                });
                EnforceMomentBounds();
            }
        }
    }

    public void RecordDialog(DialogWindow window, TimeSpan position, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);
        lock (_sync)
        {
            if (_active is null || window.Lines.Count == 0)
            {
                return;
            }

            _dialog.Insert(0, new WatchDialogEntry
            {
                Timestamp = now,
                Position = position,
                ItemId = _active.Item.Id,
                Lines = window.Lines.ToList(),
            });

            DateTimeOffset cutoff = now - TimeSpan.FromSeconds(_options.LookbackSeconds);
            while (_dialog.Count > 0 && _dialog[^1].Timestamp < cutoff)
            {
                _dialog.RemoveAt(_dialog.Count - 1);
            }

            while (_dialog.Count > _options.MaxEntries)
            {
                _dialog.RemoveAt(_dialog.Count - 1);
            }

            int total = _dialog.Sum(EntryChars);
            while (total > _options.MaxChars && _dialog.Count > 1)
            {
                total -= EntryChars(_dialog[^1]);
                _dialog.RemoveAt(_dialog.Count - 1);
            }
        }
    }

    public void RecordMoment(DateTimeOffset timestamp, TimeSpan position, string? codieLine, ReactionAngle? angle, IReadOnlyList<DialogLine> nearbyDialog)
    {
        lock (_sync)
        {
            if (_active is null)
            {
                return;
            }

            _moments.Insert(0, new WatchMoment
            {
                Timestamp = timestamp,
                Position = position,
                CodieLine = codieLine,
                Angle = angle,
                Dialog = nearbyDialog ?? Array.Empty<DialogLine>(),
                ItemId = _active.Item.Id,
                Kind = WatchMomentKind.Reaction,
            });
            EnforceMomentBounds();
        }
    }

    public WatchSnapshot? GetSnapshot(DateTimeOffset now)
    {
        lock (_sync)
        {
            ExpireHold(now);
            return _snapshot;
        }
    }

    public IReadOnlyList<WatchMoment> LatestMoments(int count)
    {
        lock (_sync)
        {
            return _moments.Take(Math.Max(0, count)).ToList();
        }
    }

    public IReadOnlyList<WatchMoment> LatestReactions(int count)
    {
        lock (_sync)
        {
            return _moments
                .Where(m => m.Kind == WatchMomentKind.Reaction)
                .Take(Math.Max(0, count))
                .ToList();
        }
    }

    public IReadOnlyList<WatchMoment> RecentMoments(TimeSpan lookback, DateTimeOffset now)
    {
        lock (_sync)
        {
            ExpireHold(now);
            DateTimeOffset cutoff = now - lookback;
            return _moments.Where(m => m.Timestamp >= cutoff).ToList();
        }
    }

    public IReadOnlyList<WatchDialogEntry> RecentDialog(TimeSpan lookback, DateTimeOffset now)
    {
        lock (_sync)
        {
            ExpireHold(now);
            DateTimeOffset cutoff = now - lookback;
            return _dialog.Where(d => d.Timestamp >= cutoff).ToList();
        }
    }

    public IReadOnlyList<WatchPositionEntry> RecentPositions(TimeSpan lookback, DateTimeOffset now)
    {
        lock (_sync)
        {
            ExpireHold(now);
            DateTimeOffset cutoff = now - lookback;
            return _positions.Where(p => p.Timestamp >= cutoff).ToList();
        }
    }

    private void EnforceMomentBounds()
    {
        while (_moments.Count > _options.MaxEntries)
        {
            if (!EvictOneMoment())
            {
                break;
            }
        }

        int total = _moments.Sum(MomentChars);
        while (total > _options.MaxChars && _moments.Count > 1)
        {
            // Seeks are zero-char (no line/dialog) — they never drive the char budget, so the
            // char bound only ever trims reactions (reserve keeps seeks out of this loop too).
            int? victim = OldestReactionIndex();
            if (victim is null)
            {
                break;
            }

            total -= MomentChars(_moments[victim.Value]);
            _moments.RemoveAt(victim.Value);
        }
    }

    /// <summary>
    /// Count-bound eviction: seek moments go first so a seek/trick-play storm cannot evict
    /// reaction moments (the last-5 quotes / angle blacklist would silently empty — F17).
    /// </summary>
    private bool EvictOneMoment()
    {
        int? victim = OldestSeekIndex() ?? OldestReactionIndex();
        if (victim is null)
        {
            return false;
        }

        _moments.RemoveAt(victim.Value);
        return true;
    }

    private int? OldestSeekIndex()
    {
        for (int i = _moments.Count - 1; i >= 0; i--)
        {
            if (_moments[i].Kind == WatchMomentKind.Seek)
            {
                return i;
            }
        }

        return null;
    }

    private int? OldestReactionIndex()
    {
        for (int i = _moments.Count - 1; i >= 0; i--)
        {
            if (_moments[i].Kind == WatchMomentKind.Reaction)
            {
                return i;
            }
        }

        return null;
    }

    private void PrunePositions(DateTimeOffset now)
    {
        DateTimeOffset cutoff = now - TimeSpan.FromSeconds(_options.LookbackSeconds);
        while (_positions.Count > 0 && _positions[^1].Timestamp < cutoff)
        {
            _positions.RemoveAt(_positions.Count - 1);
        }

        while (_positions.Count > _options.MaxEntries)
        {
            _positions.RemoveAt(_positions.Count - 1);
        }
    }

    private void ExpireHold(DateTimeOffset now)
    {
        if (_pendingStop is not null && now > _pendingStop.Deadline)
        {
            ClearAll();
        }
    }

    private void ClearEntries()
    {
        _moments.Clear();
        _dialog.Clear();
        _positions.Clear();
        _lastPosition = null;
    }

    private void ClearAll()
    {
        ClearEntries();
        _active = null;
        _snapshot = null;
        _pendingStop = null;
    }

    private static WatchSnapshot BuildSnapshot(WatchSessionInfo session, TimeSpan? position) => new()
    {
        SessionId = session.SessionId,
        UserId = session.UserId,
        UserName = session.UserName,
        Item = session.Item,
        Position = position,
    };

    private static int EntryChars(WatchDialogEntry entry)
        => entry.Lines.Sum(l => l.Text.Length);

    private static int MomentChars(WatchMoment moment)
        => (moment.CodieLine?.Length ?? 0) + moment.Dialog.Sum(l => l.Text.Length);
}
