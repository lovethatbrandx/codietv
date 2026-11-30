using Codie.Companion.Capture;
using Jellyfin.Plugin.CodieCompanion.Playback;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// FIX-1011: GetStaticMediaSources' 10.10 signature carries the moved Jellyfin user type in
/// its optional user parameter — the resolver therefore calls it reflectively by name. These
/// tests pin that the reflected path still resolves sources against the real interface shape
/// (the assembly-metadata guard pins that no compile-time bind reappears).
/// </summary>
public class JellyfinMediaSourceResolverTests
{
    [Fact]
    public void Resolve_ReadsStaticSourcesThroughTheReflectedCall()
    {
        var manager = Substitute.For<IMediaSourceManager>();
        manager.GetStaticMediaSources(Arg.Any<BaseItem>(), false, null!).Returns(new List<MediaSourceInfo>
        {
            new() { Id = "src-1", Path = "/media/movie.mkv", Container = "mkv", RunTimeTicks = 42 },
        });
        var library = Substitute.For<ILibraryManager>();
        library.GetPathAfterNetworkSubstitution("/media/movie.mkv", Arg.Any<BaseItem>()).Returns("/mapped/movie.mkv");
        var resolver = new JellyfinMediaSourceResolver(manager, library);

        MediaSourceRef? result = resolver.Resolve(
            new Movie { Id = Guid.NewGuid(), Name = "Test Movie", ProductionYear = 1982 },
            "src-1");

        Assert.NotNull(result);
        Assert.Equal("/mapped/movie.mkv", result!.Path);
        Assert.Equal("mkv", result.Container);
        Assert.Equal(TimeSpan.FromTicks(42), result.Duration);
    }

    [Fact]
    public void Resolve_WithoutAnySource_IsNull()
    {
        var manager = Substitute.For<IMediaSourceManager>();
        manager.GetStaticMediaSources(Arg.Any<BaseItem>(), false, null!).Returns(new List<MediaSourceInfo>());
        var resolver = new JellyfinMediaSourceResolver(manager, Substitute.For<ILibraryManager>());

        MediaSourceRef? result = resolver.Resolve(
            new Movie { Id = Guid.NewGuid(), Name = "Test Movie", ProductionYear = 1982 },
            null);

        Assert.Null(result);
    }
}
