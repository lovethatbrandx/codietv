using System.Net;
using Jellyfin.Plugin.CodieCompanion.Device;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Codie.Companion.Reactions;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §2h / F6 / F20: memory cards are opt-in (default off), one managed card is
/// written at start and removed at stop, and unpair deletes ONLY the cards this plugin owns.
/// </summary>
public class MemoryCardServiceTests
{
    private static SessionStateEvent StartedEvent() => new(
        SessionActivity.Started,
        "s1",
        "user-1",
        "Alex",
        new MediaItemInfo { Id = "item-1", Title = "Test Movie", Year = 1982 },
        TimeSpan.Zero);

    private static SessionStateEvent StoppedEvent() => StartedEvent() with { Activity = SessionActivity.Stopped };

    private static (FakeConfigSource Config, CannedDeviceHandler Http, SessionStateSignal Signal, DeviceClientFactory Factory, MemoryCardService Service) Build(bool enabled)
    {
        var config = new FakeConfigSource
        {
            Current = new PluginConfiguration
            {
                DeviceBaseUrl = "http://127.0.0.1:8081",
                LocalSecret = "secret",
                UserId = "user-1",
                MemoryCardsEnabled = enabled,
            },
        };
        var http = new CannedDeviceHandler()
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("GET", "/data/user/character/list", "{\"success\":true,\"data\":[{\"slot_number\":1,\"cloud_id\":\"char-1\"}]}")
            .Respond("PUT", "/memory/cards/", "{\"success\":true,\"data\":{}}");
        var signal = new SessionStateSignal();
        var factory = new DeviceClientFactory(config, http);
        var service = new MemoryCardService(config, factory, signal);
        return (config, http, signal, factory, service);
    }

    [Fact]
    public void DisabledByDefault_NoCardIsWrittenOnStart()
    {
        (FakeConfigSource _, CannedDeviceHandler http, SessionStateSignal signal, DeviceClientFactory factory, MemoryCardService service) = Build(enabled: false);
        using (factory)
        {
            using (service)
            {
                signal.Publish(StartedEvent());
            }
        }

        Assert.False(http.Saw("PUT", "/memory/cards/"), "MemoryCardsEnabled=false must never write (F6 default off)");
    }

    [Fact]
    public async Task Enabled_StartWritesTheManagedCard_StopRemovesIt()
    {
        (FakeConfigSource _, CannedDeviceHandler http, SessionStateSignal signal, DeviceClientFactory factory, MemoryCardService service) = Build(enabled: true);
        using (factory)
        {
            using (service)
            {
                signal.Publish(StartedEvent());
                await CoordinatorWorld.EventuallyAsync(() => http.Saw("PUT", "/memory/cards/codie-jf-watch"));

                Assert.True(
                    http.Requests.Any(r => r.Method == "PUT"
                        && r.Uri.Contains("/memory/cards/codie-jf-watch")
                        && r.Body.Contains("Test Movie")),
                    "the card content names what we're watching (F6)");

                signal.Publish(StoppedEvent());
                await CoordinatorWorld.EventuallyAsync(() => http.Saw("DELETE", "/memory/cards/codie-jf-watch"));
            }
        }
    }

    [Fact]
    public async Task UnpairCleanup_DeletesOnlyManagedCards()
    {
        (FakeConfigSource config, CannedDeviceHandler http, _, DeviceClientFactory factory, _) = Build(enabled: true);
        using (factory)
        {
            http.Respond(
                "GET",
                "/memory/cards",
                "{\"success\":true,\"data\":{\"cards\":[{\"id\":\"codie-jf-watch\",\"category\":\"codie-jf\",\"characterId\":\"char-1\"},{\"id\":\"their-card\",\"characterId\":\"char-1\"}],\"total\":2,\"page\":1,\"total_pages\":1}}");

            using (DeviceClientSet set = DeviceClientFactory.Build(config.Current, http))
            {
                await MemoryCardService.DeleteManagedCardsAsync(set, config.Current, CancellationToken.None);
            }

            Assert.True(http.Saw("DELETE", "/cards/codie-jf-watch"));
            Assert.False(http.Saw("DELETE", "/cards/their-card"), "cards we do not own survive unpair");
        }
    }

    [Fact]
    public async Task UninstallCleanup_IsTheSameIdempotentPath()
    {
        (FakeConfigSource config, CannedDeviceHandler http, _, DeviceClientFactory factory, _) = Build(enabled: true);
        using (factory)
        {
            http.Respond(
                "GET",
                "/memory/cards",
                "{\"success\":true,\"data\":{\"cards\":[{\"id\":\"codie-jf-watch\",\"category\":\"codie-jf\",\"characterId\":\"char-1\"}],\"total\":1,\"page\":1,\"total_pages\":1}}");

            // The plugin's OnUninstalling runs exactly this static path (F20).
            using (DeviceClientSet set = DeviceClientFactory.Build(config.Current, http))
            {
                await MemoryCardService.DeleteManagedCardsAsync(set, config.Current, CancellationToken.None);
                await MemoryCardService.DeleteManagedCardsAsync(set, config.Current, CancellationToken.None); // idempotent
            }

            Assert.True(http.Saw("DELETE", "/cards/codie-jf-watch"));
        }
    }

    [Fact]
    public async Task UnpairCleanup_ResolvedCharacterIdRidesEveryDelete_AndResolutionPrecedesIt()
    {
        (FakeConfigSource config, CannedDeviceHandler http, _, DeviceClientFactory factory, _) = Build(enabled: true);
        using (factory)
        {
            http.Respond(
                "GET",
                "/memory/cards",
                "{\"success\":true,\"data\":{\"cards\":["
                + "{\"id\":\"codie-jf-watch\",\"category\":\"codie-jf\",\"characterId\":\"char-1\"},"
                + "{\"id\":\"codie-jf-other\",\"category\":\"codie-jf\",\"characterId\":\"char-1\"},"
                + "{\"id\":\"their-card\",\"characterId\":\"char-1\"}],\"total\":3,\"page\":1,\"total_pages\":1}}");

            using (DeviceClientSet set = DeviceClientFactory.Build(config.Current, http))
            {
                await MemoryCardService.DeleteManagedCardsAsync(set, config.Current, CancellationToken.None);
            }

            List<(string Method, string Uri, string Body)> requests = http.Requests.ToList();
            int resolvedAt = requests.FindIndex(r => r.Uri.Contains("/character/list"));
            int deletedAt = requests.FindIndex(r => r.Method == "DELETE");
            Assert.True(resolvedAt >= 0, "the device character id must be resolved");
            Assert.True(deletedAt > resolvedAt, "no delete may run before the character id is resolved (device 400s without it)");

            var deletes = requests.Where(r => r.Method == "DELETE").ToList();
            Assert.Equal(2, deletes.Count); // managed id + the prefix sweep
            Assert.All(deletes, d => Assert.Contains("characterId=char-1", d.Uri));
            Assert.DoesNotContain(deletes, d => d.Uri.Contains("/cards/their-card")); // cards we do not own survive
        }
    }

    [Fact]
    public async Task UnpairCleanup_UnresolvableCharacter_SkipsCleanupWithoutFailing()
    {
        // No slot/character responders: the canned default envelope resolves to no character.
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
        var http = new CannedDeviceHandler();

        using DeviceClientSet set = DeviceClientFactory.Build(config.Current, http);
        await MemoryCardService.DeleteManagedCardsAsync(set, config.Current, CancellationToken.None); // must not throw

        Assert.DoesNotContain(http.Requests, r => r.Method == "DELETE");
    }

    [Fact]
    public async Task UnpairCleanup_ManagedCardGone_IsSwallowed_Idempotent()
    {
        (FakeConfigSource config, CannedDeviceHandler http, _, DeviceClientFactory factory, _) = Build(enabled: true);
        using (factory)
        {
            http.Respond(
                "GET",
                "/memory/cards",
                "{\"success\":true,\"data\":{\"cards\":[{\"id\":\"codie-jf-watch\",\"category\":\"codie-jf\",\"characterId\":\"char-1\"}],\"total\":1,\"page\":1,\"total_pages\":1}}");
            http.Respond("DELETE", "/memory/cards/", string.Empty, HttpStatusCode.NotFound);

            using (DeviceClientSet set = DeviceClientFactory.Build(config.Current, http))
            {
                await MemoryCardService.DeleteManagedCardsAsync(set, config.Current, CancellationToken.None);
            }

            Assert.Equal(1, http.Count("DELETE", "/cards/codie-jf-watch")); // NotFound swallowed, cleanup idempotent
        }
    }
}
