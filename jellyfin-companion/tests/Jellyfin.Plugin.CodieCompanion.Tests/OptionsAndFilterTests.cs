using Jellyfin.Plugin.CodieCompanion.Api;
using Jellyfin.Plugin.CodieCompanion.Config;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §2g / §4: GET /CodieCompanion/Options shape for the shipped UI, and the
/// pinned EMPTY-SET semantics — <c>EnabledLibraries: []</c> (and EnabledUsers: []) means
/// ALL, the UI's "everything" default.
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
    public void EmptyLibrarySet_MatchesEveryLibrary()
    {
        WatchFilter filter = Filter();

        Assert.True(filter.LibraryMatches("lib-a"));
        Assert.True(filter.LibraryMatches("lib-b"));
        Assert.True(filter.LibraryMatches(null)); // unresolvable id never mutes playback
    }

    [Fact]
    public void EmptyUserSet_MatchesEveryUser()
    {
        WatchFilter filter = Filter();

        Assert.True(filter.UserMatches("u-alice"));
        Assert.True(filter.UserMatches("u-bob"));
    }

    [Fact]
    public void NonEmptySets_FilterExactly()
    {
        WatchFilter filter = Filter(libraries: new[] { "lib-a" }, users: new[] { "u-alice" });

        Assert.True(filter.LibraryMatches("lib-a"));
        Assert.False(filter.LibraryMatches("lib-b"));
        Assert.True(filter.UserMatches("u-alice"));
        Assert.False(filter.UserMatches("u-bob"));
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
        // Explicit "no day selected" is a real choice (not the empty-all rule — that
        // semantics is for libraries/users only).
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
}
