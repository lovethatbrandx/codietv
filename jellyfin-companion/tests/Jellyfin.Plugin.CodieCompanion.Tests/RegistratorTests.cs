using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Jellyfin.Plugin.CodieCompanion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Status;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.2 / §2a: the Registrator is the composition root — resolving each seam
/// twice must hand back the SAME instance (one global cadence policy, one registry, one
/// status publisher, one signal per server, never per-session or per-request).
/// </summary>
public class RegistratorTests
{
    private static ServiceProvider BuildHost()
    {
        var services = new ServiceCollection();
        new Registrator().RegisterServices(services, null!);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void CadencePolicy_IsTheSingleGlobalInstance()
    {
        using ServiceProvider host = BuildHost();

        ICadencePolicy first = host.GetRequiredService<ICadencePolicy>();
        ICadencePolicy second = host.GetRequiredService<ICadencePolicy>();

        Assert.Same(first, second);
    }

    [Fact]
    public void WatchLogRegistry_IsTheSingleGlobalInstance()
    {
        using ServiceProvider host = BuildHost();

        Assert.Same(
            host.GetRequiredService<WatchLogRegistry>(),
            host.GetRequiredService<WatchLogRegistry>());
    }

    [Fact]
    public void StatusPublisher_IsTheSingleGlobalInstance()
    {
        using ServiceProvider host = BuildHost();

        Assert.Same(
            host.GetRequiredService<IRuntimeStatusPublisher>(),
            host.GetRequiredService<IRuntimeStatusPublisher>());
    }

    [Fact]
    public void SessionStateSignal_IsTheSingleGlobalInstance()
    {
        using ServiceProvider host = BuildHost();

        Assert.Same(
            host.GetRequiredService<SessionStateSignal>(),
            host.GetRequiredService<SessionStateSignal>());
    }

    [Fact]
    public void SessionStateSignal_WiresHandlerFailuresToTheHostLogger_WhenOneExists()
    {
        var services = new ServiceCollection();
        var capture = new CapturingLoggerProvider();
        services.AddLogging(builder => builder.AddProvider(capture));
        new Registrator().RegisterServices(services, null!);
        using ServiceProvider host = services.BuildServiceProvider();

        SessionStateSignal signal = host.GetRequiredService<SessionStateSignal>();
        using IDisposable subscription = signal.Subscribe(_ => throw new InvalidOperationException("handler blew up"));
        var sent = new SessionStateEvent(
            SessionActivity.Started,
            SessionId: "s1",
            UserId: "user-1",
            UserName: null,
            Item: new MediaItemInfo { Id = "movie-1", Title = "Blade Runner" },
            Position: null);

        signal.Publish(sent);

        // The Registrator's factory must route the failure to the host logger's
        // "CodieCompanion.SessionState" channel — not swallow it, not rethrow it.
        (string Category, LogLevel Level, Exception? Exception) record = Assert.Single(capture.Records);
        Assert.Equal("CodieCompanion.SessionState", record.Category);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.IsType<InvalidOperationException>(record.Exception);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<(string Category, LogLevel Level, Exception? Exception)> Records { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger : ILogger
        {
            private readonly CapturingLoggerProvider _owner;
            private readonly string _category;

            public CapturingLogger(CapturingLoggerProvider owner, string category)
            {
                _owner = owner;
                _category = category;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
                => _owner.Records.Add((_category, logLevel, exception));
        }
    }

    private static ServiceProvider BuildFullHost()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        // Jellyfin host services the composition root consumes (the real server provides
        // these; tests hand in NSubstitute doubles).
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Session.ISessionManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Library.ILibraryManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Library.IMediaSourceManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Common.Configuration.IConfigurationManager>());
        var serverConfig = Substitute.For<MediaBrowser.Controller.Configuration.IServerConfigurationManager>();
        serverConfig.Configuration.Returns(new MediaBrowser.Model.Configuration.ServerConfiguration());
        services.AddSingleton(serverConfig);
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Library.IUserManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Model.Globalization.ILocalizationManager>());

        new Registrator().RegisterServices(services, null!);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void HostedServices_ResolveToTheSameSingletons()
    {
        using ServiceProvider host = BuildFullHost();

        var hosted = host.GetServices<IHostedService>().ToList();

        WatchCoordinator coordinator = host.GetRequiredService<WatchCoordinator>();
        PlaybackObserver observer = host.GetRequiredService<PlaybackObserver>();
        Device.ToolIntegrationHost toolHost = host.GetRequiredService<Device.ToolIntegrationHost>();

        Assert.Contains(hosted, s => ReferenceEquals(s, coordinator)); // §2a: ONE cadence loop
        Assert.Contains(hosted, s => ReferenceEquals(s, observer));
        Assert.Contains(hosted, s => ReferenceEquals(s, toolHost));
        Assert.Same(coordinator, host.GetRequiredService<WatchCoordinator>());
    }

    [Fact]
    public void DeviceSingletons_ResolveOnce()
    {
        using ServiceProvider host = BuildFullHost();

        Assert.Same(host.GetRequiredService<Device.TurnLock>(), host.GetRequiredService<Device.TurnLock>());
        Assert.Same(host.GetRequiredService<Device.DeviceClientFactory>(), host.GetRequiredService<Device.DeviceClientFactory>());
        Assert.Same(host.GetRequiredService<Device.DevicePairingService>(), host.GetRequiredService<Device.DevicePairingService>());
        Assert.Same(host.GetRequiredService<Device.IConversationContextFeed>(), host.GetRequiredService<Device.IConversationContextFeed>());
        Assert.Same(host.GetRequiredService<IReactionSink>(), host.GetRequiredService<IReactionSink>());
    }

    [Fact]
    public void FullGraph_IncludingTheController_Resolves()
    {
        using ServiceProvider host = BuildFullHost();

        // The controller is activated by MVC through this same collection — resolving it
        // here proves every constructor dependency is wired.
        Api.CodieApiController controller = host.GetRequiredService<Api.CodieApiController>();
        Assert.NotNull(controller);
    }

    [Fact]
    public async Task HostedGraph_ForcesMemoryCardResolution_TheSessionSignalGetsItsCardWriter()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        // Jellyfin host services the composition root consumes (the real server provides
        // these; tests hand in NSubstitute doubles).
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Session.ISessionManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Library.ILibraryManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Library.IMediaSourceManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Common.Configuration.IConfigurationManager>());
        var serverConfig = Substitute.For<MediaBrowser.Controller.Configuration.IServerConfigurationManager>();
        serverConfig.Configuration.Returns(new MediaBrowser.Model.Configuration.ServerConfiguration());
        services.AddSingleton(serverConfig);
        services.AddSingleton(Substitute.For<MediaBrowser.Controller.Library.IUserManager>());
        services.AddSingleton(Substitute.For<MediaBrowser.Model.Globalization.ILocalizationManager>());

        new Registrator().RegisterServices(services, null!);

        // F6 is opt-in and the live config lives on the plugin instance (absent in tests),
        // so the graph sees an explicit paired, cards-on configuration. Last registration wins.
        var config = new FakeConfigSource
        {
            Current = new PluginConfiguration
            {
                DeviceBaseUrl = "http://127.0.0.1:8081",
                LocalSecret = "secret",
                UserId = "user-1",
                MemoryCardsEnabled = true,
            },
        };
        services.AddSingleton<IConfigSource>(config);
        var http = new CannedDeviceHandler()
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("GET", "/data/user/character/list", "{\"success\":true,\"data\":[{\"slot_number\":1,\"cloud_id\":\"char-1\"}]}")
            .Respond("PUT", "/memory/cards/", "{\"success\":true,\"data\":{}}");
        services.AddSingleton<HttpMessageHandler>(http);

        using ServiceProvider host = services.BuildServiceProvider();

        // What the server resolves at boot: the hosted graph + MVC's controller. Nothing
        // else may construct MemoryCardService for this assertion to mean anything.
        host.GetServices<IHostedService>();
        host.GetRequiredService<Api.CodieApiController>();

        // The signal's card writer exists only if MemoryCardService was constructed —
        // its constructor is what subscribes, and only the hosted registration forces
        // that constructor (MS.DI is lazy; an injected-nowhere singleton never runs).
        host.GetRequiredService<SessionStateSignal>().Publish(new SessionStateEvent(
            SessionActivity.Started,
            "s1",
            "user-1",
            "Alex",
            new MediaItemInfo { Id = "item-1", Title = "Test Movie", Year = 1982 },
            TimeSpan.Zero));

        await CoordinatorWorld.EventuallyAsync(() => http.Saw("PUT", "/memory/cards/codie-jf-watch"));

        // Full-graph sanity: every registered singleton still resolves (open generics are
        // skipped — GetService(IOptions<>) etc. must be closed by a real consumer).
        foreach (ServiceDescriptor descriptor in services)
        {
            if (descriptor.Lifetime == ServiceLifetime.Singleton && !descriptor.ServiceType.IsGenericTypeDefinition)
            {
                Assert.NotNull(host.GetService(descriptor.ServiceType));
            }
        }
    }
}
