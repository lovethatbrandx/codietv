using Codie.Code27;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Jellyfin.Plugin.CodieCompanion.Config;

namespace Jellyfin.Plugin.CodieCompanion.Device
{
    /// <summary>
    /// One device's client set, built from one configuration state. All members share the
    /// same base URL + credentials, so a config change swaps the WHOLE set on the next
    /// <see cref="DeviceClientFactory.Get"/> — the "device URL change: clients are rebuilt
    /// on the next connection cycle, no live-socket retarget" rule (WAVE3-SPEC §2f).
    /// </summary>
    public sealed class DeviceClientSet : IDisposable
    {
        public DeviceClientSet(Code27ClientOptions options, HttpMessageHandler? handler = null)
        {
            Options = options;
            Client = new Code27Client(options, handler);
            Tools = new ToolIntegrationClient(options, handler);
            Cards = new MemoryCardClient(options, handler);
            Context = new ConversationContextClient(options, handler);

            // Raw signed transport for endpoints no frozen client exposes (character list
            // for memory cards). Same options → same credential signing as Client.
            Raw = new Code27Transport(options, handler);
        }

        public Code27ClientOptions Options { get; }

        public Code27Client Client { get; }

        public ToolIntegrationClient Tools { get; }

        public MemoryCardClient Cards { get; }

        public ConversationContextClient Context { get; }

        public Code27Transport Raw { get; }

        public void Dispose()
        {
            Client.Dispose();
            Tools.Dispose();
            Cards.Dispose();
            Context.Dispose();
            Raw.Dispose();
        }
    }

    /// <summary>
    /// Caches the client set for the current configuration. The key covers base URL and
    /// every credential field: any pairing/unpair/address change produces a new set on the
    /// next call, while callers mid-flight keep the set they already hold.
    /// </summary>
    public sealed class DeviceClientFactory : IDisposable
    {
        private readonly IConfigSource _config;
        private readonly HttpMessageHandler? _handler;
        private readonly object _sync = new();
        private readonly Dictionary<string, Code27Transport> _probeTransports = new(StringComparer.Ordinal);
        private DeviceClientSet? _current;
        private string? _key;

        public DeviceClientFactory(IConfigSource config, HttpMessageHandler? handler = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _handler = handler; // test seam: canned device responses, no live host
        }

        /// <summary>
        /// The client set for the current configuration. Throws ArgumentException when the
        /// configured DeviceBaseUrl is not a usable http(s) base URL (Code27ClientOptions.Validate).
        /// </summary>
        public DeviceClientSet Get()
        {
            PluginConfiguration cfg = _config.Current;
            string key = string.Join('|', cfg.DeviceBaseUrl, cfg.LocalSecret, cfg.UserId, cfg.LocalSessionId, cfg.AuthScope);
            lock (_sync)
            {
                if (_current is not null && string.Equals(key, _key, StringComparison.Ordinal))
                {
                    return _current;
                }

                DeviceClientSet? previous = _current;
                _current = Build(cfg, _handler);
                _key = key;
                if (previous is not null)
                {
                    // Retire, don't destroy: another request may still be awaiting a call on
                    // the old set (a Status probe racing a pairing save). Sockets drain, then
                    // the set disposes — no mid-flight ObjectDisposedException, no live-socket
                    // retarget of anything still holding it.
                    _ = RetireLaterAsync(previous);
                }

                return _current;
            }
        }

        /// <summary>Drop the cached set (e.g. after unpair); the next <see cref="Get"/> rebuilds.</summary>
        public void Invalidate()
        {
            DeviceClientSet? previous;
            lock (_sync)
            {
                previous = _current;
                _current = null;
                _key = null;
            }

            if (previous is not null)
            {
                _ = RetireLaterAsync(previous);
            }
        }

        private static async Task RetireLaterAsync(DeviceClientSet set)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                set.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already gone.
            }
        }

        /// <summary>Builds a standalone set for a configuration state (also used by OnUninstalling, which has no DI).</summary>
        public static DeviceClientSet Build(PluginConfiguration cfg, HttpMessageHandler? handler = null)
        {
            string baseUrl = (cfg.DeviceBaseUrl ?? string.Empty).Trim().TrimEnd('/');
            if (baseUrl.Length == 0)
            {
                throw new ArgumentException("DeviceBaseUrl is empty — pair or set an address first", nameof(cfg));
            }

            var options = new Code27ClientOptions
            {
                BaseAddress = new Uri(baseUrl, UriKind.Absolute),
                Credentials = cfg.IsPaired
                    ? new Code27Credentials
                    {
                        LocalSecret = cfg.LocalSecret,
                        UserId = cfg.UserId,
                        LocalSessionId = string.IsNullOrEmpty(cfg.LocalSessionId) ? null : cfg.LocalSessionId,
                        LocalSessionExpiresAtMs = cfg.LocalSessionExpiresAtMs,
                        AuthScope = AuthScopeExtensions.ParseAuthScope(cfg.AuthScope),
                    }
                    : null,
            };
            options.Validate();
            return new DeviceClientSet(options, handler);
        }

        /// <summary>
        /// Short-timeout unsigned transport for the bootstrap reachability probe — cached
        /// per base URL so a 10 s Status poll never churns an HttpClient.
        /// </summary>
        public Code27Transport GetProbeTransport(string baseUrl, TimeSpan timeout)
        {
            string key = baseUrl + "|" + timeout.TotalSeconds;
            lock (_sync)
            {
                if (_probeTransports.TryGetValue(key, out Code27Transport? existing))
                {
                    return existing;
                }

                var options = new Code27ClientOptions
                {
                    BaseAddress = new Uri(baseUrl, UriKind.Absolute),
                    RequestTimeout = timeout,
                };
                options.Validate();
                var transport = new Code27Transport(options, _handler);
                _probeTransports[key] = transport;
                return transport;
            }
        }

        public void Dispose()
        {
            Invalidate();
            lock (_sync)
            {
                foreach (Code27Transport transport in _probeTransports.Values)
                {
                    transport.Dispose();
                }

                _probeTransports.Clear();
            }
        }
    }
}
