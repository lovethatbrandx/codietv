using System.Text.Json.Serialization;
using Jellyfin.Plugin.CodieCompanion.Status;

namespace Jellyfin.Plugin.CodieCompanion.Api
{
    // Wire DTOs for the §11 page ↔ server contract. Every property pins its camelCase
    // JSON name: Jellyfin MVC serializes responses with PropertyNamingPolicy = null
    // (JsonDefaults.PascalCaseOptions), and the shipped app.js reads lowercase keys.
    // errCode and errKind are TWO vocabularies (§0b) — they never appear together.

    /// <summary>GET /CodieCompanion/Status → the §11 Status object (full object always, never errCode).</summary>
    public sealed record StatusResponse
    {
        [JsonPropertyName("paired")]
        public required bool Paired { get; init; }

        [JsonPropertyName("device")]
        public DeviceStatusResponse? Device { get; init; }

        [JsonPropertyName("gate")]
        public required string Gate { get; init; }

        [JsonPropertyName("firmware")]
        public FirmwareStatusResponse? Firmware { get; init; }

        [JsonPropertyName("reachable")]
        public required bool Reachable { get; init; }

        [JsonPropertyName("reconnect")]
        public required string Reconnect { get; init; }

        [JsonPropertyName("reconnectGaveUp")]
        public required bool ReconnectGaveUp { get; init; }

        [JsonPropertyName("executor")]
        public required string Executor { get; init; }

        [JsonPropertyName("deadPeer")]
        public required bool DeadPeer { get; init; }

        [JsonPropertyName("nowWatching")]
        public NowWatchingStatusResponse? NowWatching { get; init; }

        [JsonPropertyName("lastReaction")]
        public LastReactionStatusResponse? LastReaction { get; init; }

        [JsonPropertyName("lastTest")]
        public LastTestStatusResponse? LastTest { get; init; }

        [JsonPropertyName("lastError")]
        public LastErrorStatusResponse? LastError { get; init; }

        [JsonPropertyName("clockSkewSeconds")]
        public long? ClockSkewSeconds { get; init; }

        public static StatusResponse From(StatusSnapshot s) => new()
        {
            Paired = s.Paired,
            Device = s.Device is null ? null : new DeviceStatusResponse
            {
                Name = s.Device.Name,
                BaseUrl = s.Device.BaseUrl,
                UserId = s.Device.UserId,
                SessionIdFragment = s.Device.SessionIdFragment,
                AuthScope = s.Device.AuthScope,
                ExpiresAt = s.Device.ExpiresAt?.ToString("o"),
            },
            Gate = s.Gate,
            Firmware = s.Firmware is null ? null : new FirmwareStatusResponse
            {
                Current = s.Firmware.Current,
                Required = s.Firmware.Required,
            },
            Reachable = s.Reachable,
            Reconnect = s.Reconnect,
            ReconnectGaveUp = s.ReconnectGaveUp,
            Executor = s.Executor,
            DeadPeer = s.DeadPeer,
            NowWatching = s.NowWatching is null ? null : new NowWatchingStatusResponse
            {
                Title = s.NowWatching.Title,
                Year = s.NowWatching.Year,
                Users = s.NowWatching.Users,
                Count = s.NowWatching.Count,
            },
            LastReaction = s.LastReaction is null ? null : new LastReactionStatusResponse
            {
                At = s.LastReaction.At.ToString("o"),
                Text = s.LastReaction.Text,
                TurnState = s.LastReaction.TurnState,
            },
            LastTest = s.LastTest is null ? null : new LastTestStatusResponse
            {
                At = s.LastTest.At.ToString("o"),
                State = s.LastTest.State,
                Text = s.LastTest.Text,
                ErrKind = s.LastTest.ErrKind,
            },
            LastError = s.LastError is null ? null : new LastErrorStatusResponse
            {
                Kind = s.LastError.Kind,
                Message = s.LastError.Message,
                At = s.LastError.At.ToString("o"),
            },
            ClockSkewSeconds = s.ClockSkewSeconds,
        };
    }

    public sealed record DeviceStatusResponse
    {
        [JsonPropertyName("name")] public required string Name { get; init; }
        [JsonPropertyName("baseUrl")] public required string BaseUrl { get; init; }
        [JsonPropertyName("userId")] public string? UserId { get; init; }
        [JsonPropertyName("sessionIdFragment")] public string? SessionIdFragment { get; init; }
        [JsonPropertyName("authScope")] public required string AuthScope { get; init; }
        [JsonPropertyName("expiresAt")] public string? ExpiresAt { get; init; }
    }

    public sealed record FirmwareStatusResponse
    {
        [JsonPropertyName("current")] public string? Current { get; init; }
        [JsonPropertyName("required")] public string? Required { get; init; }
    }

    public sealed record NowWatchingStatusResponse
    {
        [JsonPropertyName("title")] public required string Title { get; init; }
        [JsonPropertyName("year")] public int? Year { get; init; }
        [JsonPropertyName("users")] public string? Users { get; init; }
        [JsonPropertyName("count")] public required int Count { get; init; }
    }

    public sealed record LastReactionStatusResponse
    {
        [JsonPropertyName("at")] public required string At { get; init; }
        [JsonPropertyName("text")] public string? Text { get; init; }
        [JsonPropertyName("turnState")] public required string TurnState { get; init; }
    }

    public sealed record LastTestStatusResponse
    {
        [JsonPropertyName("at")] public required string At { get; init; }
        [JsonPropertyName("state")] public required string State { get; init; }
        [JsonPropertyName("text")] public string? Text { get; init; }
        [JsonPropertyName("errKind")] public string? ErrKind { get; init; }
    }

    public sealed record LastErrorStatusResponse
    {
        [JsonPropertyName("kind")] public required string Kind { get; init; }
        [JsonPropertyName("message")] public required string Message { get; init; }
        [JsonPropertyName("at")] public required string At { get; init; }
    }

    /// <summary>Pair/Begin &amp; Pair/Confirm: success { ok: true } | expected failure { errCode } (§0b).</summary>
    public sealed record PairResponse
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; init; }

        [JsonPropertyName("errCode")]
        public string? ErrCode { get; init; }

        public static PairResponse Success() => new() { Ok = true };

        public static PairResponse Fail(string errCode) => new() { ErrCode = errCode };
    }

    /// <summary>Pair/Cancel and Unpair success: { ok: true }.</summary>
    public sealed record OkResponse
    {
        [JsonPropertyName("ok")]
        public required bool Ok { get; init; }
    }

    /// <summary>TestReaction immediate rejection: non-2xx { errKind } (§0b — errKind vocabulary only).</summary>
    public sealed record TestRejectionResponse
    {
        [JsonPropertyName("errKind")]
        public required string ErrKind { get; init; }
    }

    /// <summary>TestReaction accepted: 200 { ok: true }, result arrives via Status.lastTest.</summary>
    public sealed record TestAcceptedResponse
    {
        [JsonPropertyName("ok")]
        public required bool Ok { get; init; }
    }

    /// <summary>Discover (manual-only v1, §0b): always 500 { error } — never [].</summary>
    public sealed record DiscoverErrorResponse
    {
        [JsonPropertyName("error")]
        public required string Error { get; init; }
    }

    /// <summary>
    /// The one non-contract JSON body: an unexpected failure inside an action is reported
    /// as JSON (NEVER MVC problem-details/HTML — app.js:59 awaits r.json() unguarded).
    /// Status never carries errCode (§0b); actions carry { errCode }.
    /// </summary>
    public sealed record ActionErrorResponse
    {
        [JsonPropertyName("errCode")]
        public string? ErrCode { get; init; }

        [JsonPropertyName("error")]
        public string? Error { get; init; }
    }

    /// <summary>GET /CodieCompanion/Options — lists for the "What it watches" section (§2g).</summary>
    public sealed record OptionsResponse
    {
        [JsonPropertyName("libraries")]
        public required IReadOnlyList<IdNamePair> Libraries { get; init; }

        [JsonPropertyName("users")]
        public required IReadOnlyList<IdNamePair> Users { get; init; }

        [JsonPropertyName("languages")]
        public required IReadOnlyList<CodeNamePair> Languages { get; init; }

        [JsonPropertyName("integrationId")]
        public required string IntegrationId { get; init; }
    }

    public sealed record IdNamePair
    {
        [JsonPropertyName("id")] public required string Id { get; init; }
        [JsonPropertyName("name")] public required string Name { get; init; }
    }

    public sealed record CodeNamePair
    {
        [JsonPropertyName("code")] public required string Code { get; init; }
        [JsonPropertyName("name")] public required string Name { get; init; }
    }

    /// <summary>POST /CodieCompanion/Pair/Begin body.</summary>
    public sealed record PairBeginRequest
    {
        [JsonPropertyName("baseUrl")] public string? BaseUrl { get; init; }
    }

    /// <summary>POST /CodieCompanion/Pair/Confirm body.</summary>
    public sealed record PairConfirmRequest
    {
        [JsonPropertyName("code")] public string? Code { get; init; }

        [JsonPropertyName("authScope")] public string? AuthScope { get; init; }
    }
}
