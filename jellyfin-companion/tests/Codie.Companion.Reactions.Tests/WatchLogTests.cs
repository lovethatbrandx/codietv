using System.Collections.Concurrent;
using Codie.Companion.Reactions;
using Xunit;

namespace Codie.Companion.Reactions.Tests;

public class WatchLogTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static MediaItemInfo Series(string seriesKey, string id = "ep-1", string title = "Pilot")
        => TestData.Item(id: id, title: title, seriesKey: seriesKey, seriesTitle: seriesKey, season: 1, episode: 1);

    private static MediaItemInfo Movie(string id = "movie-1")
        => TestData.Item(id: id);

    private static void AddMoment(WatchLog log, string line, double atSeconds = 0, TimeSpan? position = null)
        => log.RecordMoment(T0 + TimeSpan.FromSeconds(atSeconds), position ?? TimeSpan.FromSeconds(atSeconds), line, ReactionAngle.Moment, Array.Empty<DialogLine>());

    [Fact]
    public void FirstSessionWins_ConcurrentSessionRejected()
    {
        var log = new WatchLog();

        Assert.True(log.TryBeginSession(TestData.Session(sessionId: "s1"), T0));
        Assert.False(log.TryBeginSession(TestData.Session(sessionId: "s2", userId: "user-2"), T0));

        Assert.Equal("s1", log.GetSnapshot(T0)!.SessionId);
    }

    [Fact]
    public void SameSessionRebegin_KeepsEntries()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(), T0);
        AddMoment(log, "hello");

        Assert.True(log.TryBeginSession(TestData.Session(item: Movie("movie-2")), T0 + TimeSpan.FromSeconds(10)));

        Assert.Equal("hello", log.LatestMoments(10).Single().CodieLine);
    }

    [Fact]
    public void SeriesStop_Within15s_HoldsEntriesAndTagsPerItem()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(item: Series("show-a", id: "ep-1", title: "Pilot")), T0);
        AddMoment(log, "reaction to ep1");
        log.EndSession(T0 + TimeSpan.FromSeconds(5));

        bool resumed = log.TryBeginSession(
            TestData.Session(item: Series("show-a", id: "ep-2", title: "Next")), T0 + TimeSpan.FromSeconds(10));

        Assert.True(resumed);
        WatchMoment moment = log.LatestMoments(10).Single();
        Assert.Equal("reaction to ep1", moment.CodieLine);
        Assert.Equal("ep-1", moment.ItemId); // entries stay tagged with the item they happened on
        Assert.Equal("ep-2", log.GetSnapshot(T0 + TimeSpan.FromSeconds(10))!.Item.Id);
    }

    [Fact]
    public void DifferentSeries_WithinHold_ClearsLog()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(item: Series("show-a")), T0);
        AddMoment(log, "show-a reaction");
        log.EndSession(T0);

        Assert.True(log.TryBeginSession(TestData.Session(item: Series("show-b")), T0 + TimeSpan.FromSeconds(5)));

        Assert.Empty(log.LatestMoments(10));
        Assert.Equal("show-b", log.GetSnapshot(T0 + TimeSpan.FromSeconds(5))!.Item.SeriesKey);
    }

    [Fact]
    public void HoldExpiresAfter15s_LogCleared()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(item: Series("show-a")), T0);
        AddMoment(log, "held reaction");
        log.EndSession(T0);

        Assert.Null(log.GetSnapshot(T0 + TimeSpan.FromSeconds(16)));

        Assert.True(log.TryBeginSession(TestData.Session(item: Series("show-a")), T0 + TimeSpan.FromSeconds(17)));
        Assert.Empty(log.LatestMoments(10));
    }

    [Fact]
    public void HoldVisibleDuringGap_SnapshotStillAnswers()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(userName: "Alice", item: Series("show-a")), T0);
        log.EndSession(T0);

        WatchSnapshot? duringGap = log.GetSnapshot(T0 + TimeSpan.FromSeconds(10));

        Assert.NotNull(duringGap);
        Assert.Equal("Alice", duringGap!.Who);
    }

    [Fact]
    public void MovieStop_ClearsImmediately()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(item: Movie()), T0);
        AddMoment(log, "movie reaction");
        log.EndSession(T0);

        Assert.Null(log.GetSnapshot(T0));
        Assert.True(log.TryBeginSession(TestData.Session(item: Movie("movie-2")), T0 + TimeSpan.FromSeconds(1)));
        Assert.Empty(log.LatestMoments(10));
    }

    [Fact]
    public void DifferentUser_WithinHold_DoesNotInheritEntries()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(sessionId: "s1", userId: "user-1", item: Series("show-a")), T0);
        AddMoment(log, "user-1 reaction");
        log.EndSession(T0);

        Assert.True(log.TryBeginSession(
            TestData.Session(sessionId: "s2", userId: "user-2", item: Series("show-a")), T0 + TimeSpan.FromSeconds(5)));

        Assert.Empty(log.LatestMoments(10)); // no cross-user bleed (Q5)
        Assert.Equal("user-2", log.GetSnapshot(T0 + TimeSpan.FromSeconds(5))!.UserId);
    }

    [Fact]
    public void PositionHistory_FlagsJumpsAndLongPauses()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(), T0);

        log.RecordPosition(TimeSpan.FromSeconds(100), T0);
        log.RecordPosition(TimeSpan.FromSeconds(102), T0 + TimeSpan.FromSeconds(2)); // normal: pos tracks wall
        log.RecordPosition(TimeSpan.FromSeconds(702), T0 + TimeSpan.FromSeconds(3)); // seek: +600 s in 1 s
        log.RecordPosition(TimeSpan.FromSeconds(702), T0 + TimeSpan.FromSeconds(63)); // long pause: 60 s wall, no movement

        IReadOnlyList<WatchPositionEntry> positions = log.RecentPositions(TimeSpan.FromMinutes(10), T0 + TimeSpan.FromSeconds(63));

        Assert.Equal(4, positions.Count); // newest first
        Assert.False(positions[3].PositionJumped);
        Assert.False(positions[2].PositionJumped);
        Assert.True(positions[1].PositionJumped); // seek
        Assert.True(positions[0].PositionJumped); // long pause
    }

    [Fact]
    public void PositionJump_AutoCreatesSeekMoment()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(), T0);
        log.RecordPosition(TimeSpan.FromSeconds(10), T0);
        log.RecordPosition(TimeSpan.FromSeconds(500), T0 + TimeSpan.FromSeconds(1));

        WatchMoment moment = log.LatestMoments(10).Single();

        Assert.Equal(WatchMomentKind.Seek, moment.Kind);
        Assert.Null(moment.CodieLine);
        Assert.Equal(TimeSpan.FromSeconds(500), moment.Position);
    }

    [Fact]
    public void MomentBounds_DropOldestOnEntryCap()
    {
        var log = new WatchLog(WatchLogOptions.Default with { MaxEntries = 3 });
        log.TryBeginSession(TestData.Session(), T0);

        for (int i = 1; i <= 5; i++)
        {
            AddMoment(log, $"line-{i}", atSeconds: i);
        }

        IReadOnlyList<WatchMoment> moments = log.LatestMoments(10);
        Assert.Equal(3, moments.Count);
        Assert.Equal("line-5", moments[0].CodieLine); // newest first
        Assert.Equal("line-4", moments[1].CodieLine);
        Assert.Equal("line-3", moments[2].CodieLine); // line-1 and line-2 evicted (LRU)
    }

    [Fact]
    public void MomentBounds_DropOldestOnCharCap()
    {
        var log = new WatchLog(WatchLogOptions.Default with { MaxChars = 30 });
        log.TryBeginSession(TestData.Session(), T0);

        AddMoment(log, new string('a', 20), atSeconds: 1);
        AddMoment(log, new string('b', 20), atSeconds: 2);

        IReadOnlyList<WatchMoment> moments = log.LatestMoments(10);
        Assert.Single(moments);
        Assert.Equal(new string('b', 20), moments[0].CodieLine);
    }

    [Fact]
    public void DialogBuffer_AppliesLookbackAndBounds()
    {
        var log = new WatchLog(WatchLogOptions.Default with { LookbackSeconds = 60, MaxEntries = 2 });
        log.TryBeginSession(TestData.Session(), T0);

        log.RecordDialog(TestData.Window((0, 5, "old line")), TimeSpan.Zero, T0);
        log.RecordPosition(TimeSpan.FromSeconds(5), T0 + TimeSpan.FromSeconds(70)); // 70 s later: prunes "old line"
        log.RecordDialog(TestData.Window((70, 75, "second")), TimeSpan.FromSeconds(70), T0 + TimeSpan.FromSeconds(70));
        log.RecordDialog(TestData.Window((75, 80, "third")), TimeSpan.FromSeconds(75), T0 + TimeSpan.FromSeconds(75));

        IReadOnlyList<WatchDialogEntry> entries = log.RecentDialog(TimeSpan.FromMinutes(10), T0 + TimeSpan.FromSeconds(75));

        Assert.Equal(2, entries.Count); // MaxEntries=2: oldest dropped; lookback also pruned "old line"
        Assert.Equal("third", entries[0].Lines[0].Text);
        Assert.Equal("second", entries[1].Lines[0].Text);
    }

    [Fact]
    public void RecentMoments_HonorsLookback()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(), T0);
        AddMoment(log, "ancient", atSeconds: 0);
        AddMoment(log, "recent", atSeconds: 500);

        IReadOnlyList<WatchMoment> recent = log.RecentMoments(TimeSpan.FromSeconds(120), T0 + TimeSpan.FromSeconds(500));

        Assert.Single(recent);
        Assert.Equal("recent", recent[0].CodieLine);
    }

    [Fact]
    public void Snapshot_ReportsWhoIsWatching()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(userName: "Alice", item: Movie()), T0);
        log.RecordPosition(TimeSpan.FromSeconds(42), T0 + TimeSpan.FromSeconds(3));

        WatchSnapshot snapshot = log.GetSnapshot(T0 + TimeSpan.FromSeconds(3))!;

        Assert.Equal("Alice", snapshot.Who);
        Assert.Equal(TimeSpan.FromSeconds(42), snapshot.Position);
        Assert.Equal("Blade Runner", snapshot.Item.Title);
    }

    [Fact]
    public void Snapshot_WithoutUserName_FallsBackToUserId()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(), T0);

        Assert.Equal("user-1", log.GetSnapshot(T0)!.Who);
    }

    [Fact]
    public void Records_WithoutSession_AreIgnored()
    {
        var log = new WatchLog();

        log.RecordPosition(TimeSpan.FromSeconds(10), T0);
        log.RecordDialog(TestData.Window((0, 5, "x")), TimeSpan.Zero, T0);
        log.RecordMoment(T0, TimeSpan.Zero, "line", ReactionAngle.Moment, Array.Empty<DialogLine>());

        Assert.Null(log.GetSnapshot(T0));
        Assert.Empty(log.LatestMoments(10));
        Assert.Empty(log.RecentDialog(TimeSpan.FromMinutes(1), T0));
    }

    [Fact]
    public void ExpiredHold_PurgedOnRecallReads_WithoutSnapshotCall()
    {
        // REVIEW-LAURIE 🟢12: recall_* reads must purge an expired 15 s hold themselves —
        // no GetSnapshot/TryBeginSession call happens between the stop and these queries.
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(item: Series("show-a")), T0);
        AddMoment(log, "held reaction");
        log.RecordDialog(TestData.Window((0, 5, "held dialog")), TimeSpan.Zero, T0);
        log.RecordPosition(TimeSpan.FromSeconds(10), T0);
        log.EndSession(T0); // series stop → 15 s hold

        // During the hold the recall reads still serve the episode.
        Assert.Single(log.RecentMoments(TimeSpan.FromMinutes(10), T0 + TimeSpan.FromSeconds(10)));

        // Past the hold: purged by the recall reads themselves.
        DateTimeOffset after = T0 + TimeSpan.FromSeconds(16);
        Assert.Empty(log.RecentMoments(TimeSpan.FromMinutes(10), after));
        Assert.Empty(log.RecentDialog(TimeSpan.FromMinutes(10), after));
        Assert.Empty(log.RecentPositions(TimeSpan.FromMinutes(10), after));
    }

    [Fact]
    public async Task ConcurrentInsertsQueriesAndSessionContention_NoExceptionsAndFirstWinsHolds()
    {
        // Genuinely threaded: writers × readers × session contenders under contention.
        // List<T> Insert vs ToList races surface as InvalidOperationException / torn state.
        var log = new WatchLog();
        Assert.True(log.TryBeginSession(TestData.Session(sessionId: "owner"), T0));

        const int iterations = 3_000;
        var start = new ManualResetEventSlim(false);
        var errors = new ConcurrentQueue<Exception>();
        var foreignAccepted = 0;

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
            // Writers: moments + dialog + positions (cadence/playback-event threads).
            Worker(() =>
            {
                for (int i = 0; i < iterations; i++)
                {
                    log.RecordMoment(T0 + TimeSpan.FromTicks(i), TimeSpan.FromSeconds(i % 600), $"line-{i}", ReactionAngle.Moment, Array.Empty<DialogLine>());
                    log.RecordDialog(TestData.Window((i, i + 5, $"dialog-{i}")), TimeSpan.FromSeconds(i % 600), T0 + TimeSpan.FromTicks(i));
                    log.RecordPosition(TimeSpan.FromSeconds(i % 600), T0 + TimeSpan.FromTicks(i));
                }
            }),
            Worker(() =>
            {
                for (int i = 0; i < iterations; i++)
                {
                    log.RecordMoment(T0 + TimeSpan.FromTicks(i), TimeSpan.FromSeconds(i % 600), $"other-{i}", ReactionAngle.World, Array.Empty<DialogLine>());
                }
            }),

            // Readers: recall-tool queries (executor-WS thread).
            Worker(() =>
            {
                for (int i = 0; i < iterations; i++)
                {
                    _ = log.LatestMoments(20);
                    _ = log.LatestReactions(5);
                    _ = log.RecentMoments(TimeSpan.FromMinutes(3), T0 + TimeSpan.FromMinutes(5));
                    _ = log.RecentDialog(TimeSpan.FromMinutes(3), T0 + TimeSpan.FromMinutes(5));
                    _ = log.RecentPositions(TimeSpan.FromMinutes(3), T0 + TimeSpan.FromMinutes(5));
                    _ = log.GetSnapshot(T0);
                }
            }),

            // Session contenders: foreign sessions must ALWAYS lose (first-wins, Q5).
            Worker(() =>
            {
                for (int i = 0; i < iterations; i++)
                {
                    if (log.TryBeginSession(TestData.Session(sessionId: $"intruder-{i % 8}", userId: "user-2"), T0))
                    {
                        Interlocked.Increment(ref foreignAccepted);
                    }
                }
            }),
        };

        start.Set();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30)); // no blocking ops; timeout fails the test

        Assert.Empty(errors); // no InvalidOperationException / torn enumeration escapes a tool handler
        Assert.Equal(0, foreignAccepted); // first-wins holds under contention
        Assert.Equal("owner", log.GetSnapshot(T0)!.SessionId);
        Assert.NotEmpty(log.LatestMoments(100)); // buffers are still coherent
    }

    [Fact]
    public void SeekStorm_Eviction_ReservesReactionMoments()
    {
        var log = new WatchLog(WatchLogOptions.Default with { MaxEntries = 6 });
        log.TryBeginSession(TestData.Session(), T0);

        // Interleave: reaction, two seeks, reaction, two seeks, reaction, then a seek flood.
        for (int i = 0; i < 3; i++)
        {
            AddMoment(log, $"reaction-{i}", atSeconds: i);
            log.RecordPosition(TimeSpan.FromSeconds(100 + (i * 700)), T0 + TimeSpan.FromSeconds(1 + i));
            log.RecordPosition(TimeSpan.FromSeconds(500 + (i * 700)), T0 + TimeSpan.FromSeconds(2 + i));
        }

        for (int i = 0; i < 20; i++)
        {
            log.RecordPosition(TimeSpan.FromSeconds(9_000 + (i * 700)), T0 + TimeSpan.FromSeconds(100 + i));
        }

        IReadOnlyList<WatchMoment> reactions = log.LatestReactions(50);

        Assert.Equal(3, reactions.Count); // seek flood evicts seeks first — reactions are reserved
        Assert.Contains(reactions, m => m.CodieLine == "reaction-0");
        Assert.Contains(reactions, m => m.CodieLine == "reaction-1");
        Assert.Contains(reactions, m => m.CodieLine == "reaction-2");
        Assert.True(log.LatestMoments(100).Count <= 6); // count bound still enforced overall
    }

    [Fact]
    public void LatestReactions_ExcludesSeekMoments()
    {
        var log = new WatchLog();
        log.TryBeginSession(TestData.Session(), T0);
        AddMoment(log, "kept", atSeconds: 1);
        log.RecordPosition(TimeSpan.FromSeconds(10), T0 + TimeSpan.FromSeconds(2));
        log.RecordPosition(TimeSpan.FromSeconds(600), T0 + TimeSpan.FromSeconds(3)); // seek → Seek moment

        IReadOnlyList<WatchMoment> reactions = log.LatestReactions(10);

        WatchMoment moment = Assert.Single(reactions);
        Assert.Equal("kept", moment.CodieLine);
        Assert.Equal(WatchMomentKind.Reaction, moment.Kind);
    }

    [Fact]
    public void CharBound_Eviction_TrimsOnlyReactionChars()
    {
        // Reactions carry chars; seeks are zero-char. The char bound must still terminate
        // and keep the newest reaction when seeks sit at the tail.
        var log = new WatchLog(WatchLogOptions.Default with { MaxChars = 30 });
        log.TryBeginSession(TestData.Session(), T0);

        AddMoment(log, new string('a', 20), atSeconds: 1);
        log.RecordPosition(TimeSpan.FromSeconds(10), T0 + TimeSpan.FromSeconds(2));
        log.RecordPosition(TimeSpan.FromSeconds(600), T0 + TimeSpan.FromSeconds(3)); // seek moment (0 chars)
        AddMoment(log, new string('b', 20), atSeconds: 4);

        IReadOnlyList<WatchMoment> moments = log.LatestMoments(10);

        Assert.Contains(moments, m => m.CodieLine == new string('b', 20)); // newest reaction survives
        int reactionChars = moments
            .Where(m => m.Kind == WatchMomentKind.Reaction && m.CodieLine is not null)
            .Sum(m => m.CodieLine!.Length);
        Assert.True(reactionChars <= 30, $"reaction chars {reactionChars} exceeded the char bound");
        Assert.Contains(moments, m => m.Kind == WatchMomentKind.Seek); // zero-char seeks were not evicted to satisfy the bound
    }
}
