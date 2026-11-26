using Codie.Companion.Capture;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.CodieCompanion.Device
{
    /// <summary>
    /// Conversation-context feed seam (STRUCTURE §3.5 / F19): the cadence loop hands over
    /// the tick's already-extracted frame; pause/stop clears the context (TTL expiry is
    /// the backstop when a clear is missed). <b>The PUT is NOT a chat turn and is NOT
    /// subject to the turn lock</b> (WAVE3-SPEC §2d) — it is sight, not speech.
    /// </summary>
    public interface IConversationContextFeed
    {
        /// <summary>PUT /data/user/conversation/context with the shared tick frame.</summary>
        Task PutAsync(FrameGrab frame, string text, long ttlMs, CancellationToken cancellationToken);

        /// <summary>DELETE the current context (pause / stop).</summary>
        Task ClearAsync(CancellationToken cancellationToken);
    }

    public sealed class ContextFeedService : IConversationContextFeed, IDisposable
    {
        private readonly IConfigSource _config;
        private readonly DeviceClientFactory _clients;
        private readonly IDisposable _subscription;
        private readonly ILogger<ContextFeedService> _log;

        public ContextFeedService(
            IConfigSource config,
            DeviceClientFactory clients,
            SessionStateSignal signal,
            ILogger<ContextFeedService>? log = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _clients = clients ?? throw new ArgumentNullException(nameof(clients));
            _log = log ?? NullLogger<ContextFeedService>.Instance;
            ArgumentNullException.ThrowIfNull(signal);

            // Paused / Stopped → clear. Handlers must not block the coordinator's event
            // thread, so the device call runs on the background pool.
            _subscription = signal.Subscribe(e =>
            {
                if (e.Activity is not (SessionActivity.Paused or SessionActivity.Stopped))
                {
                    return;
                }

                if (!_config.Current.ContextFeedEnabled)
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await ClearAsync(cts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning(ex, "context feed clear failed — TTL keeps the context fresh");
                    }
                }, CancellationToken.None);
            });
        }

        public async Task PutAsync(FrameGrab frame, string text, long ttlMs, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (!_config.Current.ContextFeedEnabled)
            {
                return; // §2f: a mid-session config flip is honored on the next call
            }

            var context = new Codie.Code27.Clients.ConversationContext
            {
                Image = frame.Jpeg,
                Text = text,
                TtlMs = ttlMs,
            };

            DeviceClientSet set = _clients.Get();
            await set.Context.SetContextAsync(context, cancellationToken).ConfigureAwait(false);
        }

        public async Task ClearAsync(CancellationToken cancellationToken)
        {
            DeviceClientSet set = _clients.Get();
            await set.Context.ClearContextAsync(cancellationToken).ConfigureAwait(false);
        }

        public void Dispose() => _subscription.Dispose();
    }
}
