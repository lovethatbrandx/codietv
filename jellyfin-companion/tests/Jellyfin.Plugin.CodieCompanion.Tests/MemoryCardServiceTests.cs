using System.Net;
using Codie.Code27.Http;
using Codie.Companion.Core.Device;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Playback;
using Codie.Companion.Reactions;
using Microsoft.Extensions.Logging;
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

    private static (FakeConfigSource Config, CannedDeviceHandler Http, SessionStateSignal Signal, DeviceClientFactory Factory, MemoryCardService Service) Build(
        bool enabled,
        Action<CannedDeviceHandler>? respondPut = null,
        ILogger<MemoryCardService>? log = null)
    {
        var config = new FakeConfigSource
        {
            Current = new CodieSettings
            {
                DeviceBaseUrl = "http://127.0.0.1:8081",
                LocalSecret = "secret",
                UserId = "user-1",
                MemoryCardsEnabled = enabled,
            },
        };
        var http = new CannedDeviceHandler()
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("GET", "/data/user/character/list", "{\"success\":true,\"data\":[{\"slot_number\":1,\"cloud_id\":\"char-1\"}]}");
        if (respondPut is null)
        {
            http.Respond("PUT", "/memory/cards/", "{\"success\":true,\"data\":{}}");
        }
        else
        {
            respondPut(http);
        }

        var signal = new SessionStateSignal();
        var factory = new DeviceClientFactory(config, http);
        var service = new MemoryCardService(config, factory, signal, log);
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
            Current = new CodieSettings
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

    // --- Firmware 1.6.0 has NO memory-card create route (live-probed): the write can never
    // --- succeed — degrade to ONE warning per process, keep attempting the PUT, keep the
    // --- catch-all for every other failure exactly as it was.

    /// <summary>Settle window: the write runs on the background pool, so a follow-up log line needs time to land before it is counted.</summary>
    private const int SettleDelayMs = 150;

    private static async Task StartTwiceAndWaitForTwoPutsAsync(SessionStateSignal signal, CannedDeviceHandler http)
    {
        signal.Publish(StartedEvent());
        await CoordinatorWorld.EventuallyAsync(() => http.Count("PUT", "/memory/cards/codie-jf-watch") >= 1);
        signal.Publish(StartedEvent());
        await CoordinatorWorld.EventuallyAsync(() => http.Count("PUT", "/memory/cards/codie-jf-watch") >= 2);
        await Task.Delay(SettleDelayMs); // settle: a would-be follow-up warning must have landed before the assertions count them
    }

    [Fact]
    public async Task Write_NotFound_LogsExactlyOneWarning_NoException_AndStillAttemptsEachStart()
    {
        var log = new RecordingLogger();
        (FakeConfigSource _, CannedDeviceHandler http, SessionStateSignal signal, DeviceClientFactory factory, MemoryCardService service) =
            Build(
                enabled: true,
                respondPut: h => h.Respond(
                    "PUT",
                    "/memory/cards/",
                    "{\"message\":\"memory card not found\"}",
                    HttpStatusCode.NotFound),
                log: log);

        using (factory)
        {
            using (service)
            {
                await StartTwiceAndWaitForTwoPutsAsync(signal, http);
            }
        }

        Assert.Equal(2, http.Count("PUT", "/memory/cards/codie-jf-watch")); // the PUT is still attempted every start
        var warnings = log.Warnings;
        Assert.Single(warnings); // exactly one warning across both write attempts — once per process lifetime
        Assert.Null(warnings[0].Exception); // no exception object, no stack trace
        Assert.Contains("no memory-card create route", warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains("reported to CODE27", warnings[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(log.Entries, e => e.Exception is not null); // the device's own diagnosis text only — never an exception dump
    }

    [Fact]
    public async Task Write_NotFound_OtherMessage_LogsWithExceptionEveryAttempt_NeverBurnsFirmwareWarning()
    {
        // Code27ErrorClassifier maps ANY 404 to NotFound — a wrong-characterId rejection
        // (slot-mismatch cloud-id fallback) must NOT earn the one-shot firmware diagnosis
        // and must not be silenced for the process lifetime: it goes through the catch-all
        // WITH the exception on every attempt.
        var log = new RecordingLogger();
        (FakeConfigSource _, CannedDeviceHandler http, SessionStateSignal signal, DeviceClientFactory factory, MemoryCardService service) =
            Build(
                enabled: true,
                respondPut: h => h.Respond(
                    "PUT",
                    "/memory/cards/",
                    "{\"message\":\"character not found\"}",
                    HttpStatusCode.NotFound),
                log: log);

        using (factory)
        {
            using (service)
            {
                await StartTwiceAndWaitForTwoPutsAsync(signal, http);
            }
        }

        Assert.Equal(2, http.Count("PUT", "/memory/cards/codie-jf-watch"));
        var warnings = log.Warnings;
        Assert.Equal(2, warnings.Count); // logged EVERY attempt — the one-shot flag is never consumed
        Assert.All(warnings, w =>
        {
            Assert.Contains("memory card write failed", w.Message, StringComparison.Ordinal);
            var api = Assert.IsType<Code27ApiException>(w.Exception);
            Assert.Equal(Code27ErrorKind.NotFound, api.Kind); // same kind as the firmware gap — only the MESSAGE narrows the one-shot
        });

        Assert.DoesNotContain(
            log.Entries,
            e => e.Message.Contains("no memory-card create route", StringComparison.Ordinal)); // no false firmware diagnosis
    }

    [Fact]
    public async Task Write_NonNotFound_Failure_StillLogsWithException_EveryTime()
    {
        var log = new RecordingLogger();
        (FakeConfigSource _, CannedDeviceHandler http, SessionStateSignal signal, DeviceClientFactory factory, MemoryCardService service) =
            Build(
                enabled: true,
                respondPut: h => h.Respond(
                    "PUT",
                    "/memory/cards/",
                    "{\"message\":\"bad request\"}",
                    HttpStatusCode.BadRequest),
                log: log);

        using (factory)
        {
            using (service)
            {
                await StartTwiceAndWaitForTwoPutsAsync(signal, http);
            }
        }

        var warnings = log.Warnings;
        Assert.Equal(2, warnings.Count); // the one-shot flag covers NotFound ONLY — other failures keep logging every time
        Assert.All(warnings, w => Assert.Contains("memory card write failed", w.Message, StringComparison.Ordinal));
        Assert.All(warnings, w => Assert.NotNull(w.Exception)); // catch-all keeps the exception (and its stack trace)
    }

    private sealed class RecordingLogger : ILogger<MemoryCardService>
    {
        private readonly object _sync = new();
        private readonly List<(LogLevel Level, Exception? Exception, string Message)> _entries = new();

        // Snapshot under lock: the write path adds from Task.Run while the test thread reads.
        public IReadOnlyList<(LogLevel Level, Exception? Exception, string Message)> Entries
        {
            get
            {
                lock (_sync)
                {
                    return _entries.ToList();
                }
            }
        }

        public IReadOnlyList<(LogLevel Level, Exception? Exception, string Message)> Warnings =>
            Entries.Where(e => e.Level == LogLevel.Warning).ToList();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_sync)
            {
                _entries.Add((logLevel, exception, formatter(state, exception)));
            }
        }
    }
}
