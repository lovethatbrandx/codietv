using System.Text.Json;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.CodieCompanion.Device
{
    /// <summary>
    /// Optional memory cards (F6 / WAVE3-SPEC §2h): while <c>MemoryCardsEnabled</c> (default
    /// off), one managed card is written at playback start ("Right now we're watching …")
    /// and removed at stop. Unpair deletes the device-side cards (F20), and the SAME cleanup
    /// runs from <c>OnUninstalling()</c> — a config toggle that does nothing is not shippable.
    /// The (no-op) <see cref="IHostedService"/> exists for ONE reason: MS.DI is lazy, so a
    /// singleton nobody injects is never constructed — construction is what subscribes to
    /// the session-state signal, and an unsubscribed service would never write a card.
    /// </summary>
    public sealed class MemoryCardService : IHostedService, IDisposable
    {
        /// <summary>Managed card id — the only card this plugin owns (cleanup targets the prefix).</summary>
        public const string ManagedCardId = "codie-jf-watch";

        public const string ManagedPrefix = "codie-jf-";

        private readonly IConfigSource _config;
        private readonly DeviceClientFactory _clients;
        private readonly IDisposable _subscription;
        private readonly ILogger<MemoryCardService> _log;
        private readonly object _sync = new();
        private string? _characterCacheKey;
        private string? _characterId;

        /// <summary>One-shot 0/1 gate for the create-route warning — set through Interlocked because session starts can fire concurrently on the pool.</summary>
        private int _createRouteMissingLogged;

        public MemoryCardService(
            IConfigSource config,
            DeviceClientFactory clients,
            SessionStateSignal signal,
            ILogger<MemoryCardService>? log = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _clients = clients ?? throw new ArgumentNullException(nameof(clients));
            _log = log ?? NullLogger<MemoryCardService>.Instance;
            ArgumentNullException.ThrowIfNull(signal);

            // Start/stop write the card on the background pool — the coordinator's event
            // thread never waits on the device.
            _subscription = signal.Subscribe(e =>
            {
                if (!_config.Current.MemoryCardsEnabled)
                {
                    return;
                }

                switch (e.Activity)
                {
                    case SessionActivity.Started:
                        _ = Task.Run(() => WriteAsync(e, CancellationToken.None), CancellationToken.None);
                        break;
                    case SessionActivity.Stopped:
                        _ = Task.Run(() => DeleteManagedAsync(CancellationToken.None), CancellationToken.None);
                        break;
                }
            });
        }

        private static string BuildCardContent(SessionStateEvent e)
            => e.Item.SeriesTitle is not null && e.Item.Season is not null && e.Item.Episode is not null
                ? $"Right now we're watching {e.Item.SeriesTitle} S{e.Item.Season:00}E{e.Item.Episode:00} — {e.Item.Title} together."
                : e.Item.Year is int year
                    ? $"Right now we're watching {e.Item.Title} ({year}) together."
                    : $"Right now we're watching {e.Item.Title} together.";

        private async Task WriteAsync(SessionStateEvent e, CancellationToken cancellationToken)
        {
            try
            {
                string content = BuildCardContent(e);

                PluginConfiguration cfg = _config.Current;
                DeviceClientSet set = _clients.Get();
                string? characterId = await ResolveCharacterIdAsync(set, cfg, cancellationToken).ConfigureAwait(false);
                if (characterId is null)
                {
                    _log.LogWarning("memory card skipped: device character id unresolved");
                    return;
                }

                await set.Cards.UpsertMemoryCardAsync(ManagedCardId, new MemoryCardWrite
                {
                    CharacterId = characterId,
                    Content = content,
                    Category = "codie-jf",
                    Validity = 0, // permanent while it exists; stop deletes it
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Code27ApiException ex) when (
                ex.Kind == Code27ErrorKind.NotFound
                && ex.Message.Contains("memory card not found", StringComparison.OrdinalIgnoreCase))
            {
                // Proven on live firmware 1.6.0: the device has NO memory-card CREATE route —
                // PUT on a missing record answers 404 "memory card not found" and POST
                // /data/user/memory/cards is "404 page not found" (the OpenAPI contract
                // declares no POST). The watch card can never be written on this firmware;
                // this was reported to CODE27.
                //
                // The message check is REQUIRED: Code27ErrorClassifier maps ANY HTTP 404 to
                // NotFound, so kind alone would let a different 404 (e.g. a wrong-characterId
                // rejection from the slot-mismatch cloud-id fallback) burn the one-shot
                // firmware diagnosis and silence a real misconfiguration for the process
                // lifetime. Only the device's own create-gap text earns the one warning; any
                // other NotFound falls through to the catch-all below and is logged with the
                // exception on EVERY attempt.
                //
                // The PUT is still attempted on every session start, so a future firmware
                // that adds creation just starts working.
                if (Interlocked.Exchange(ref _createRouteMissingLogged, 1) == 0)
                {
                    _log.LogWarning(
                        "memory card write skipped: this CODE27 firmware has no memory-card create route "
                        + "(PUT /data/user/memory/cards/<id> answers 404 'memory card not found' on a missing record, "
                        + "POST /data/user/memory/cards does not exist), so the codie-jf-watch card cannot be written "
                        + "— reported to CODE27. The write is still attempted at every session start in case a "
                        + "future firmware adds the route.");
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "memory card write failed");
            }
        }

        private async Task DeleteManagedAsync(CancellationToken cancellationToken)
        {
            try
            {
                PluginConfiguration cfg = _config.Current;
                if (!cfg.IsPaired)
                {
                    return;
                }

                DeviceClientSet set = _clients.Get();
                await DeleteManagedCardsAsync(set, cfg, cancellationToken, _log).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "memory card delete failed");
            }
        }

        /// <summary>
        /// F20 cleanup: delete every card this plugin owns — the device character id is
        /// resolved FIRST (the card DELETE route requires the characterId query), then the
        /// managed id goes (NotFound swallowed: a stop/unpair with an empty or unreadable
        /// list still removes it), then a prefix/category sweep over the device's list,
        /// every delete carrying the characterId. An unresolvable character (the device
        /// produced none) skips cleanup with a warning and is not a failure; an UNREACHABLE
        /// device propagates — a transport failure is not "no character", and Unpair must
        /// keep the pairing rather than report success while these cards survive. A missing
        /// card is not a failure either.
        /// </summary>
        public static async Task DeleteManagedCardsAsync(
            DeviceClientSet set,
            PluginConfiguration cfg,
            CancellationToken cancellationToken,
            ILogger? log = null)
        {
            ArgumentNullException.ThrowIfNull(set);
            ArgumentNullException.ThrowIfNull(cfg);

            string? characterId = await TryResolveCharacterIdAsync(set, cfg, cancellationToken).ConfigureAwait(false);
            if (characterId is null)
            {
                // Without a characterId the device rejects every card delete with a 400 —
                // attempting them blind would only trade a warning for an API error.
                (log ?? NullLogger.Instance).LogWarning("card cleanup skipped: device character id unresolved");
                return;
            }

            try
            {
                await set.Cards.DeleteMemoryCardAsync(ManagedCardId, characterId, cancellationToken).ConfigureAwait(false);
            }
            catch (Code27ApiException ex) when (ex.Kind == Code27ErrorKind.NotFound)
            {
                // Already gone — cleanup stays idempotent (F20).
            }

            long page = 1;
            while (page <= 20)
            {
                MemoryCardPage result = await set.Cards
                    .ListMemoryCardsAsync(characterId, page, 100, cancellationToken)
                    .ConfigureAwait(false);
                foreach (MemoryCard card in result.Cards)
                {
                    bool ours = (card.Id is not null && card.Id.StartsWith(ManagedPrefix, StringComparison.Ordinal))
                        || string.Equals(card.Category, "codie-jf", StringComparison.Ordinal);
                    if (!ours || card.Id is null || card.Id == ManagedCardId)
                    {
                        continue;
                    }

                    try
                    {
                        await set.Cards.DeleteMemoryCardAsync(card.Id, characterId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Code27ApiException ex) when (ex.Kind == Code27ErrorKind.NotFound)
                    {
                        // Already gone — cleanup stays idempotent (F20).
                    }
                }

                if (result.Cards.Count == 0 || page >= result.TotalPages)
                {
                    break;
                }

                page++;
            }
        }

        private Task<string?> ResolveCharacterIdAsync(DeviceClientSet set, PluginConfiguration cfg, CancellationToken cancellationToken)
        {
            string key = string.Join('|', cfg.DeviceBaseUrl, cfg.LocalSecret);
            lock (_sync)
            {
                if (_characterId is not null && string.Equals(_characterCacheKey, key, StringComparison.Ordinal))
                {
                    return Task.FromResult<string?>(_characterId);
                }
            }

            return ResolveAndCacheAsync(set, cfg, key, cancellationToken);
        }

        private async Task<string?> ResolveAndCacheAsync(DeviceClientSet set, PluginConfiguration cfg, string key, CancellationToken cancellationToken)
        {
            string? id = await TryResolveCharacterIdAsync(set, cfg, cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                if (id is not null)
                {
                    _characterId = id;
                    _characterCacheKey = key;
                }
            }

            return id;
        }

        /// <summary>
        /// characterId for the ACTIVE slot: the signed <c>GET /data/user/character/list</c>
        /// (no frozen client exposes it — Code27Transport is public, so the raw signed call
        /// lives here), matched against <c>GET /data/user/slot</c>.
        /// </summary>
        /// <remarks>
        /// Returns null only when the device answered and produced no character — that is
        /// the unresolvable-character carve-out (cleanup skips, not a failure). A transport
        /// failure (network/timeout) or an unusable URL RE-THROWS: "we could not ask the
        /// device" is not "the device has no character", and Unpair's contract (200 only
        /// after catalog + card cleanup) depends on the difference. Every other caller
        /// catches broadly and degrades in place, so only the Unpair path changes.
        /// </remarks>
        private static async Task<string?> TryResolveCharacterIdAsync(DeviceClientSet set, PluginConfiguration cfg, CancellationToken cancellationToken)
        {
            if (!cfg.IsPaired)
            {
                return null;
            }

            try
            {
                SlotInfo slot = await set.Client.GetSlotAsync(cancellationToken).ConfigureAwait(false);
                Code27Response response = await set.Raw.SendAsync(new Code27Request
                {
                    Method = HttpMethod.Get,
                    PathAndQuery = "/v1/api/data/user/character/list",
                    Mode = PayloadMode.Empty,
                }, cancellationToken).ConfigureAwait(false);

                using JsonDocument doc = JsonDocument.Parse(response.BodyBytes);
                JsonElement data = doc.RootElement;
                if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("data", out JsonElement inner))
                {
                    data = inner;
                }

                if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("items", out JsonElement items))
                {
                    data = items;
                }

                if (data.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                string? fallback = null;
                foreach (JsonElement entry in data.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string? cloudId = entry.TryGetProperty("cloud_id", out JsonElement cloud) && cloud.ValueKind == JsonValueKind.String
                        ? cloud.GetString()
                        : null;
                    if (string.IsNullOrEmpty(cloudId))
                    {
                        continue;
                    }

                    fallback ??= cloudId;
                    if (entry.TryGetProperty("slot_number", out JsonElement slotNumber)
                        && slotNumber.ValueKind == JsonValueKind.Number
                        && slotNumber.GetInt32() == slot.SlotNumber)
                    {
                        return cloudId;
                    }
                }

                return fallback;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Code27ApiException ex) when (ex.Kind is Code27ErrorKind.Network or Code27ErrorKind.Timeout)
            {
                // Unreachable ≠ unresolvable (F20): skipping cleanup here would let Unpair
                // clear credentials and report success while codie-jf-watch survives.
                throw;
            }
            catch (ArgumentException)
            {
                // Unusable DeviceBaseUrl — same "we never reached the device" class as above.
                throw;
            }
            catch (Exception)
            {
                return null; // card feature degrades; the rest of the plugin keeps working
            }
        }

        /// <summary>Hosted start = forced first resolution; the subscription already happened in the constructor.</summary>
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() => _subscription.Dispose();
    }
}
