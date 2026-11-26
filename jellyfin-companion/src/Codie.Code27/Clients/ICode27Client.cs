using Codie.Code27.Models;

namespace Codie.Code27.Clients;

/// <summary>
/// CODE27 device client (STRUCTURE.md §3.1). Pairing runs unsigned; every other call is
/// signed per the CODE27 contract. Chat turns: POST returns HTTP 200 + turn snapshot (never
/// 202-then-poll); the caller polls GET to a terminal state at ~300 ms.
/// </summary>
public interface ICode27Client
{
    /// <summary>Bootstrap + pair/request + pair/confirm in one call (local_api.py pair()).</summary>
    Task<Code27Credentials> PairAsync(string pairingCode, AuthScope authScope, CancellationToken cancellationToken = default);

    /// <summary>Bootstrap + pair/request; returns the challenge the device shows a code for.</summary>
    Task<PairingChallenge> BeginPairingAsync(CancellationToken cancellationToken = default);

    /// <summary>pair/confirm with the on-device 6-digit code; mints the credentials.</summary>
    Task<Code27Credentials> ConfirmPairingAsync(string challengeId, string pairingCode, AuthScope authScope, CancellationToken cancellationToken = default);

    /// <summary>GET /data/user/system — capability map (firmware floor gate F18).</summary>
    Task<SystemInfo> GetSystemAsync(CancellationToken cancellationToken = default);

    /// <summary>GET /data/user/device/state — conversation_blocked pre-check.</summary>
    Task<DeviceState> GetDeviceStateAsync(CancellationToken cancellationToken = default);

    /// <summary>GET /data/user/slot — active character slot, fetched at submit time.</summary>
    Task<SlotInfo> GetSlotAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Submit one turn. Text input travels as JSON; image_text as multipart (parts `request` + `image`).
    /// Returns the HTTP 200 turn snapshot (state queued/thinking). Optional fields are omitted unless non-default.
    /// </summary>
    Task<ChatTurnSnapshot> SubmitChatTurnAsync(ChatTurnRequest request, CancellationToken cancellationToken = default);

    /// <summary>GET one turn snapshot.</summary>
    Task<ChatTurnSnapshot> GetChatTurnAsync(string turnId, CancellationToken cancellationToken = default);

    /// <summary>POST turn cancel.</summary>
    Task<ChatTurnSnapshot> CancelChatTurnAsync(string turnId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Poll a turn to a terminal state (~300 ms cadence). On timeout the last snapshot is returned
    /// unchanged and the turn is TREATED AS HEARD — never resent. A terminal failed/cancelled turn
    /// is returned as-is; call <see cref="ChatTurnSnapshot.EnsureSuccess"/> to throw.
    /// </summary>
    Task<ChatTurnSnapshot> WaitForTurnAsync(string turnId, TimeSpan? timeout = null, TimeSpan? pollInterval = null, CancellationToken cancellationToken = default);
}
