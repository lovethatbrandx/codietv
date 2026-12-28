using Codie.Companion.Capture;
using Codie.Companion.Core.Api;
using Codie.Companion.Core.Config;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §2g / §4: GET /CodieCompanion/Options shape for the shipped UI, and the
/// pinned EMPTY-SET semantics — <c>EnabledLibraries: []</c> (and EnabledUsers: []) means
/// NONE (owner-ratified FIX-1011 bounce): react to nothing until the owner explicitly
/// picks users and libraries.
/// </summary>
public class OptionsAndFilterTests
{
    private static WatchFilter Filter(
        string[]? libraries = null,
        string[]? users = null,
        string[]? itemTypes = null,
        string[]? days = null)
        => new(
            libraries ?? Array.Empty<string>(),
            users ?? Array.Empty<string>(),
            itemTypes ?? new[] { "Movies", "Episodes" },
            days ?? WatchFilter.DefaultDays,
            new ScheduleHours());

    private static readonly DateTimeOffset Midday = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EmptyLibrarySet_MatchesNoLibrary()
    {
        // Owner-ratified FIX-1011 bounce: empty = NONE — react to nothing until picked.
        WatchFilter filter = Filter();

        Assert.False(filter.LibraryMatches(new[] { "lib-a" }));
        Assert.False(filter.LibraryMatches(new[] { "lib-b" }));
        Assert.False(filter.LibraryMatches(null)); // an empty set mutes even unresolvable ids
        Assert.False(filter.LibraryMatches(Array.Empty<string>()));
    }

    [Fact]
    public void EmptyUserSet_MatchesNoUser()
    {
        WatchFilter filter = Filter();

        Assert.False(filter.UserMatches("u-alice"));
        Assert.False(filter.UserMatches("u-bob"));
    }

    [Fact]
    public void NonEmptySets_FilterExactly()
    {
        WatchFilter filter = Filter(libraries: new[] { "lib-a" }, users: new[] { "u-alice" });

        Assert.True(filter.LibraryMatches(new[] { "lib-a" }));
        Assert.False(filter.LibraryMatches(new[] { "lib-b" }));
        Assert.False(filter.LibraryMatches(null)); // strict: unresolvable ids are REJECTED when picked
        Assert.False(filter.LibraryMatches(new[] { string.Empty }));
        Assert.False(filter.LibraryMatches(Array.Empty<string>())); // a capture that resolved to NOTHING is fail-closed
        Assert.True(filter.UserMatches("u-alice"));
        Assert.False(filter.UserMatches("u-bob"));
        Assert.False(filter.UserMatches(string.Empty)); // an unfindable capture id is fail-closed
        Assert.False(filter.UserMatches(null));
    }

    [Fact]
    public void MultiLibraryItem_MatchesWhenAnyOfItsLibrariesIsPicked()
    {
        // An item can live in several collection folders — the captured id set gates
        // ANY-OF: "react only to picked libraries" holds with one picked library, and
        // stays strict-fail-closed when none of the item's libraries are picked
        // (STRUCTURE §2g wording ratification pending — flagged to the owner).
        string[] captured = { "lib-a", "lib-b" };

        Assert.True(Filter(libraries: new[] { "lib-a" }).LibraryMatches(captured));
        Assert.True(Filter(libraries: new[] { "lib-b" }).LibraryMatches(captured));
        Assert.False(Filter(libraries: new[] { "lib-c" }).LibraryMatches(captured));
        Assert.False(Filter().LibraryMatches(captured)); // empty set = NONE
    }

    [Fact]
    public void ItemTypeSet_MatchesMoviesAndEpisodes()
    {
        WatchFilter filter = Filter();

        Assert.True(filter.ItemTypeMatches("Movies"));
        Assert.True(filter.ItemTypeMatches("Episodes"));
        Assert.False(filter.ItemTypeMatches("Videos"));
    }

    [Fact]
    public void DefaultSchedule_MatchesAnyTime()
    {
        WatchFilter filter = Filter();

        Assert.True(filter.ScheduleMatches(Midday));
        Assert.True(filter.ScheduleMatches(Midday.AddHours(7)));
    }

    [Fact]
    public void EmptyDaySet_MatchesNothing()
    {
        // Explicit "no day selected" is a real choice — and since the FIX-1011 bounce an
        // empty user/library set is likewise "none", not "all".
        WatchFilter filter = Filter(days: Array.Empty<string>());

        Assert.False(filter.ScheduleMatches(Midday));
    }

    [Fact]
    public void HourRange_FiltersByClock_CrossingMidnight()
    {
        var evenings = new WatchFilter(
            Array.Empty<string>(),
            Array.Empty<string>(),
            new[] { "Movies" },
            WatchFilter.DefaultDays,
            new ScheduleHours { From = "22:00", To = "02:00" });

        Assert.True(evenings.ScheduleMatches(Midday.Date.AddHours(23)));
        Assert.True(evenings.ScheduleMatches(Midday.Date.AddHours(1)));
        Assert.False(evenings.ScheduleMatches(Midday.Date.AddHours(12)));
    }

    [Fact]
    public void OptionsResponse_SerializesWithTheShippedCamelCaseKeys()
    {
        var options = new OptionsResponse
        {
            Libraries = new[] { new IdNamePair { Id = "abc", Name = "Movies" } },
            Users = new[] { new IdNamePair { Id = "u1", Name = "Alice" } },
            Languages = new[] { new CodeNamePair { Code = "eng", Name = "English" } },
            IntegrationId = "codie-jf-00112233",
        };

        string json = System.Text.Json.JsonSerializer.Serialize(options);

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("abc", root.GetProperty("libraries")[0].GetProperty("id").GetString());
        Assert.Equal("Movies", root.GetProperty("libraries")[0].GetProperty("name").GetString());
        Assert.Equal("u1", root.GetProperty("users")[0].GetProperty("id").GetString());
        Assert.Equal("eng", root.GetProperty("languages")[0].GetProperty("code").GetString());
        Assert.Equal("codie-jf-00112233", root.GetProperty("integrationId").GetString());
    }

    // --- The config UI's frame-width input allows up to 1920, but the ladder must never
    // --- target above the device's hard image cap (OptionSnapshot upper clamp).

    [Theory]
    [InlineData(1920, FrameOptions.DeviceImageMaxSide)] // config-ui max → clamped to the device cap
    [InlineData(1300, FrameOptions.DeviceImageMaxSide)] // just above the cap → clamped
    [InlineData(1280, FrameOptions.DeviceImageMaxSide)] // exactly at the cap → passes through
    [InlineData(640, 640)] // shipped default passes through
    [InlineData(0, 1)] // lower bound still 1
    [InlineData(-42, 1)]
    public void FrameMaxWidth_IsClampedToTheDeviceCap_AtTheConfigBoundary(int configured, int expected)
    {
        var snapshot = OptionSnapshot.From(new CodieSettings { FrameMaxWidth = configured }, "en");

        Assert.Equal(expected, snapshot.Frame.FrameMaxWidth);
    }

    // --- Wave A (FIX-CADENCE-SPEC Seam 2): ConfigCadencePolicy must FORWARD the inner
    // --- RecordAttempt next-due, not swallow it (the coordinator's attempt log reads it).

    [Fact]
    public void ConfigCadencePolicy_RecordAttemptFailure_ForwardsExactNextDue_NoJitter()
    {
        var settings = new CodieSettings { AmbientIntervalSeconds = 90, AmbientJitterSeconds = 30 };
        var cadence = new ConfigCadencePolicy(() => settings);
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        // Failure = exactly now + Interval (no jitter draw) — a swallowed return would
        // default(DateTimeOffset) and fail this assert.
        Assert.Equal(now + TimeSpan.FromSeconds(90), cadence.RecordAttempt(now, success: false));
    }

    [Fact]
    public void ConfigCadencePolicy_RecordAttemptSuccess_ForwardsJitteredNextDue_WithinBounds()
    {
        var settings = new CodieSettings { AmbientIntervalSeconds = 90, AmbientJitterSeconds = 30 };
        var cadence = new ConfigCadencePolicy(() => settings);
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        DateTimeOffset nextDue = cadence.RecordAttempt(now, success: true);

        // Jittered success lands inside [interval − jitter, interval + jitter].
        Assert.InRange(nextDue, now + TimeSpan.FromSeconds(60), now + TimeSpan.FromSeconds(120));
    }
}
