using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Reactions;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.2 / §2a: the registry owns per-session logs while reaction ownership is
/// first-wins — one owner drives the single cadence loop, tool reads follow the owner,
/// and concurrent sessions never interleave.
/// </summary>
public class WatchLogRegistryTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    [Fact]
    public void FirstSession_BecomesReactionOwner()
    {
        var registry = new WatchLogRegistry();

        Assert.True(registry.TryBeginSession(Session("s1"), T0));
        Assert.Equal("s1", registry.GetReactionOwner());
        Assert.NotNull(registry.GetReactionOwnerLog(T0));
    }

    [Fact]
    public void SecondSession_RecordsItsOwnLog_ButNeverOwnsWhileFirstIsActive()
    {
        var registry = new WatchLogRegistry();
        Assert.True(registry.TryBeginSession(Session("a"), T0));
        Assert.False(registry.TryBeginSession(Session("b"), T0.AddSeconds(1)));

        // The other session's log still records (§2a)…
        var logB = registry.GetLog("b");
        Assert.NotNull(logB);
        logB!.RecordPosition(TimeSpan.FromMinutes(3), T0.AddSeconds(2));
        Assert.NotEmpty(logB.RecentPositions(TimeSpan.FromMinutes(5), T0.AddSeconds(2)));

        // …but ownership and tool reads stay with the first session (Q5, no interleaving).
        Assert.Equal("a", registry.GetReactionOwner());
        Assert.Same(registry.GetLog("a"), registry.GetReactionOwnerLog(T0));
    }

    [Fact]
    public void OwnerEnds_PromotesTheNextActiveSession()
    {
        var registry = new WatchLogRegistry();
        Assert.True(registry.TryBeginSession(Session("a"), T0));
        Assert.False(registry.TryBeginSession(Session("b"), T0.AddSeconds(1)));

        registry.EndSession("a", T0.AddSeconds(2));

        Assert.Equal("b", registry.GetReactionOwner());
        Assert.Same(registry.GetLog("b"), registry.GetReactionOwnerLog(T0.AddSeconds(2)));

        registry.EndSession("b", T0.AddSeconds(3));
        Assert.Null(registry.GetReactionOwner());
        Assert.Null(registry.GetReactionOwnerLog(T0.AddSeconds(3)));
    }

    [Fact]
    public void SameSessionNextItem_RemainsOwner()
    {
        var registry = new WatchLogRegistry();
        Assert.True(registry.TryBeginSession(Session("s1", itemId: "movie"), T0));
        Assert.True(registry.TryBeginSession(Session("s1", itemId: "episode-2"), T0.AddSeconds(30)));

        Assert.Equal("s1", registry.GetReactionOwner());
        Assert.Single(registry.GetActiveSessions());
    }

    [Fact]
    public void SeriesStopThenStartWithinHold_ResumesTheSameLogWithItsEntries()
    {
        var registry = new WatchLogRegistry();
        var series = Session("s1", seriesKey: "show-s01");
        Assert.True(registry.TryBeginSession(series, T0));
        registry.GetLog("s1")!.RecordPosition(TimeSpan.FromMinutes(10), T0);

        registry.EndSession("s1", T0);
        var resumedAt = T0.AddSeconds(5);
        Assert.True(registry.TryBeginSession(series, resumedAt));

        var resumed = registry.GetReactionOwnerLog(resumedAt);
        Assert.Same(registry.GetLog("s1"), resumed);
        Assert.NotEmpty(resumed!.RecentPositions(TimeSpan.FromHours(1), resumedAt));
    }

    [Fact]
    public void EndedLog_IsPurgedOnceTheHoldWindowExpires()
    {
        var registry = new WatchLogRegistry();
        Assert.True(registry.TryBeginSession(Session("s1", seriesKey: "show-s01"), T0));
        registry.EndSession("s1", T0);

        // Inside the hold the instance survives (resume needs it)…
        var insideHold = T0.AddSeconds(5);
        _ = registry.GetReactionOwnerLog(insideHold);
        Assert.NotNull(registry.GetLog("s1"));

        // …after it, the next purge-capable call drops it (bounded memory, long-lived host).
        var afterHold = T0.AddSeconds(16);
        _ = registry.GetReactionOwnerLog(afterHold);
        Assert.Null(registry.GetLog("s1"));
    }

    [Fact]
    public async Task ConcurrentSessions_ExactlyOneBecomesOwner()
    {
        var registry = new WatchLogRegistry();
        int winners = 0;

        Task[] racers = Enumerable.Range(0, 8)
            .Select(i => Task.Run(() =>
            {
                if (registry.TryBeginSession(Session($"s{i}"), T0))
                {
                    Interlocked.Increment(ref winners);
                }
            }))
            .ToArray();
        await Task.WhenAll(racers);

        Assert.Equal(1, winners);

        // All eight sessions began and stay active — but only ONE owns reactions (§2a).
        IReadOnlyList<string> active = registry.GetActiveSessions();
        Assert.Equal(8, active.Count);
        Assert.Equal(active[0], registry.GetReactionOwner());
    }

    private static WatchSessionInfo Session(
        string sessionId,
        string? seriesKey = null,
        string itemId = "item-1")
        => new()
        {
            SessionId = sessionId,
            UserId = "user-1",
            UserName = "Alex",
            Item = new MediaItemInfo
            {
                Id = itemId,
                Title = "Test Item",
                SeriesKey = seriesKey,
            },
        };
}
