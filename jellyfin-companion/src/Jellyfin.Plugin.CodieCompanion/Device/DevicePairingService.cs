using Codie.Code27;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Status;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.CodieCompanion.Device
{
    /// <summary>Pairing action outcome: success, or one §11 <c>errCode</c> (never errKind).</summary>
    public sealed record PairResult(bool Ok, string? ErrCode)
    {
        public static PairResult Success() => new(true, null);

        public static PairResult Fail(string errCode) => new(false, errCode);
    }

    /// <summary>
    /// Pairing flow + firmware-floor gate (WAVE3-SPEC §1.3 / F14/F18), plus the
    /// reachability/gate half of the Status face. The firmware floor is a HARD gate at
    /// pair time: a device that cannot prove the F18 features (<c>retention</c> +
    /// <c>tool_integrations</c> — the two features every ambient turn and the executor WS
    /// need) is held at pair time with "firmware-too-old". Proof is a route-presence probe
    /// (both features are 1.6.0+ — see <see cref="EvaluateFloorAsync"/>).
    /// </summary>
    /// <remarks>
    /// Probe strategy: an UNPAIRED device is reached through the unsigned
    /// <c>GET /auth/bootstrap</c> (documented as "ping only confirms HTTP availability" —
    /// it also reports <c>user_id</c>, so one round trip proves reachability AND
    /// signed-in state). A PAIRED device is reached through the signed
    /// <c>GET /data/user/system</c> plus one unsigned route probe, together doubling as
    /// F14's capability re-check on every Status refresh (connection recovery). No device
    /// call runs on a non-Status request path except the pairing actions themselves.
    /// </remarks>
    public sealed class DevicePairingService
    {
        /// <summary>
        /// F18 floor keys: the capability-map secondary signal checks these, and they are
        /// always the firmware row's Required string (CONFIG-UI-SPEC §8).
        /// </summary>
        public static readonly string[] RequiredCapabilities = { "retention", "tool_integrations" };

        private readonly IConfigSource _config;
        private readonly DeviceClientFactory _clients;
        private readonly IRuntimeStatusPublisher _status;
        private readonly ILogger<DevicePairingService> _log;

        private readonly object _sync = new();
        private PairingChallenge? _pending;
        private string? _pendingUrl;
        private DateTimeOffset? _unreachableSince;

        public DevicePairingService(
            IConfigSource config,
            DeviceClientFactory clients,
            IRuntimeStatusPublisher status,
            ILogger<DevicePairingService>? log = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _clients = clients ?? throw new ArgumentNullException(nameof(clients));
            _status = status ?? throw new ArgumentNullException(nameof(status));
            _log = log ?? NullLogger<DevicePairingService>.Instance;
        }

        /// <summary>Device ai_language from the last signed system read — the locale for CommentLanguage=auto.</summary>
        public string? LastAiLanguage { get; private set; }

        /// <summary>Recompute the pairing/reachability/gate slice of Status (called from GET /Status).</summary>
        public async Task RefreshStatusAsync(CancellationToken cancellationToken)
        {
            PluginConfiguration cfg = _config.Current;
            _status.ReportReconnectPolicy(string.IsNullOrWhiteSpace(cfg.ReconnectPolicy) ? "forever" : cfg.ReconnectPolicy);

            if (!cfg.IsPaired)
            {
                await ProbeUnpairedAsync(cfg, cancellationToken).ConfigureAwait(false);
                return;
            }

            await ProbePairedAsync(cfg, cancellationToken).ConfigureAwait(false);
        }

        private async Task ProbeUnpairedAsync(PluginConfiguration cfg, CancellationToken cancellationToken)
        {
            DeviceStatusInfo device = Describe(cfg);
            if (string.IsNullOrWhiteSpace(cfg.DeviceBaseUrl))
            {
                _unreachableSince ??= DateTimeOffset.UtcNow;
                ReportGate(false, device, "ok", null);
                _status.ReportReachability(false);
                ReportReconnectGaveUp(cfg);
                return;
            }

            try
            {
                Code27Transport transport = ProbeTransport(cfg.DeviceBaseUrl.TrimEnd('/'));
                Code27Response response = await transport.SendAsync(new Code27Request
                {
                    Method = HttpMethod.Get,
                    PathAndQuery = "/v1/api/auth/bootstrap",
                    Mode = PayloadMode.Empty,
                    Signed = false,
                }, cancellationToken).ConfigureAwait(false);

                bool signedIn = HasUserId(response.BodyBytes);
                MarkReachable();
                ReportGate(false, device, signedIn ? "ok" : "not-signed-in", null);
            }
            catch (Code27ApiException ex)
            {
                ClockSkewInference.Record(ex, DateTimeOffset.UtcNow, _status);
                NoteError(ex);
                ApplyUnreachable(cfg, device);
            }
            catch (ArgumentException)
            {
                ApplyUnreachable(cfg, device); // unusable URL — not reachable by definition
            }
            catch (InvalidOperationException)
            {
                ApplyUnreachable(cfg, device);
            }
        }

        private async Task ProbePairedAsync(PluginConfiguration cfg, CancellationToken cancellationToken)
        {
            DeviceStatusInfo device = Describe(cfg);
            try
            {
                DeviceClientSet set = _clients.Get();
                SystemInfo system = await set.Client.GetSystemAsync(cancellationToken).ConfigureAwait(false);
                LastAiLanguage = system.AiLanguage ?? LastAiLanguage;

                (FirmwareStatusInfo firmware, bool? floorMet) = await EvaluateFloorAsync(set, system, cancellationToken).ConfigureAwait(false);
                bool signedIn = !string.IsNullOrWhiteSpace(system.UserId);
                MarkReachable();
                if (floorMet is null)
                {
                    // Inconclusive floor (probe network/timeout/5xx): keep the last PROVEN
                    // gate and firmware — the same rule the catch paths follow — never
                    // stamp "ok" over an unproven gate. Read+report compose in ONE critical
                    // section, so a concurrent refresh's fresh verdict can never land
                    // between them (the Snapshot→ReportPairing TOCTOU).
                    ReportGatePreserving(true, device, last => (signedIn ? last.Gate : "not-signed-in", last.Firmware));
                }
                else
                {
                    // The verdict rides the same lock: an unlocked verdict write could
                    // still slip between a preserve's read and its report.
                    ReportGate(true, device, signedIn ? (floorMet.Value ? "ok" : "firmware-too-old") : "not-signed-in", firmware);
                }
            }
            catch (Code27ApiException ex)
            {
                ClockSkewInference.Record(ex, DateTimeOffset.UtcNow, _status);
                NoteError(ex);
                if (ex.Kind is Code27ErrorKind.Network or Code27ErrorKind.Timeout)
                {
                    ApplyUnreachable(cfg, device);
                    return;
                }

                // Unreachable is proven only by transport failure: a credential rejection
                // still proves the device answers (reachable, but needs attention).
                // Nothing here re-reads the system, so the last PROVEN gate/firmware
                // survives the error exactly like ApplyUnreachable does — a single 5xx
                // must not un-prove an F18 gate (no oscillating gate row).
                MarkReachable();
                ReportGatePreserving(
                    true,
                    device,
                    last => (ex.Kind == Code27ErrorKind.CredentialRejection ? "not-signed-in" : last.Gate, last.Firmware));
            }
            catch (ArgumentException)
            {
                ApplyUnreachable(cfg, device);
            }
        }

        /* ---------------- pairing actions ---------------- */

        /// <summary>POST /Pair/Begin — bootstrap + pair/request; stores the pending challenge.</summary>
        public async Task<PairResult> BeginAsync(string? baseUrl, CancellationToken cancellationToken)
        {
            PluginConfiguration cfg = _config.Current;
            string? url = FirstNonEmpty(baseUrl, cfg.DeviceBaseUrl)?.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(url))
            {
                return PairResult.Fail("unreachable");
            }

            try
            {
                ChallengeScope scope = OpenChallengeScope(url);
                PairingChallenge challenge = await scope.Client
                    .BeginPairingAsync(cancellationToken).ConfigureAwait(false);

                lock (_sync)
                {
                    _pending = challenge;
                    _pendingUrl = url;
                }

                return PairResult.Success();
            }
            catch (Code27ApiException ex)
            {
                ClockSkewInference.Record(ex, DateTimeOffset.UtcNow, _status);
                NoteError(ex);
                return PairResult.Fail(ex.UiPairErrCode);
            }
            catch (ArgumentException)
            {
                return PairResult.Fail("unreachable");
            }
            catch (InvalidOperationException)
            {
                return PairResult.Fail("unreachable");
            }
        }

        /// <summary>POST /Pair/Confirm — confirm with the on-device code, persist credentials, then hard-gate on F18.</summary>
        public async Task<PairResult> ConfirmAsync(string? code, string? authScope, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != 6)
            {
                return PairResult.Fail("wrong-code");
            }

            PairingChallenge challenge;
            string url;
            lock (_sync)
            {
                if (_pending is null)
                {
                    return PairResult.Fail("code-expired");
                }

                challenge = _pending;
                url = _pendingUrl ?? string.Empty;
            }

            if (string.IsNullOrEmpty(url))
            {
                return PairResult.Fail("unreachable");
            }

            AuthScope scope = AuthScopeExtensions.ParseAuthScope(
                string.IsNullOrWhiteSpace(authScope) ? "permanent" : authScope);

            Code27Credentials credentials;
            try
            {
                ChallengeScope challengeScope = OpenChallengeScope(url);
                credentials = await challengeScope.Client
                    .ConfirmPairingAsync(challenge.ChallengeId, code.Trim(), scope, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Code27ApiException ex)
            {
                ClockSkewInference.Record(ex, DateTimeOffset.UtcNow, _status);
                NoteError(ex);
                return PairResult.Fail(ex.UiPairErrCode);
            }
            catch (ArgumentException)
            {
                return PairResult.Fail("unreachable");
            }

            // Credentials are minted: persist first (the pair succeeded — the gate below can
            // hold pairing without losing the credential), then enforce the F18 floor.
            PluginConfiguration cfg = _config.Current;
            cfg.LocalSecret = credentials.LocalSecret;
            cfg.UserId = credentials.UserId;
            cfg.LocalSessionId = credentials.LocalSessionId ?? string.Empty;
            cfg.LocalSessionExpiresAtMs = credentials.LocalSessionExpiresAtMs;
            cfg.AuthScope = scope.ToWireValue();
            if (string.IsNullOrWhiteSpace(cfg.IntegrationId))
            {
                cfg.IntegrationId = Guid.NewGuid().ToString().ToLowerInvariant();
            }

            _config.Save(cfg);
            lock (_sync)
            {
                _pending = null;
                _pendingUrl = null;
            }

            DeviceStatusInfo device = Describe(cfg);
            try
            {
                DeviceClientSet set = _clients.Get();
                SystemInfo system = await set.Client.GetSystemAsync(cancellationToken).ConfigureAwait(false);
                LastAiLanguage = system.AiLanguage ?? LastAiLanguage;
                (FirmwareStatusInfo firmware, bool? floorMet) = await EvaluateFloorAsync(set, system, cancellationToken).ConfigureAwait(false);
                bool signedIn = !string.IsNullOrWhiteSpace(system.UserId);
                MarkReachable();
                if (floorMet is null)
                {
                    // Inconclusive floor: keep the last proven gate/firmware (the same rule
                    // ApplyUnreachable follows) instead of stamping "ok"/null over it —
                    // read+report in ONE critical section (see ReportGatePreserving).
                    ReportGatePreserving(true, device, last => (signedIn ? last.Gate : "not-signed-in", last.Firmware));

                    // Credentials are stored; the floor check runs again on the next Status
                    // refresh (F14: capability check at connection recovery). Pairing itself
                    // succeeded, so the action reports success either way.
                    return signedIn ? PairResult.Success() : PairResult.Fail("not-signed-in");
                }

                ReportGate(true, device, signedIn ? (floorMet.Value ? "ok" : "firmware-too-old") : "not-signed-in", firmware);
                if (!floorMet.Value)
                {
                    // Hard gate (F18): credentials are stored, pairing is HELD — the UI shows
                    // the firmware-gated panel with the "Pairing is held" note (§3.1).
                    return PairResult.Fail("firmware-too-old");
                }

                if (!signedIn)
                {
                    return PairResult.Fail("not-signed-in");
                }

                return PairResult.Success();
            }
            catch (Code27ApiException ex)
            {
                ClockSkewInference.Record(ex, DateTimeOffset.UtcNow, _status);
                NoteError(ex);
                MarkReachable();

                // The floor check never ran: keep the last proven gate/firmware (the same
                // rule ApplyUnreachable follows) instead of stamping "ok"/null over it.
                ReportGatePreserving(true, device, last => (last.Gate, last.Firmware));

                // The credential exists; the floor check runs again on the next Status
                // refresh (F14: capability check at connection recovery). Pairing itself
                // succeeded, so the action reports success either way.
                return PairResult.Success();
            }
        }

        /// <summary>POST /Pair/Cancel — drops the pending challenge locally (the device expires it; the frozen client exposes no cancel call).</summary>
        public Task<PairResult> CancelAsync()
        {
            lock (_sync)
            {
                _pending = null;
                _pendingUrl = null;
            }

            return Task.FromResult(PairResult.Success());
        }

        /// <summary>
        /// POST /Unpair — device-side cleanup FIRST (tool catalog + memory cards), then
        /// credentials cleared. Any failure leaves the pairing intact and returns the error:
        /// a 200 here must never report "unpaired" while the F20 catalog survives.
        /// </summary>
        public async Task<PairResult> UnpairAsync(CancellationToken cancellationToken)
        {
            PluginConfiguration cfg = _config.Current;
            if (cfg.IsPaired)
            {
                try
                {
                    DeviceClientSet set = _clients.Get();
                    if (!string.IsNullOrWhiteSpace(cfg.IntegrationId))
                    {
                        await set.Tools.DeleteCatalogAsync(cfg.IntegrationId, cancellationToken).ConfigureAwait(false);
                    }

                    await MemoryCardService.DeleteManagedCardsAsync(set, cfg, cancellationToken, _log).ConfigureAwait(false);
                }
                catch (Code27ApiException ex)
                {
                    NoteError(ex);
                    _log.LogWarning(ex, "unpair cleanup failed — pairing kept");
                    return PairResult.Fail(ex.UiPairErrCode == "unreachable" ? "unreachable" : "other");
                }
                catch (ArgumentException ex)
                {
                    _log.LogWarning(ex, "unpair cleanup failed — pairing kept");
                    return PairResult.Fail("unreachable");
                }
            }

            cfg.LocalSecret = string.Empty;
            cfg.UserId = string.Empty;
            cfg.LocalSessionId = string.Empty;
            cfg.LocalSessionExpiresAtMs = null;
            _config.Save(cfg);
            _clients.Invalidate();
            ReportGate(false, Describe(cfg), "ok", null);
            _status.ReportReachability(false);
            _status.ReportLastReaction(null);
            _status.ReportLastTest(null);
            lock (_sync)
            {
                _unreachableSince = null;
            }

            return PairResult.Success();
        }

        /* ---------------- helpers ---------------- */

        private sealed record ChallengeScope(Code27Client Client);

        /// <summary>
        /// A client for <paramref name="url"/>. Normally the configuration address (the UI
        /// saves it before Pair/Begin — §7 pairing actions write immediately); a mismatched
        /// payload address gets a transient client for this one call.
        /// </summary>
        private ChallengeScope OpenChallengeScope(string url)
        {
            PluginConfiguration cfg = _config.Current;
            string configured = (cfg.DeviceBaseUrl ?? string.Empty).Trim().TrimEnd('/');
            if (string.Equals(configured, url, StringComparison.OrdinalIgnoreCase))
            {
                return new ChallengeScope(_clients.Get().Client);
            }

            var options = new Code27ClientOptions { BaseAddress = new Uri(url, UriKind.Absolute) };
            options.Validate();
            return new ChallengeScope(new Code27Client(options));
        }

        private Code27Transport ProbeTransport(string baseUrl)
            => _clients.GetProbeTransport(baseUrl, TimeSpan.FromSeconds(3));

        private static bool HasUserId(byte[] body)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                {
                    return false;
                }

                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    return data.TryGetProperty("user_id", out var userId)
                        && userId.ValueKind == System.Text.Json.JsonValueKind.String
                        && !string.IsNullOrEmpty(userId.GetString());
                }

                return false;
            }
            catch (System.Text.Json.JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// F18 floor check (WAVE3-SPEC §1.3 / F14/F18). Two signals decide it:
        /// <list type="bullet">
        /// <item>Route probe (primary): an unsigned <c>GET /data/user/tool-integrations</c>.
        /// 401/403 (auth wall) and 200 mean the route exists → floor MET; a router 404
        /// (empty body, no device error code — the live probe's proof of absence) means the
        /// route is missing → pre-1.6.0 → floor UNMET; anything else (network/timeout/5xx)
        /// is INCONCLUSIVE (<c>null</c>).</item>
        /// <item>Capability map (legacy/future secondary): if <c>system.Capabilities</c>
        /// reports ANY required key, the map decides exactly as before (absent-or-false ⇒
        /// that feature missing) — an explicit <c>false</c> beats a route that exists. Real
        /// devices carry feature-policy flags only (<c>lab.*</c>/<c>admin.*</c>), never these
        /// keys, so their maps decide nothing and the route probe is the verdict.</item>
        /// </list>
        /// Rationale: the 1.5.3 spec has neither feature — retention and tool_integrations
        /// are both 1.6.0+ (Game Buddy user guide pins 1.6.0; retention = clt01 PR #206) —
        /// and the capabilities map is a feature-policy flag list, not a feature-support
        /// map, so route presence is the only cheap firmware-floor instrument. A false
        /// 401-classification on hypothetical auth-first firmware fails OPEN (floor met),
        /// with device-side INVALID_INPUT on retention turns as the accepted backstop.
        /// <para>
        /// On UNMET the device's RAW capability map is logged (WAVE3-SPIKE: "the gate logs
        /// the raw capability map" — the runbook's one-line fix needs the device's own key
        /// names, not just the keys we asked for).
        /// </para>
        /// <para>
        /// <c>FloorMet = null</c> is INCONCLUSIVE: call sites must preserve the last proven
        /// gate/firmware (never stamp "ok" over an unproven gate), and the returned
        /// <c>Firmware</c> (current = "?") must not be published in that case.
        /// </para>
        /// </summary>
        private async Task<(FirmwareStatusInfo Firmware, bool? FloorMet)> EvaluateFloorAsync(
            DeviceClientSet set,
            SystemInfo system,
            CancellationToken cancellationToken)
        {
            RoutePresence route = await ProbeToolIntegrationRouteAsync(set, cancellationToken).ConfigureAwait(false);

            bool mapDecides = false;
            foreach (string key in RequiredCapabilities)
            {
                if (system.Capabilities.ContainsKey(key))
                {
                    mapDecides = true;
                    break;
                }
            }

            bool? floorMet;
            var missing = new List<string>();
            if (mapDecides)
            {
                // Legacy/future firmware reports the keys — the map decides (as today).
                foreach (string key in RequiredCapabilities)
                {
                    if (!system.Capabilities.TryGetValue(key, out bool supported) || !supported)
                    {
                        missing.Add(key);
                    }
                }

                floorMet = missing.Count == 0;
            }
            else
            {
                floorMet = route switch
                {
                    RoutePresence.Present => true,
                    RoutePresence.Absent => false,
                    _ => null, // probe inconclusive → the map (policy flags) proves nothing
                };
            }

            string present = string.Join(", ", RequiredCapabilities);
            FirmwareStatusInfo firmware = floorMet switch
            {
                true => new FirmwareStatusInfo(Current: present, Required: present),
                false => new FirmwareStatusInfo(
                    Current: "missing " + string.Join(", ", missing.Count > 0 ? missing : RequiredCapabilities),
                    Required: present),
                // Inconclusive: current is genuinely unknown (§5.1.4 renders "?"); call
                // sites preserve the last proven Firmware instead of publishing this.
                _ => new FirmwareStatusInfo(Current: null, Required: present),
            };

            if (floorMet == false)
            {
                _log.LogInformation(
                    "firmware floor unmet — device capability map: {Capabilities}",
                    string.Join(", ", system.Capabilities.Select(pair => $"{pair.Key}={pair.Value}")));
            }

            return (firmware, floorMet);
        }

        private enum RoutePresence
        {
            /// <summary>The route answered (401/403 auth wall, or 2xx).</summary>
            Present,

            /// <summary>Router 404 with no device error code: the route does not exist (pre-1.6.0).</summary>
            Absent,

            /// <summary>Network/timeout/5xx/anything else — no verdict.</summary>
            Unknown,
        }

        /// <summary>
        /// One unsigned GET at the F18 route. The 401 is the signal (the same
        /// <c>Signed = false</c> pattern as the bootstrap probe): a pre-1.6.0 device has
        /// no such route and answers with the router's empty-body 404. Single-shot
        /// (<c>Idempotent = false</c>): the verdict is advisory and a retry would only
        /// stall the Status refresh — the next refresh probes again anyway. Rides the
        /// shared 3 s probe transport (the bootstrap probe's), not set.Raw's 30 s
        /// default: a route-hang would otherwise stall every Status poll for 30 s while
        /// the UI keeps polling every 10 s.
        /// </summary>
        private async Task<RoutePresence> ProbeToolIntegrationRouteAsync(DeviceClientSet set, CancellationToken cancellationToken)
        {
            try
            {
                Code27Transport probe = ProbeTransport(set.Options.BaseAddress.ToString().TrimEnd('/'));
                await probe.SendAsync(new Code27Request
                {
                    Method = HttpMethod.Get,
                    PathAndQuery = "/v1/api/data/user/tool-integrations",
                    Mode = PayloadMode.Empty,
                    Signed = false,
                    Idempotent = false,
                }, cancellationToken).ConfigureAwait(false);
                return RoutePresence.Present; // 2xx — unexpected for an unsigned call, but harmless
            }
            catch (Code27ApiException ex)
            {
                if (ex.StatusCode is 401 or 403)
                {
                    return RoutePresence.Present; // auth wall in front of an existing route
                }

                if (ex.StatusCode == 404 && string.IsNullOrEmpty(ex.DeviceErrorCode))
                {
                    return RoutePresence.Absent; // the router's empty-body 404
                }

                return RoutePresence.Unknown;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return RoutePresence.Unknown; // per-request timeout while the caller's token lives
            }
            catch (ArgumentException)
            {
                return RoutePresence.Unknown;
            }
            catch (InvalidOperationException)
            {
                return RoutePresence.Unknown;
            }
        }

        private static DeviceStatusInfo Describe(PluginConfiguration cfg) => new(
            Name: "Codie",
            BaseUrl: cfg.DeviceBaseUrl ?? string.Empty,
            UserId: string.IsNullOrEmpty(cfg.UserId) ? null : cfg.UserId,
            SessionIdFragment: string.IsNullOrEmpty(cfg.LocalSessionId) ? null : cfg.LocalSessionId[..Math.Min(6, cfg.LocalSessionId.Length)],
            AuthScope: string.IsNullOrWhiteSpace(cfg.AuthScope) ? "permanent" : cfg.AuthScope,
            ExpiresAt: cfg.LocalSessionExpiresAtMs is long ms
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                : null);

        private void MarkReachable()
        {
            lock (_sync)
            {
                _unreachableSince = null;
            }

            _status.ReportReachability(true);
        }

        /// <summary>
        /// Every gate/firmware/paired write from this service rides ONE lock, so a
        /// snapshot-preserve site (read last proven gate → report it) can never interleave
        /// with a fresh verdict from a concurrent refresh — the Snapshot→ReportPairing
        /// TOCTOU that could republish "ok" over a device just proven UNMET
        /// (REVIEW-WAVE3 #7's banned oscillation through a new route). _sync is never held
        /// across an await (every critical section here is synchronous), and the status
        /// publisher's lock is only ever taken INSIDE this one — no lock-order cycle.
        /// </summary>
        private void ReportGate(bool paired, DeviceStatusInfo device, string gate, FirmwareStatusInfo? firmware)
        {
            lock (_sync)
            {
                _status.ReportPairing(paired, device, gate, firmware);
            }
        }

        /// <summary>
        /// Preserve the last PROVEN gate/firmware and report it as ONE critical section
        /// (see <see cref="ReportGate"/>): a fresh verdict landing between the read and
        /// the report must win instead of being overwritten by the stale read.
        /// </summary>
        private void ReportGatePreserving(
            bool paired,
            DeviceStatusInfo device,
            Func<StatusSnapshot, (string Gate, FirmwareStatusInfo? Firmware)> pick)
        {
            lock (_sync)
            {
                StatusSnapshot last = _status.Snapshot();
                (string gate, FirmwareStatusInfo? firmware) = pick(last);
                _status.ReportPairing(paired, device, gate, firmware);
            }
        }

        private void ApplyUnreachable(PluginConfiguration cfg, DeviceStatusInfo device)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            lock (_sync)
            {
                _unreachableSince ??= now;
            }

            // An unreachable device keeps whatever gate it last proved (firmware state
            // does not un-prove itself because the network dropped) — the snapshot read
            // and the report compose in ONE critical section (see ReportGatePreserving).
            ReportGatePreserving(
                cfg.IsPaired,
                device,
                last => (last.Gate, cfg.IsPaired ? last.Firmware : null));
            _status.ReportReachability(false);
            ReportReconnectGaveUp(cfg);
        }

        private void ReportReconnectGaveUp(PluginConfiguration cfg)
        {
            bool gaveUp = false;
            if (string.Equals(cfg.ReconnectPolicy, "bounded", StringComparison.OrdinalIgnoreCase))
            {
                DateTimeOffset? since;
                lock (_sync)
                {
                    since = _unreachableSince;
                }

                gaveUp = since is not null
                    && DateTimeOffset.UtcNow - since.Value > TimeSpan.FromMinutes(Math.Max(1, cfg.ReconnectGiveUpMinutes));
            }

            StatusSnapshot current = _status.Snapshot();
            _status.ReportExecutor(current.Executor, current.DeadPeer, gaveUp);
        }

        private void NoteError(Code27ApiException ex)
        {
            _status.ReportLastError(new LastErrorStatusInfo(
                Kind: ex.UiErrorKind,
                Message: FirstNonEmpty(ex.Reason, ex.Message) ?? "device call failed",
                At: DateTimeOffset.UtcNow));
        }

        private static string? FirstNonEmpty(string? first, string? second)
            => string.IsNullOrWhiteSpace(first) ? (string.IsNullOrWhiteSpace(second) ? null : second) : first;
    }
}
