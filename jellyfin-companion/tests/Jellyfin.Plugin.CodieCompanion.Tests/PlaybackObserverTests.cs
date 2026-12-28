using Jellyfin.Plugin.CodieCompanion.Playback;
using Codie.Companion.Core.Playback;
using Jellyfin.Data.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.4: the observer maps ISessionManager events onto the coordinator and
/// recovers a session that started BEFORE the plugin loaded (first progress adopts it).
/// </summary>
[Collection("BaseItemLibraryManager")] // shared process-wide static: BaseItem.LibraryManager
public class PlaybackObserverTests
{
    private static readonly User Alice = new("alice", "auth-provider", "password-reset-provider") { Id = Guid.NewGuid() };

    private static PlaybackProgressEventArgs Args(
        string playSessionId,
        bool paused,
        long positionTicks,
        Guid libraryFolderId,
        string deviceId = "device-1")
        => new()
        {
            Item = FakeLibraryParenting.MovieIn(libraryFolderId),
            PlaySessionId = playSessionId,
            PlaybackPositionTicks = positionTicks,
            IsPaused = paused,
            DeviceId = deviceId,
            MediaSourceId = "source-1",
            Users = new List<User> { Alice },
        };

    private static (CoordinatorWorld World, ISessionManager Sessions, PlaybackObserver Observer) Build(
        ILibraryManager libraries)
    {
        var world = new CoordinatorWorld();
        var sessions = Substitute.For<ISessionManager>();
        var observer = new PlaybackObserver(sessions, libraries, world.Resolver, world.Coordinator);
        return (world, sessions, observer);
    }

    [Fact]
    public async Task StartPauseResumeStop_DriveTheCoordinator()
    {
        Guid folderId = Guid.NewGuid();
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library);
        world.Config.Current.EnabledUsers = new[] { Alice.Id.ToString() }; // empty = NONE since the FIX-1011 bounce
        world.Config.Current.EnabledLibraries = new[] { folderId.ToString("N") }; // strict: the capture must resolve
        using (world)
            await observer.StartAsync(CancellationToken.None);

        sessions.PlaybackStart += Raise.EventWith(new object(), Args("play-1", paused: false, 1000, folderId));
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("play-1"));

        sessions.PlaybackProgress += Raise.EventWith(new object(), Args("play-1", paused: true, 2000, folderId));
        Assert.Equal(SessionPhase.Suspended, world.Coordinator.GetPhase("play-1"));

        sessions.PlaybackProgress += Raise.EventWith(new object(), Args("play-1", paused: false, 3000, folderId));
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("play-1"));

        sessions.PlaybackStopped += Raise.EventWith(
            new object(),
            new PlaybackStopEventArgs { PlaybackPositionTicks = 4000, PlaySessionId = "play-1", DeviceId = "device-1" });
        Assert.Null(world.Coordinator.GetPhase("play-1"));

        await observer.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task FirstProgressWithoutAStart_AdoptsTheMidPlaybackSession()
    {
        Guid folderId = Guid.NewGuid();
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library);
        world.Config.Current.EnabledUsers = new[] { Alice.Id.ToString() }; // empty = NONE since the FIX-1011 bounce
        world.Config.Current.EnabledLibraries = new[] { folderId.ToString("N") }; // strict: the capture must resolve
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            // The plugin was installed while the movie was already playing: no
            // PlaybackStart will ever arrive — the first progress recovers the session.
            sessions.PlaybackProgress += Raise.EventWith(new object(), Args("play-2", paused: false, 5000, folderId));

            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("play-2"));
            Assert.Equal("play-2", world.Registry.GetReactionOwner());
        }
    }

    [Fact]
    public async Task Start_RejectsSessionsOutsideTheEnabledUsers()
    {
        // The library gate is OPEN — the rejection must come from the USER gate alone.
        Guid folderId = Guid.NewGuid();
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library);
        world.Config.Current.EnabledUsers = new[] { "someone-else" };
        world.Config.Current.EnabledLibraries = new[] { folderId.ToString("N") };
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), Args("play-3", paused: false, 0, folderId));

            Assert.Null(world.Coordinator.GetPhase("play-3")); // filtered out — Codie watches nothing
        }
    }

    [Fact]
    public async Task ResolverThrow_DegradesToNullSource_TheSessionIsNeverDropped()
    {
        // PLEX-ARCHITECTURE §3.1 (observer obligation 1): a resolver that THROWS must
        // degrade to a null source with a log — never drop the session. Fail-to-silence,
        // not fail-to-invisible: the track registers and the coordinator stays live.
        Guid folderId = Guid.NewGuid();
        using var parenting = new FakeLibraryParenting(folderId);
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build(parenting.Library);
        world.Resolver.ThrowOnResolve = true;
        world.Config.Current.EnabledUsers = new[] { Alice.Id.ToString() };
        world.Config.Current.EnabledLibraries = new[] { folderId.ToString("N") };
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), Args("play-9", paused: false, 1000, folderId));

            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("play-9"));
            Assert.Equal("play-9", world.Registry.GetReactionOwner());
            Assert.Equal(1, world.Resolver.ResolveCount);

            await observer.StopAsync(CancellationToken.None);
        }
    }
}
