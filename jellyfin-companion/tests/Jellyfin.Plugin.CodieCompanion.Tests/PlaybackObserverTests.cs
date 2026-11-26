using Jellyfin.Plugin.CodieCompanion.Playback;
using Jellyfin.Data.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.4: the observer maps ISessionManager events onto the coordinator and
/// recovers a session that started BEFORE the plugin loaded (first progress adopts it).
/// </summary>
public class PlaybackObserverTests
{
    private static PlaybackProgressEventArgs Args(
        string playSessionId,
        bool paused,
        long positionTicks,
        BaseItem? item = null,
        string deviceId = "device-1")
        => new()
        {
            Item = item ?? new Movie { Id = Guid.NewGuid(), Name = "Test Movie", ProductionYear = 1982 },
            PlaySessionId = playSessionId,
            PlaybackPositionTicks = positionTicks,
            IsPaused = paused,
            DeviceId = deviceId,
            MediaSourceId = "source-1",
            Users = new List<User> { new("alice", "auth-provider", "password-reset-provider") },
        };

    private static (CoordinatorWorld World, ISessionManager Sessions, PlaybackObserver Observer) Build()
    {
        var world = new CoordinatorWorld();
        var sessions = Substitute.For<ISessionManager>();
        var observer = new PlaybackObserver(sessions, world.Coordinator);
        return (world, sessions, observer);
    }

    [Fact]
    public async Task StartPauseResumeStop_DriveTheCoordinator()
    {
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build();
        using (world)
            await observer.StartAsync(CancellationToken.None);

        sessions.PlaybackStart += Raise.EventWith(new object(), Args("play-1", paused: false, 1000));
        Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("play-1"));

        sessions.PlaybackProgress += Raise.EventWith(new object(), Args("play-1", paused: true, 2000));
        Assert.Equal(SessionPhase.Suspended, world.Coordinator.GetPhase("play-1"));

        sessions.PlaybackProgress += Raise.EventWith(new object(), Args("play-1", paused: false, 3000));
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
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build();
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            // The plugin was installed while the movie was already playing: no
            // PlaybackStart will ever arrive — the first progress recovers the session.
            sessions.PlaybackProgress += Raise.EventWith(new object(), Args("play-2", paused: false, 5000));

            Assert.Equal(SessionPhase.Watching, world.Coordinator.GetPhase("play-2"));
            Assert.Equal("play-2", world.Registry.GetReactionOwner());
        }
    }

    [Fact]
    public async Task Start_RejectsSessionsOutsideTheEnabledUsers()
    {
        (CoordinatorWorld world, ISessionManager sessions, PlaybackObserver observer) = Build();
        world.Config.Current.EnabledUsers = new[] { "someone-else" };
        using (world)
        {
            await observer.StartAsync(CancellationToken.None);

            sessions.PlaybackStart += Raise.EventWith(new object(), Args("play-3", paused: false, 0));

            Assert.Null(world.Coordinator.GetPhase("play-3")); // filtered out — Codie watches nothing
        }
    }
}
