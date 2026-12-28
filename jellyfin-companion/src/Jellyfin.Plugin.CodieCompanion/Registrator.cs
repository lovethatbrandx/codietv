using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Core.Api;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using Codie.Companion.Core.Playback;
using Codie.Companion.Core.Reactions;
using Codie.Companion.Core.Status;
using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Adapters;
using Jellyfin.Plugin.CodieCompanion.Api;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Playback;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CodieCompanion
{
    /// <summary>
    /// Composition root: DI wiring for the plugin (WAVE3-SPEC §1.1). The parameterless
    /// constructor is required by IPluginServiceRegistrator (PLATFORM-NOTES §3); hosted
    /// services are separate classes, never this one.
    /// </summary>
    public sealed class Registrator : IPluginServiceRegistrator
    {
        /// <summary>
        /// Decision 7 (ratified, PLEX-ARCHITECTURE §3.2): the text-only TestReaction
        /// diagnostic — the EXACT sentence the pre-extraction coordinator constant sent,
        /// now injected into the shared coordinator because no host-branded string may
        /// live in Core. The Plex host passes its own ratified wording instead.
        /// </summary>
        internal const string DiagnosticPrompt =
            "Test message from your Jellyfin server: reply with one short sentence confirming you received this.";

        /// <summary>
        /// Registers the plugin's shared seams and services (WAVE3-SPEC §1). Every
        /// registration is a SINGLETON by design: one cadence policy, one status publisher,
        /// one turn lock and one cadence loop exist per server (§2a/§2d — device-level
        /// state, never per-session). Hosted services are registered against the SAME
        /// singleton instance the consumers resolve, so there is exactly one of each.
        /// </summary>
        /// <param name="serviceCollection">The server's service collection.</param>
        /// <param name="applicationHost">The server application host.</param>
        public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        {
            // ---- config + status seams (§1.2) ----
            serviceCollection.AddSingleton<IConfigSource, PluginConfigSource>();
            serviceCollection.AddSingleton<IRuntimeStatusPublisher, RuntimeStatusPublisher>();
            serviceCollection.AddSingleton<SessionStateSignal>(provider =>
            {
                // Handler failures go to the host logger when one exists (tests build a bare
                // service collection and get the fail-silent null reporter).
                ILoggerFactory? loggerFactory = provider.GetService<ILoggerFactory>();
                if (loggerFactory is null)
                {
                    return new SessionStateSignal();
                }

                ILogger logger = loggerFactory.CreateLogger("CodieCompanion.SessionState");
                return new SessionStateSignal(ex => logger.LogWarning(ex, "Session-state handler failed"));
            });

            // ---- cadence: ONE global policy (§2a), config-rebinding (§2f) ----
            serviceCollection.AddSingleton<ICadencePolicy>(provider =>
                new ConfigCadencePolicy(() => provider.GetRequiredService<IConfigSource>().Current));

            // ---- watch logs: registry owns per-session logs (§1.2 / Q5) ----
            serviceCollection.AddSingleton(provider => new WatchLogRegistry(
                options: null,
                optionsFactory: () => OptionSnapshot
                    .From(provider.GetRequiredService<IConfigSource>().Current, "en")
                    .WatchLog));

            // ---- device plumbing ----
            serviceCollection.AddSingleton<DeviceClientFactory>();
            serviceCollection.AddSingleton<TurnLock>();
            serviceCollection.AddSingleton<IDeviceGate, TurnLockDeviceGate>();
            serviceCollection.AddSingleton<MemoryCardService>();

            // Hosted registration forces the FIRST RESOLUTION of MemoryCardService: MS.DI
            // is lazy, so an injected-nowhere singleton is never constructed and never
            // subscribes to the session-state signal (F6 cards would never be written).
            serviceCollection.AddHostedService(provider => provider.GetRequiredService<MemoryCardService>());
            serviceCollection.AddSingleton<DevicePairingService>();
            serviceCollection.AddSingleton<IConversationContextFeed, ContextFeedService>();
            serviceCollection.AddSingleton<ReactionSinkImpl>();
            serviceCollection.AddSingleton<IReactionSink>(provider => provider.GetRequiredService<ReactionSinkImpl>());

            // ---- capture stack (STRUCTURE §3: plugin adapts through Capture's seams) ----
            serviceCollection.AddSingleton<IClock>(SystemClock.Instance);
            serviceCollection.AddSingleton<IPathSubstitutor, JellyfinPathSubstitutor>();
            serviceCollection.AddSingleton<IFfmpegLocator, ConfigFfmpegLocator>();
            serviceCollection.AddSingleton(provider =>
                new JellyfinCaptureLogger(
                    provider.GetRequiredService<ILoggerFactory>().CreateLogger("CodieCompanion.Capture")));

            // ONE shared grab gate (§1.2 ≤ 1 concurrent ffmpeg): the frame extractor and the
            // subtitle provider must resolve the SAME SemaphoreSlim instance.
            serviceCollection.AddSingleton(_ => new SemaphoreSlim(1, 1));
            serviceCollection.AddSingleton<IProcessRunner>(_ => new SystemProcessRunner());
            serviceCollection.AddSingleton(provider => new FfmpegFrameExtractor(
                provider.GetRequiredService<IFfmpegLocator>(),
                provider.GetRequiredService<IProcessRunner>(),
                provider.GetRequiredService<SemaphoreSlim>()));
            serviceCollection.AddSingleton<IFrameExtractor>(provider => provider.GetRequiredService<FfmpegFrameExtractor>());
            serviceCollection.AddSingleton(provider =>
            {
                CodieSettings cfg = provider.GetRequiredService<IConfigSource>().Current;
                string cacheDir = string.IsNullOrWhiteSpace(cfg.CacheDirOverride)
                    ? Path.Combine(CodieCompanionPlugin.Instance?.DataFolderPath ?? Path.GetTempPath(), "subtitle-cache")
                    : cfg.CacheDirOverride;
                return new SubtitleWindowProvider(
                    provider.GetRequiredService<IFfmpegLocator>(),
                    provider.GetRequiredService<IProcessRunner>(),
                    cacheDir,
                    provider.GetRequiredService<SemaphoreSlim>(),
                    provider.GetRequiredService<IPathSubstitutor>(),
                    provider.GetRequiredService<JellyfinCaptureLogger>());
            });
            serviceCollection.AddSingleton<ISubtitleWindowProvider>(provider => provider.GetRequiredService<SubtitleWindowProvider>());

            // ---- playback pipeline (§1.4 / §2) ----
            // The observer owns the Jellyfin→shared mapping (PLEX-ARCHITECTURE §2.5), so
            // the resolver registration stays for the OBSERVER — the coordinator itself no
            // longer takes one (§3.1).
            serviceCollection.AddSingleton<IMediaSourceResolver, JellyfinMediaSourceResolver>();
            // Built by hand: the shared coordinator requires the host's diagnostic prompt
            // (§3.2) — MS.DI cannot inject a string.
            serviceCollection.AddSingleton(provider => new WatchCoordinator(
                provider.GetRequiredService<WatchLogRegistry>(),
                provider.GetRequiredService<SessionStateSignal>(),
                provider.GetRequiredService<IRuntimeStatusPublisher>(),
                provider.GetRequiredService<IConfigSource>(),
                provider.GetRequiredService<ISubtitleWindowProvider>(),
                provider.GetRequiredService<IFrameExtractor>(),
                provider.GetRequiredService<IReactionSink>(),
                provider.GetRequiredService<IConversationContextFeed>(),
                provider.GetRequiredService<IDeviceGate>(),
                provider.GetRequiredService<ICadencePolicy>(),
                DiagnosticPrompt,
                provider.GetRequiredService<TurnLock>(),
                provider.GetRequiredService<DeviceClientFactory>(),
                provider.GetRequiredService<IClock>(),
                provider.GetService<DevicePairingService>(),
                provider.GetService<ILogger<WatchCoordinator>>()));
            serviceCollection.AddHostedService(provider => provider.GetRequiredService<WatchCoordinator>());
            serviceCollection.AddSingleton<PlaybackObserver>();
            serviceCollection.AddHostedService(provider => provider.GetRequiredService<PlaybackObserver>());

            // ---- shared API services (§3.4: both hosts answer identically) ----
            serviceCollection.AddSingleton<IOptionsCatalog, JellyfinOptionsCatalog>();
            serviceCollection.AddSingleton<OptionsService>();
            serviceCollection.AddSingleton<CompanionActions>();

            // ---- executor WS (§1.6 / §2e) ----
            serviceCollection.AddSingleton<ToolIntegrationHost>();
            serviceCollection.AddHostedService(provider => provider.GetRequiredService<ToolIntegrationHost>());

            // CodieApiController is activated by MVC from this collection (transient, ctor
            // injection over the singletons above) — never registered as a singleton.
            serviceCollection.AddTransient<CodieApiController>();
            serviceCollection.AddTransient<CodieUiAssetsController>();
        }
    }
}
