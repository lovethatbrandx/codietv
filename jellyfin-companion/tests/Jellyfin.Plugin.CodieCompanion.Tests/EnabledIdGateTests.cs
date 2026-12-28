using Jellyfin.Data.Entities;
using Jellyfin.Plugin.CodieCompanion.Api;
using Codie.Companion.Core.Config;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Codie.Companion.Core.Playback;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// FIX-1011 shared-server gate: the owner's #1 hard requirement is that Codie NEVER reacts
/// to the friend's playback. That guarantee is WatchFilter.UserMatches →
/// HashSet.Contains(userId), which is byte-ordinal: these tests drive the REAL id strings on
/// both sides (GetOptions' list via UserInfoProbe.EnumerateUsers, the playback capture via
/// PlaybackObserver → UserInfoProbe) so any format drift between the two producers turns
/// the assertions red instead of silently un-gating the friend. The library half of the
/// suite pins the GetCollectionFolders capture against REAL library tree shapes
/// (CollectionFolder under UserRootFolder — see FakeLibraryParenting): the old
/// GetTopParent() capture was null for every real library item and rejected all playback.
/// </summary>
[Collection("BaseItemLibraryManager")] // shared process-wide static: BaseItem.LibraryManager
public class EnabledIdGateTests
{
    private static User MakeUser(string username)
        => new(username, "auth-provider", "password-reset-provider") { Id = Guid.NewGuid() };

    /// <summary>The users list as the config UI receives it (GetOptions → probe output).</summary>
    private sealed class ListedUsers
    {
        public ListedUsers(IEnumerable<User> users) => Users = users;

        public IEnumerable<User> Users { get; }
    }

    private static PlaybackProgressEventArgs ArgsFor(User user, string playSessionId, BaseItem? item = null)
        => new()
        {
            Item = item ?? new MediaBrowser.Controller.Entities.Movies.Movie
            {
                Id = Guid.NewGuid(),
                Name = "Test Movie",
                ProductionYear = 1982,
            },
            PlaySessionId = playSessionId,
            PlaybackPositionTicks = 0,
            IsPaused = false,
            DeviceId = "device-1",
            MediaSourceId = "source-1",
            Users = new List<User> { user },
        };

    private static (CoordinatorWorld World, ISessionManager Sessions, PlaybackObserver Observer) Build(
        ILibraryManager libraries,
        Action<CodieSettings> configure)
    {
        var world = new CoordinatorWorld(configure);
        var sessions = Substitute.For<ISessionManager>();
        var observer = new PlaybackObserver(sessions, libraries, world.Resolver, world.Coordinator);
        return (world, sessions, observer);
    }

    /// <summary>Position records landed in a session's log — what a tick writes AFTER the
    /// schedule+library gate passes (WatchCoordinator.RunTickAsync → RecordPosition).</summary>
    private static int PositionCount(CoordinatorWorld world, string sessionId)
        => world.Registry.GetLog(sessionId)?.RecentPositions(TimeSpan.FromHours(1), world.Clock.UtcNow).Count ?? 0;

    /* ---------------- the friend gate (users) ---------------- */

    [Fact]
    public async Task TheFriendOnASharedServer_NeverRegistersASession()
    {
        User owner = MakeUser("alice");
        User friend = MakeUser("bob");

        // EnabledUsers exactly as the config UI stored it: probe output from GetOptions.
        List<(string Id, string? Username)> listed = UserInfoProbe.EnumerateUsers(new ListedUsers(new[] { owner, friend }));
        string ownerId = listed.Single(u => u.Username == "alice").Id;
        string friendId = listed.Single(u => u.Username == "bob").Id;
        Assert.NotEqual(ownerId, friendId);

        // The library gate is OPEN for both players — what is under test is the USER gate.
        Guid folderId = Guid.NewGuid();
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledUsers = new[] { ownerId };
            cfg.EnabledLibraries = new[] { folderId.ToString("N") };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            // The FRIEND plays: the observer captures their id through the probe. If the
            // captured format ever drifts from the listed format, Contains() silently fails
            // open — the session must stay invisible to Codie.
            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(friend, "friend-1", item: FakeLibraryParenting.MovieIn(folderId)));
            Assert.Null(world.Coordinator.GetPhase("friend-1"));
            Assert.Null(world.Status.Snapshot().NowWatching);
            Assert.Null(world.Registry.GetReactionOwner());

            // The OWNER plays: byte-identical id → session registers → Codie may react.
            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(owner, "owner-1", item: FakeLibraryParenting.MovieIn(folderId)));
            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("owner-1"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void UserGate_MatchesTheSelectedProbeId_AndRejectsTheFriends()
    {
        User owner = MakeUser("alice");
        User friend = MakeUser("bob");

        string ownerId = UserInfoProbe.EnumerateUsers(new ListedUsers(new[] { owner })).Single().Id;
        string friendId = UserInfoProbe.EnumerateUsers(new ListedUsers(new[] { friend })).Single().Id;

        // The capture side: the exact id string PlaybackObserver would put on the session.
        string ownerCaptured = UserInfoProbe.ReadIdUsername(UserInfoProbe.FirstUser(ArgsFor(owner, "o"))!).Id;
        string friendCaptured = UserInfoProbe.ReadIdUsername(UserInfoProbe.FirstUser(ArgsFor(friend, "f"))!).Id;
        Assert.Equal(ownerId, ownerCaptured); // list vs capture: byte-identical
        Assert.Equal(friendId, friendCaptured);

        var filter = new WatchFilter(
            Array.Empty<string>(),
            new[] { ownerId },
            Array.Empty<string>(),
            WatchFilter.DefaultDays,
            null);

        Assert.True(filter.UserMatches(ownerCaptured));
        Assert.False(filter.UserMatches(friendCaptured));
    }

    [Fact]
    public void EmptyUserSet_WatchesNoOne_EvenTheOwner()
    {
        // Owner-ratified FIX-1011 bounce: empty EnabledUsers = NONE — nothing fires until
        // the owner explicitly picks users (the shared-server "never react to the friend"
        // default). Blocks the friend AND the owner alike.
        var filter = new WatchFilter(
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            WatchFilter.DefaultDays,
            null);

        Assert.False(filter.UserMatches(UserInfoProbe.ReadIdUsername(UserInfoProbe.FirstUser(ArgsFor(MakeUser("bob"), "f"))!).Id));
        Assert.False(filter.UserMatches(UserInfoProbe.ReadIdUsername(UserInfoProbe.FirstUser(ArgsFor(MakeUser("alice"), "o"))!).Id));
    }

    /* ---------------- the library gate ---------------- */

    [Fact]
    public void LibraryGate_TheSelectedLibraryMatches_AnotherLibraryDoesNot()
    {
        Guid folderId = Guid.NewGuid();
        Guid otherFolderId = Guid.NewGuid();

        // Options side: GetOptions stores VirtualFolderInfo.ItemId verbatim — Jellyfin fills
        // it with libraryFolder.Id.ToString("N", InvariantCulture)
        // (LibraryManager.GetVirtualFolderInfo, verified v10.10.7 → master).
        string listedId = new VirtualFolderInfo { ItemId = folderId.ToString("N") }.ItemId!;

        // Capture side: PlaybackObserver.HandleStart formats the ids of
        // ILibraryManager.GetCollectionFolders' CollectionFolders as "N" — the same
        // entity, the same format as VirtualFolderInfo.ItemId.
        string capturedId = folderId.ToString("N");
        Assert.Equal(capturedId, listedId);

        var filter = new WatchFilter(
            new[] { listedId },
            Array.Empty<string>(),
            Array.Empty<string>(),
            WatchFilter.DefaultDays,
            null);

        Assert.True(filter.LibraryMatches(new[] { capturedId }));
        Assert.False(filter.LibraryMatches(new[] { otherFolderId.ToString("N") }));
    }

    [Fact]
    public void RealLibraryShape_GetTopParentIsNull_TheChainResolvesToTheCollectionFolder()
    {
        // THE bug pin: a real library is a CollectionFolder under a UserRootFolder and NO
        // member of that tree is a top parent — so Jellyfin's real GetTopParent() is NULL
        // for every real library item. The old capture
        // (GetTopParent()?.Id.ToString("N")) was therefore null for EVERY playback session
        // and the strict gate silently rejected all of them. Real Jellyfin code runs here:
        // GetParents/IsTopParent/GetTopParent are the 10.10 reference assembly's, driven
        // through real ParentId resolution (FakeLibraryParenting's GetItemById).
        Guid folderId = Guid.NewGuid();
        using var parenting = new FakeLibraryParenting(folderId);
        Episode episode = parenting.EpisodeIn(folderId);

        // Real chain shape: Episode → Season → Series → CollectionFolder → UserRootFolder.
        List<BaseItem> ancestors = episode.GetParents().ToList();
        Assert.Equal(4, ancestors.Count);
        Assert.Contains(ancestors, a => a is Season);
        Assert.Contains(ancestors, a => a is Series);
        Assert.Contains(ancestors, a => a is CollectionFolder);
        Assert.Contains(ancestors, a => a is UserRootFolder);

        Assert.Null(episode.GetTopParent()); // the OLD capture expression — permanently null on real shapes

        // The NEW capture: GetCollectionFolders resolves through that same real chain to
        // the CollectionFolder, id formatted like VirtualFolderInfo.ItemId ("N").
        Folder library = parenting.Library.GetCollectionFolders(episode).Single();
        Assert.Equal(folderId.ToString("N"), library.Id.ToString("N"));
    }

    [Fact]
    public async Task SelectedLibrary_ThroughTheObserverCapture_RegistersTheSession()
    {
        // The capture side runs HandleStart's real expression GetCollectionFolders(item)
        // → CollectionFolder id in "N" format, pinning it in PRODUCTION code against the
        // "N"-formatted VirtualFolderInfo.ItemId (LibraryManager.GetVirtualFolderInfo,
        // Jellyfin source). The fake models the REAL tree (CollectionFolder under
        // UserRootFolder) — never the old Channel fantasy where GetTopParent() worked.
        Guid folderId = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { folderId.ToString("N") };
            cfg.EnabledUsers = new[] { alice.Id.ToString() }; // empty = NONE since the FIX-1011 bounce
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "lib-1", item: FakeLibraryParenting.MovieIn(folderId)));

            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("lib-1"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task DeepChainEpisode_ThroughTheObserverCapture_RegistersOnTheMediaLibrary()
    {
        // Episode → Season → Series → CollectionFolder: the capture resolves through the
        // item's REAL parent chain and gates on the library the episode lives in
        // (ItemTypes' Episodes default keeps the item-type gate open).
        Guid folderId = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(folderId);
        Episode episode = parenting.EpisodeIn(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { folderId.ToString("N") };
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "ep-1", item: episode));

            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("ep-1"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task UnselectedLibrary_ThroughTheObserverCapture_TheSessionIsInvisible()
    {
        Guid folderId = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { Guid.NewGuid().ToString("N") };
            cfg.EnabledUsers = new[] { alice.Id.ToString() }; // reject via the LIBRARY gate alone
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "lib-2", item: FakeLibraryParenting.MovieIn(folderId)));

            Assert.Null(world.Coordinator.GetPhase("lib-2"));
            Assert.Null(world.Status.Snapshot().NowWatching);

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EmptyLibrarySet_RejectsEvenAWellFormedCapture()
    {
        // Owner-ratified FIX-1011 bounce: empty EnabledLibraries = NONE. The capture may
        // resolve perfectly — with nothing picked, nothing reacts.
        Guid folderId = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = Array.Empty<string>();
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "lib-none", item: FakeLibraryParenting.MovieIn(folderId)));

            Assert.Null(world.Coordinator.GetPhase("lib-none"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task UnresolvableLibrary_TheCaptureDegradesToNoIds_TheSessionIsRejected()
    {
        // Strict fail-closed: the chain points nowhere resolvable → zero captured ids →
        // no picked library can ever match → the session is invisible. NEVER un-gated.
        Guid folderId = Guid.NewGuid();
        Guid limboFolderId = Guid.NewGuid(); // registered with no tree under it
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(folderId, limboFolderId);
        var orphan = FakeLibraryParenting.MovieIn(Guid.NewGuid()); // parent id no one resolves
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { folderId.ToString("N"), limboFolderId.ToString("N") };
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "orphan-1", item: orphan));

            Assert.Null(world.Coordinator.GetPhase("orphan-1"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task CaptureFailure_TheSessionIsRejected_TheHostPipelineSurvives()
    {
        // NFR: a library manager failure must never break the host pipeline. The raise
        // below would throw out of the event handler if HandleStart did not contain the
        // failure — and the session must land fail-closed (zero ids), never un-gated.
        Guid folderId = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(folderId);
        parenting.Library.GetCollectionFolders(Arg.Any<BaseItem>())
            .Returns(_ => throw new InvalidOperationException("canned library failure"));
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { folderId.ToString("N") };
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "broken-1", item: FakeLibraryParenting.MovieIn(folderId)));

            Assert.Null(world.Coordinator.GetPhase("broken-1"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    /* ---------------- multi-library items (any-of) ---------------- */

    [Fact]
    public async Task MultiLibraryItem_RegistersWhenAnyOfItsLibrariesIsPicked()
    {
        // An item can live in several collection folders; "react only to picked libraries"
        // holds as ANY-OF: one picked library is enough (owner wording ratification pending
        // — STRUCTURE §2g says "react only to picked libraries", which any-of preserves).
        Guid libA = Guid.NewGuid();
        Guid libB = Guid.NewGuid();
        Guid libC = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(libA, libB, libC);
        var movie = FakeLibraryParenting.MovieIn(libA);
        parenting.MemberOf(movie, libA, libB);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { libB.ToString("N") }; // only the SECOND library is picked
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "multi-1", item: movie));

            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("multi-1"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task MultiLibraryItem_RejectedWhenNoneOfItsLibrariesArePicked()
    {
        Guid libA = Guid.NewGuid();
        Guid libB = Guid.NewGuid();
        Guid libC = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(libA, libB, libC);
        var movie = FakeLibraryParenting.MovieIn(libA);
        parenting.MemberOf(movie, libA, libB);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { libC.ToString("N") }; // NOT one of the item's libraries
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "multi-2", item: movie));

            Assert.Null(world.Coordinator.GetPhase("multi-2"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task MultiLibraryItem_TheTickRecheckIsAnyOf_AliveWhileAnyLibraryStaysPicked()
    {
        // The per-tick re-check (WatchCoordinator.RunTickAsync) gates on the SAME id set
        // as the start gate: a mid-session config change must keep the session ticking
        // while ANY of its libraries stays picked — and stop it once NONE are. The tick's
        // position record (WatchLogRegistry) is what lands past the gate.
        using CoordinatorWorld world = new(cfg => cfg.EnabledLibraries = new[] { "lib-a", "lib-b" });
        world.StartSessionInLibraries("s1", TimeSpan.FromMinutes(10), new[] { "lib-a", "lib-b" });
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));

        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.True(PositionCount(world, "s1") > 0); // control: a picked-library session ticks

        // Deselect lib-a: lib-b still picked → any-of keeps the session alive.
        world.Config.Current.EnabledLibraries = new[] { "lib-b" };
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("s1"));
        int alive = PositionCount(world, "s1");
        Assert.True(alive > 1); // the re-check let the tick through

        // Deselect the last one: NONE of the item's libraries are picked — the strict
        // re-check stops the tick at the gate (no new position record).
        world.Config.Current.EnabledLibraries = new[] { "lib-c" };
        world.Clock.Advance(TimeSpan.FromSeconds(2));
        await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
        Assert.Equal(alive, PositionCount(world, "s1"));
    }

    /* ---------------- same-session re-starts (the stale-set edges) ---------------- */

    [Fact]
    public async Task SameSessionItemChange_RefreshesTheCapturedLibraries_TheTickRecheckFollowsTheNewItem()
    {
        // A client can report ONE PlaySessionId for consecutive items (why the observer
        // keeps the DeviceId:Item.Id fallback at all). The stored gate set must follow the
        // CURRENT item: after the queue advances to an item in ANOTHER library, the tick
        // recheck gates on the NEW item's libraries — a stale set would both mis-gate and
        // let item N-1's library keep the wrong media alive.
        Guid libA = Guid.NewGuid();
        Guid libB = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(libA, libB);
        var item1 = FakeLibraryParenting.MovieIn(libA);
        var item2 = FakeLibraryParenting.MovieIn(libB);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { libA.ToString("N"), libB.ToString("N") };
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "switch-1", item: item1));
            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("switch-1"));
            await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
            Assert.Equal(1, PositionCount(world, "switch-1")); // control: item1 ticks

            // Same play session id, NEXT item, the OTHER library.
            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "switch-1", item: item2));
            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("switch-1"));

            // Narrow to the NEW item's library only: the recheck must follow the refreshed
            // set ([libB]) — a stale [libA] set would block every tick from here.
            world.Config.Current.EnabledLibraries = new[] { libB.ToString("N") };
            world.Clock.Advance(TimeSpan.FromSeconds(2));
            await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
            Assert.Equal(2, PositionCount(world, "switch-1")); // refreshed set ticks

            // Narrow to the OLD item's library only: the recheck must now BLOCK — the
            // current item does not live there (a stale [libA] set would keep ticking).
            world.Config.Current.EnabledLibraries = new[] { libA.ToString("N") };
            world.Clock.Advance(TimeSpan.FromSeconds(2));
            await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
            Assert.Equal(2, PositionCount(world, "switch-1")); // gated on the CURRENT item

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task SameSessionReStart_RejectedByTheGate_EndsTheOldTrack()
    {
        // The gate speaks for the CURRENT item: when a same-session re-start lands on an
        // item outside every picked library, item1's track must END via the FULL stop
        // transition (track removed, registry end, Stopped signal — never a half-end), or
        // Codie keeps commenting on item1's media while item2 plays (§2g wrong-media
        // reactions). Movie logs clear on end (Q5) — nothing of item1 lingers to react to.
        Guid libA = Guid.NewGuid();
        Guid libB = Guid.NewGuid();
        User alice = MakeUser("alice");
        using var parenting = new FakeLibraryParenting(libA, libB);
        var item1 = FakeLibraryParenting.MovieIn(libA);
        var item2 = FakeLibraryParenting.MovieIn(libB);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { libA.ToString("N") }; // libB is NOT picked
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "zombie-1", item: item1));
            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("zombie-1"));
            await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
            Assert.Equal(1, PositionCount(world, "zombie-1")); // control: item1 ticks
            Assert.NotNull(world.Status.Snapshot().NowWatching);

            // The queue advances to an UNpicked library under the same play session id.
            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "zombie-1", item: item2));

            // The full stop transition: no live track, no reaction owner, nothing shown.
            Assert.Null(world.Coordinator.GetPhase("zombie-1"));
            Assert.Null(world.Registry.GetReactionOwner());
            Assert.Null(world.Status.Snapshot().NowWatching);

            // A tick after the rejection serves NOTHING: no position record survives
            // against item1's media and no reaction can fire on the zombie track.
            world.Clock.Advance(TimeSpan.FromSeconds(2));
            await world.Coordinator.RunTickAsync(world.Clock.UtcNow, CancellationToken.None);
            Assert.Equal(0, PositionCount(world, "zombie-1"));
            Assert.Empty(world.Sink.Requests);

            await observer.StopAsync(CancellationToken.None);
        }
    }

    /* ---------------- playlists (the owner's use case) ---------------- */

    [Fact]
    public async Task PlaylistItem_InAnEnabledLibrary_ReactionAllowed()
    {
        // Playlists hold LinkedChild references (Jellyfin's LinkedChildEntity: "Playlist to
        // tracks"; LibraryManager: playlists "never populate AncestorIds for those items") —
        // a playlist-reached item keeps its own library parent chain, so
        // GetCollectionFolders() resolves to the MEDIA's library and the STRICT library
        // gate passes.
        Guid folderId = Guid.NewGuid();
        User alice = MakeUser("alice");
        var playlistItem = FakeLibraryParenting.MovieIn(folderId);
        using var parenting = new FakeLibraryParenting(folderId);
        Assert.Equal(
            folderId.ToString("N"),
            parenting.Library.GetCollectionFolders(playlistItem).Single().Id.ToString("N")); // the capture expression

        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { folderId.ToString("N") };
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "pl-1", item: playlistItem));

            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("pl-1"));

            await observer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PlaylistItem_InADisabledLibrary_ReactionFiltered()
    {
        Guid folderId = Guid.NewGuid();
        User alice = MakeUser("alice");
        var playlistItem = FakeLibraryParenting.MovieIn(folderId);
        using var parenting = new FakeLibraryParenting(folderId);

        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library, cfg =>
        {
            cfg.EnabledLibraries = new[] { Guid.NewGuid().ToString("N") }; // NOT the media's library
            cfg.EnabledUsers = new[] { alice.Id.ToString() };
        });
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), ArgsFor(alice, "pl-2", item: playlistItem));

            Assert.Null(world.Coordinator.GetPhase("pl-2"));
            Assert.Null(world.Status.Snapshot().NowWatching);

            await observer.StopAsync(CancellationToken.None);
        }
    }
}
