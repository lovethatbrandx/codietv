using Jellyfin.Plugin.CodieCompanion.Api;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// FIX-1011 probe behavior: Id/Username are read from GetUsers()-shaped and Users-shaped
/// INSTANCE objects (never the IUserManager interface — the whole point is that the probe
/// survives member moves that a compile-time bind cannot), and the id format is canonical:
/// the list side (GetOptions) and the capture side (PlaybackObserver) must produce
/// byte-identical strings or the EnabledUsers gate silently breaks.
/// </summary>
public class UserInfoProbeTests
{
    private sealed class GuidIdUser
    {
        public Guid Id { get; init; }

        public string? Username { get; init; }
    }

    private sealed class StringIdUser
    {
        public string Id { get; init; } = string.Empty;

        public string? Username { get; init; }
    }

    /// <summary>10.11.9+ shape: the users hang off a parameterless GetUsers() method.</summary>
    private sealed class GetUsersShape
    {
        private readonly List<object> _users;

        public GetUsersShape(params object[] users) => _users = users.ToList();

        public IEnumerable<object> GetUsers() => _users;
    }

    /// <summary>10.10 / 10.11.8 shape: the users hang off a Users property.</summary>
    private sealed class UsersShape
    {
        public UsersShape(IEnumerable<object> users) => Users = users;

        public IEnumerable<object> Users { get; }
    }

    /// <summary>Both members present: GetUsers() must win (the probe's documented order).</summary>
    private sealed class BothShapes
    {
        public Guid FromGetUsers { get; init; }

        public Guid FromUsers { get; init; }

        public IEnumerable<object> GetUsers()
            => new object[] { new GuidIdUser { Id = FromGetUsers, Username = "from-getusers" } };

        public IEnumerable<object> Users
            => new object[] { new GuidIdUser { Id = FromUsers, Username = "from-users" } };
    }

    /// <summary>Explicit interface implementation: only reachable via the interface walk.</summary>
    private interface IUsersContract
    {
        IEnumerable<object> Users { get; }
    }

    private sealed class ExplicitUsersShape : IUsersContract
    {
        private readonly List<object> _users;

        public ExplicitUsersShape(params object[] users) => _users = users.ToList();

        IEnumerable<object> IUsersContract.Users => _users;
    }

    private sealed class NoUsersShape
    {
        public int Unrelated { get; init; }
    }

    /* ---------------- ReadIdUsername ---------------- */

    [Fact]
    public void ReadIdUsername_GuidId_UsesTheCanonicalDFormat()
    {
        Guid id = Guid.NewGuid();
        var user = new GuidIdUser { Id = id, Username = "alice" };

        (string actualId, string? username) = UserInfoProbe.ReadIdUsername(user);

        Assert.Equal(id.ToString(), actualId);
        Assert.Equal(id.ToString("D"), actualId); // dashed — the EnabledUsers format
        Assert.NotEqual(id.ToString("N"), actualId);
        Assert.Equal("alice", username);
    }

    [Fact]
    public void ReadIdUsername_StringId_PassesThroughUnchanged()
    {
        var user = new StringIdUser { Id = "u-alice", Username = "alice" };

        (string actualId, string? username) = UserInfoProbe.ReadIdUsername(user);

        Assert.Equal("u-alice", actualId);
        Assert.Equal("alice", username);
    }

    [Fact]
    public void ReadIdUsername_NullUsername_StaysNull()
    {
        (string actualId, string? username) = UserInfoProbe.ReadIdUsername(
            new GuidIdUser { Id = Guid.NewGuid(), Username = null });

        Assert.NotEqual(string.Empty, actualId);
        Assert.Null(username);
    }

    /* ---------------- EnumerateUsers ---------------- */

    [Fact]
    public void EnumerateUsers_WithAGetUsersShape_ReadsIdsAndUsernames()
    {
        Guid aliceId = Guid.NewGuid();
        Guid bobId = Guid.NewGuid();

        var users = UserInfoProbe.EnumerateUsers(new GetUsersShape(
            new GuidIdUser { Id = aliceId, Username = "alice" },
            new GuidIdUser { Id = bobId, Username = "bob" }));

        Assert.Equal(2, users.Count);
        Assert.Equal((aliceId.ToString("D"), "alice"), users[0]);
        Assert.Equal((bobId.ToString("D"), "bob"), users[1]);
    }

    [Fact]
    public void EnumerateUsers_WithAUsersPropertyShape_ReadsIdsAndUsernames()
    {
        Guid aliceId = Guid.NewGuid();

        var users = UserInfoProbe.EnumerateUsers(new UsersShape(
            new object[] { new GuidIdUser { Id = aliceId, Username = "alice" } }));

        Assert.Equal((aliceId.ToString("D"), "alice"), Assert.Single(users));
    }

    [Fact]
    public void EnumerateUsers_GetUsersWinsOverTheUsersProperty()
    {
        var source = new BothShapes { FromGetUsers = Guid.NewGuid(), FromUsers = Guid.NewGuid() };

        var users = UserInfoProbe.EnumerateUsers(source);

        Assert.Single(users);
        Assert.Equal("from-getusers", users[0].Username);
        Assert.Equal(source.FromGetUsers.ToString("D"), users[0].Id);
    }

    [Fact]
    public void EnumerateUsers_AnExplicitInterfaceUsers_IsStillFound()
    {
        Guid aliceId = Guid.NewGuid();

        var users = UserInfoProbe.EnumerateUsers(
            new ExplicitUsersShape(new GuidIdUser { Id = aliceId, Username = "alice" }));

        Assert.Equal((aliceId.ToString("D"), "alice"), Assert.Single(users));
    }

    [Fact]
    public void EnumerateUsers_WithoutEitherMember_FailsLoud_NeverSilentlyEmpty()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => UserInfoProbe.EnumerateUsers(new NoUsersShape()));
        Assert.Contains("GetUsers()", ex.Message);
    }

    /* ---------------- FirstUser (the playback capture path) ---------------- */

    [Fact]
    public void FirstUser_ReturnsTheFirstUserBoxed()
    {
        Guid aliceId = Guid.NewGuid();

        object? first = UserInfoProbe.FirstUser(new UsersShape(
            new object[]
            {
                new GuidIdUser { Id = aliceId, Username = "alice" },
                new GuidIdUser { Id = Guid.NewGuid(), Username = "bob" },
            }));

        var (id, username) = UserInfoProbe.ReadIdUsername(first!);
        Assert.Equal(aliceId.ToString("D"), id);
        Assert.Equal("alice", username);
    }

    [Fact]
    public void FirstUser_EmptyOrMissingSource_YieldsNull()
    {
        Assert.Null(UserInfoProbe.FirstUser(new UsersShape(Array.Empty<object>())));
        Assert.Null(UserInfoProbe.FirstUser(new NoUsersShape())); // capture degrades safely
    }

    /* ---------------- the anti-drift pin ---------------- */

    [Fact]
    public void ListIdsAndCapturedIds_AreByteIdentical_EvenAcrossSourceShapes()
    {
        Guid aliceId = Guid.NewGuid();
        var alice = new GuidIdUser { Id = aliceId, Username = "alice" };

        // List side: GetOptions → EnumerateUsers(userManager); capture side: PlaybackObserver
        // → FirstUser(eventArgs) → ReadIdUsername. The two sources are shaped DIFFERENTLY on
        // purpose — the strings still must be byte-identical or WatchFilter.UserMatches lies.
        string listedId = UserInfoProbe.EnumerateUsers(new GetUsersShape(alice)).Single().Id;
        string capturedId = UserInfoProbe.ReadIdUsername(
            UserInfoProbe.FirstUser(new UsersShape(new object[] { alice }))!).Id;

        Assert.Equal(listedId, capturedId);
    }
}
