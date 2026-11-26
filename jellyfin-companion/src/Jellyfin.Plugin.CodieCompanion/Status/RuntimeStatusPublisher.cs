using Codie.Code27.Http;

namespace Jellyfin.Plugin.CodieCompanion.Status
{
    /// <summary>Device identity as the status face shows it (CONFIG-UI-SPEC §11 device row).</summary>
    public sealed record DeviceStatusInfo(
        string Name,
        string BaseUrl,
        string? UserId,
        string? SessionIdFragment,
        string AuthScope,
        DateTimeOffset? ExpiresAt);

    /// <summary>Firmware floor numbers (F18); null fields render as "?" (§5.1.4).</summary>
    public sealed record FirmwareStatusInfo(string? Current, string? Required);

    /// <summary>Watching-now row (§5.1.6). <c>Users</c> is the display string, e.g. "Alex +1".</summary>
    public sealed record NowWatchingStatusInfo(string Title, int? Year, string? Users, int Count);

    /// <summary>Last ambient comment row (§5.1.7). TurnState: pending | done | failed.</summary>
    public sealed record LastReactionStatusInfo(DateTimeOffset At, string? Text, string TurnState);

    /// <summary>
    /// Async TestReaction result (§6, poll-reconciled). State: pending | success | busy |
    /// timeout | failed; ErrKind uses the errKind vocabulary only — never errCode (§0b).
    /// </summary>
    public sealed record LastTestStatusInfo(DateTimeOffset At, string State, string? Text, string? ErrKind);

    /// <summary>Last hiccup row (§5.1.9). Kind: network | signature | clock-skew | device-busy | ffmpeg | timeout | conflict | other.</summary>
    public sealed record LastErrorStatusInfo(string Kind, string Message, DateTimeOffset At);

    /// <summary>
    /// The status aggregation model (WAVE3-SPEC §2b) — the publisher's internal state,
    /// projected to the HTTP <c>Status</c> shape by the controller in build-order item 2.
    /// Field names mirror §11 one-for-one so the projection cannot drift.
    /// </summary>
    /// <param name="Gate">ok | firmware-too-old | not-signed-in.</param>
    /// <param name="Reconnect">forever | bounded (config policy).</param>
    /// <param name="Executor">connected | connecting | disconnected | disabled.</param>
    public sealed record StatusSnapshot(
        bool Paired,
        DeviceStatusInfo? Device,
        string Gate,
        FirmwareStatusInfo? Firmware,
        bool Reachable,
        string Reconnect,
        bool ReconnectGaveUp,
        string Executor,
        bool DeadPeer,
        NowWatchingStatusInfo? NowWatching,
        LastReactionStatusInfo? LastReaction,
        LastTestStatusInfo? LastTest,
        LastErrorStatusInfo? LastError,
        long? ClockSkewSeconds)
    {
        /// <summary>
        /// Pre-pairing defaults chosen so the UI renders no rows it cannot support:
        /// executor "disabled" hides the Q&amp;A row, gate "ok" hides the firmware row.
        /// </summary>
        public static StatusSnapshot Initial { get; } = new(
            Paired: false,
            Device: null,
            Gate: "ok",
            Firmware: null,
            Reachable: false,
            Reconnect: "forever",
            ReconnectGaveUp: false,
            Executor: "disabled",
            DeadPeer: false,
            NowWatching: null,
            LastReaction: null,
            LastTest: null,
            LastError: null,
            ClockSkewSeconds: null);
    }

    /// <summary>
    /// The Status aggregation seam (WAVE3-SPEC §2b): producers push their slice, the
    /// controller reads an immutable snapshot. Producers — ToolIntegrationHost (executor,
    /// deadPeer, reconnectGaveUp), sink/coordinator (lastReaction, nowWatching),
    /// DevicePairingService (pairing state, gate, firmware, reachable, reconnect policy),
    /// controller (lastTest), clock-skew inference (clockSkewSeconds). All writes are
    /// last-writer-wins per field under one lock; no producer ever blocks on another.
    /// </summary>
    public interface IRuntimeStatusPublisher
    {
        /// <summary>Immutable point-in-time view — safe to hand straight to a response.</summary>
        StatusSnapshot Snapshot();

        /// <summary>DevicePairingService: pairing outcome + gate + firmware floor (F14/F18).</summary>
        void ReportPairing(bool paired, DeviceStatusInfo? device, string gate, FirmwareStatusInfo? firmware);

        /// <summary>DevicePairingService: last observed reachability of the device.</summary>
        void ReportReachability(bool reachable);

        /// <summary>DevicePairingService: the configured reconnect policy (forever | bounded).</summary>
        void ReportReconnectPolicy(string reconnect);

        /// <summary>ToolIntegrationHost: executor WS state (§2b producer list).</summary>
        void ReportExecutor(string executor, bool deadPeer, bool reconnectGaveUp);

        /// <summary>Coordinator: current watching-now row; null when idle.</summary>
        void ReportNowWatching(NowWatchingStatusInfo? nowWatching);

        /// <summary>Sink/coordinator: last ambient comment; null before the first one.</summary>
        void ReportLastReaction(LastReactionStatusInfo? lastReaction);

        /// <summary>Controller: async TestReaction result lands here (§0b / §6).</summary>
        void ReportLastTest(LastTestStatusInfo? lastTest);

        /// <summary>Any producer: last error row (dismissed client-side by timestamp).</summary>
        void ReportLastError(LastErrorStatusInfo? lastError);

        /// <summary>
        /// Clock-skew inference from REQUEST_EXPIRED device errors (§2b): seconds of skew,
        /// null until the first inference — the UI renders no magnitude until measured.
        /// </summary>
        void ReportClockSkew(long? clockSkewSeconds);
    }

    /// <summary>Thread-safe <see cref="IRuntimeStatusPublisher"/>: one lock, record 'with' updates.</summary>
    public sealed class RuntimeStatusPublisher : IRuntimeStatusPublisher
    {
        private readonly object _sync = new();
        private StatusSnapshot _current = StatusSnapshot.Initial;

        public StatusSnapshot Snapshot()
        {
            lock (_sync)
            {
                return _current;
            }
        }

        public void ReportPairing(bool paired, DeviceStatusInfo? device, string gate, FirmwareStatusInfo? firmware)
        {
            ArgumentNullException.ThrowIfNull(gate);
            lock (_sync)
            {
                _current = _current with
                {
                    Paired = paired,
                    Device = device,
                    Gate = gate,
                    Firmware = firmware,
                };
            }
        }

        public void ReportReachability(bool reachable)
        {
            lock (_sync)
            {
                _current = _current with { Reachable = reachable };
            }
        }

        public void ReportReconnectPolicy(string reconnect)
        {
            ArgumentNullException.ThrowIfNull(reconnect);
            lock (_sync)
            {
                _current = _current with { Reconnect = reconnect };
            }
        }

        public void ReportExecutor(string executor, bool deadPeer, bool reconnectGaveUp)
        {
            ArgumentNullException.ThrowIfNull(executor);
            lock (_sync)
            {
                _current = _current with
                {
                    Executor = executor,
                    DeadPeer = deadPeer,
                    ReconnectGaveUp = reconnectGaveUp,
                };
            }
        }

        public void ReportNowWatching(NowWatchingStatusInfo? nowWatching)
        {
            lock (_sync)
            {
                _current = _current with { NowWatching = nowWatching };
            }
        }

        public void ReportLastReaction(LastReactionStatusInfo? lastReaction)
        {
            lock (_sync)
            {
                _current = _current with { LastReaction = lastReaction };
            }
        }

        public void ReportLastTest(LastTestStatusInfo? lastTest)
        {
            lock (_sync)
            {
                _current = _current with { LastTest = lastTest };
            }
        }

        public void ReportLastError(LastErrorStatusInfo? lastError)
        {
            lock (_sync)
            {
                _current = _current with { LastError = lastError };
            }
        }

        public void ReportClockSkew(long? clockSkewSeconds)
        {
            lock (_sync)
            {
                _current = _current with { ClockSkewSeconds = clockSkewSeconds };
            }
        }
    }

    /// <summary>
    /// <c>clockSkewSeconds</c> inference (WAVE3-SPEC §2b): a <c>REQUEST_EXPIRED</c> rejection
    /// while a signed call was in flight means the device clock left our ±300 s window. The
    /// device's own clock sample rides in the raw error body (fields the device may send:
    /// <c>time</c> / <c>device_time</c> / <c>timestamp</c>, unix seconds or milliseconds);
    /// skew = device_time − local_time. The first sample publishes the magnitude and later
    /// samples replace it ("cached until the next sample"); without a device-side sample the
    /// value stays null and the UI renders no magnitude (shipped §5.1.8 honesty rule).
    /// </summary>
    public static class ClockSkewInference
    {
        private static readonly string[] DeviceTimeFields = { "time", "device_time", "timestamp", "server_time" };

        public static void Record(Code27ApiException error, DateTimeOffset localNow, IRuntimeStatusPublisher status)
        {
            long? skew = SampleSkewSeconds(error, localNow);
            if (skew is not null)
            {
                status.ReportClockSkew(skew);
            }
        }

        /// <summary>Seconds of skew carried by this error; null when the device reported no clock sample.</summary>
        public static long? SampleSkewSeconds(Code27ApiException error, DateTimeOffset localNow)
        {
            if (!string.Equals(error.DeviceErrorCode, "REQUEST_EXPIRED", StringComparison.Ordinal))
            {
                return null;
            }

            if (string.IsNullOrEmpty(error.ResponseBody))
            {
                return null;
            }

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(error.ResponseBody);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                {
                    return null;
                }

                foreach (string field in DeviceTimeFields)
                {
                    if (!TryReadUnixMs(doc.RootElement, field, out long deviceMs))
                    {
                        continue;
                    }

                    DateTimeOffset deviceTime = DateTimeOffset.FromUnixTimeMilliseconds(deviceMs);
                    return (long)Math.Round((deviceTime - localNow).TotalSeconds);
                }

                return null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        private static bool TryReadUnixMs(System.Text.Json.JsonElement root, string field, out long unixMs)
        {
            unixMs = 0;
            if (!root.TryGetProperty(field, out var value))
            {
                return false;
            }

            long raw = value.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Number => value.GetInt64(),
                System.Text.Json.JsonValueKind.String when long.TryParse(value.GetString(), out long parsed) => parsed,
                _ => 0,
            };

            if (raw == 0)
            {
                return false;
            }

            // Heuristic: values past ~year 5138 are nanoseconds; past ~year 2286 are
            // microseconds; anything ≥ 10^12 is milliseconds; otherwise seconds.
            unixMs = raw switch
            {
                > 10_000_000_000_000_000 => raw / 1_000_000,
                > 10_000_000_000_000 => raw / 1_000,
                < 100_000_000_000 => raw * 1_000,
                _ => raw,
            };
            return true;
        }
    }
}
