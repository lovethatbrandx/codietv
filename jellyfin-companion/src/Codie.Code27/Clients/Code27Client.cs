using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Codie.Code27.Http;
using Codie.Code27.Models;

namespace Codie.Code27.Clients;

/// <summary>
/// CODE27 device client. Pairing endpoints are unsigned (local_api.py public=True); all device
/// reads/writes are signed. A paired client signs in-place via the transport's credential provider.
/// </summary>
public sealed class Code27Client : ICode27Client, IDisposable
{
    private const string BootstrapPath = "/v1/api/auth/bootstrap";
    private const string PairRequestPath = "/v1/api/auth/pair/request";
    private const string PairConfirmPath = "/v1/api/auth/pair/confirm";
    private const string SystemPath = "/v1/api/data/user/system";
    private const string DeviceStatePath = "/v1/api/data/user/device/state";
    private const string SlotPath = "/v1/api/data/user/slot";
    private const string ChatTurnsPath = "/v1/api/data/user/chat/turns";

    /// <summary>Game Buddy / chat-turns.mjs poll cadence.</summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(300);

    /// <summary>chat-turns.mjs MAX_WAIT_MS: a timed-out turn is treated as heard, never resent.</summary>
    public static readonly TimeSpan DefaultTurnTimeout = TimeSpan.FromMilliseconds(180_000);

    private readonly Code27Transport _transport;
    private readonly Code27ClientOptions _options;
    private Code27Credentials? _credentials;

    /// <summary>Bootstrap user_id carried from BeginPairingAsync to ConfirmPairingAsync (local_api.py:227).</summary>
    private string? _pendingUserId;

    public Code27Client(Code27ClientOptions options, HttpMessageHandler? handler = null)
    {
        _options = options;
        _credentials = options.Credentials;
        _transport = new Code27Transport(options, handler, () => _credentials);
    }

    public Code27Credentials? Credentials => _credentials;

    public async Task<PairingChallenge> BeginPairingAsync(CancellationToken cancellationToken = default)
    {
        _pendingUserId = null;
        var bootstrap = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = BootstrapPath,
            Mode = PayloadMode.Empty,
            Signed = false,
        }, cancellationToken).ConfigureAwait(false));

        // The device signals signed-out as a200 bootstrap with no user_id (clt01.test.mjs:98-104,
        // agentd deviceAuth → DEVICE_NOT_SIGNED_IN) — pair/confirm never returns user_id.
        string? userId = JsonRead.GetString(bootstrap, "user_id");
        if (string.IsNullOrEmpty(userId))
        {
            throw new Code27ApiException(
                "device is not signed in (bootstrap returned no user_id)",
                null,
                "DEVICE_NOT_SIGNED_IN",
                Code27ErrorKind.CredentialRejection);
        }

        var request = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Post,
            PathAndQuery = PairRequestPath,
            Mode = PayloadMode.Empty,
            Body = Array.Empty<byte>(),
            Signed = false,
            Idempotent = false,
        }, cancellationToken).ConfigureAwait(false));

        // user_id comes from bootstrap and must survive to ConfirmPairingAsync (local_api.py:227).
        _pendingUserId = userId;
        return new PairingChallenge
        {
            ChallengeId = JsonRead.GetString(request, "challenge_id")
                ?? throw new Code27ApiException("pair/request returned no challenge_id", null, "INVALID_BODY", Code27ErrorKind.Unknown),
            ExpiresAtMs = JsonRead.GetLong(request, "expires_at_ms"),
            UserId = userId,
        };
    }

    public async Task<Code27Credentials> ConfirmPairingAsync(string challengeId, string pairingCode, AuthScope authScope, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["challenge_id"] = challengeId,
            ["pairing_code"] = pairingCode,
            ["auth_scope"] = authScope.ToWireValue(),
        }.ToJsonString();

        // pair/confirm never returns user_id (clt01.test.mjs:33, client_test.go:31) — the
        // bootstrap identity from BeginPairingAsync is the only source. A missing value here
        // is a caller bug (Confirm without Begin), not a device condition: fail loudly rather
        // than mint credentials that 401 on every signed call.
        string? userId = _pendingUserId;
        if (string.IsNullOrEmpty(userId))
        {
            throw new InvalidOperationException(
                "ConfirmPairingAsync requires BeginPairingAsync on this client first (bootstrap user_id)");
        }

        var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Post,
            PathAndQuery = PairConfirmPath,
            Mode = PayloadMode.Json,
            Body = Encoding.UTF8.GetBytes(body),
            ContentType = "application/json",
            Signed = false,
            Idempotent = false,
        }, cancellationToken).ConfigureAwait(false));

        var credentials = new Code27Credentials
        {
            LocalSecret = JsonRead.GetString(data, "local_secret")
                ?? throw new Code27ApiException("pair/confirm returned no local_secret", null, "INVALID_BODY", Code27ErrorKind.Unknown),
            UserId = userId,
            LocalSessionId = JsonRead.GetString(data, "local_session_id"),
            LocalSessionExpiresAtMs = JsonRead.GetLong(data, "local_session_expires_at_ms"),
            AuthScope = AuthScopeExtensions.ParseAuthScope(JsonRead.GetString(data, "auth_scope") ?? authScope.ToWireValue()),
        };
        _credentials = credentials;
        return credentials;
    }

    public async Task<Code27Credentials> PairAsync(string pairingCode, AuthScope authScope, CancellationToken cancellationToken = default)
    {
        var challenge = await BeginPairingAsync(cancellationToken).ConfigureAwait(false);
        return await ConfirmPairingAsync(challenge.ChallengeId, pairingCode, authScope, cancellationToken).ConfigureAwait(false);
    }

    public Task<SystemInfo> GetSystemAsync(CancellationToken cancellationToken = default)
        => ReadAsync(SystemPath, SystemInfo.FromJson, cancellationToken);

    public Task<DeviceState> GetDeviceStateAsync(CancellationToken cancellationToken = default)
        => ReadAsync(DeviceStatePath, DeviceState.FromJson, cancellationToken);

    public Task<SlotInfo> GetSlotAsync(CancellationToken cancellationToken = default)
        => ReadAsync(SlotPath, SlotInfo.FromJson, cancellationToken);

    public async Task<ChatTurnSnapshot> SubmitChatTurnAsync(ChatTurnRequest request, CancellationToken cancellationToken = default)
    {
        request.Validate();
        Code27Request deviceRequest;
        if (request.Input is ImageTextChatInput)
        {
            var (body, contentType) = MultipartChatTurnBody.Build(request);
            deviceRequest = new Code27Request
            {
                Method = HttpMethod.Post,
                PathAndQuery = ChatTurnsPath,
                Mode = PayloadMode.Multipart,
                Body = body,
                ContentType = contentType,
                MultipartHashMode = _transport.Options.MultipartHashMode,
            };
        }
        else
        {
            deviceRequest = new Code27Request
            {
                Method = HttpMethod.Post,
                PathAndQuery = ChatTurnsPath,
                Mode = PayloadMode.Json,
                Body = ChatTurnJson.EncodeTextTurn(request),
                ContentType = "application/json",
            };
        }

        // POST returns HTTP 200 + a turn snapshot (STRUCTURE.md §3.1) — never 202-then-poll.
        var data = ApiEnvelope.GetData(await _transport.SendAsync(deviceRequest, cancellationToken).ConfigureAwait(false));
        return ChatTurnSnapshot.FromJson(data);
    }

    public async Task<ChatTurnSnapshot> GetChatTurnAsync(string turnId, CancellationToken cancellationToken = default)
    {
        var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = ChatTurnsPath + "/" + Uri.EscapeDataString(turnId),
            Mode = PayloadMode.Empty,
        }, cancellationToken).ConfigureAwait(false));
        return ChatTurnSnapshot.FromJson(data);
    }

    public async Task<ChatTurnSnapshot> CancelChatTurnAsync(string turnId, CancellationToken cancellationToken = default)
    {
        var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Post,
            PathAndQuery = ChatTurnsPath + "/" + Uri.EscapeDataString(turnId) + "/cancel",
            Mode = PayloadMode.Empty,
            Body = Array.Empty<byte>(),
            Idempotent = false,
        }, cancellationToken).ConfigureAwait(false));
        return ChatTurnSnapshot.FromJson(data);
    }

    /// <summary>
    /// Poll a turn to a terminal state (~300 ms cadence, MAX_WAIT_MS 180 s).
    /// On wait-budget expiry the last snapshot is returned unchanged — the turn is TREATED
    /// AS HEARD, never resent (STRUCTURE.md §3.1). Two guards bound the wait: the injected
    /// clock deadline (deterministic under test) and a linked budget token (monotonic
    /// timer) that cancels in-flight polls, transport retries and backoff delays so a
    /// single poll can never burn past the budget (local_api.py:262 clamps per-poll
    /// timeout to the remaining budget the same way).
    /// </summary>
    public async Task<ChatTurnSnapshot> WaitForTurnAsync(string turnId, TimeSpan? timeout = null, TimeSpan? pollInterval = null, CancellationToken cancellationToken = default)
    {
        var budget = timeout ?? DefaultTurnTimeout;
        var interval = pollInterval ?? DefaultPollInterval;
        var deadline = _options.Clock.UtcNow + budget;

        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgetCts.CancelAfter(budget > TimeSpan.Zero ? budget : TimeSpan.Zero);

        ChatTurnSnapshot snapshot;
        try
        {
            snapshot = await GetChatTurnAsync(turnId, budgetCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budgetCts.IsCancellationRequested)
        {
            throw new Code27ApiException(
                $"turn wait budget {budget} elapsed before the first snapshot",
                null, null, Code27ErrorKind.Timeout);
        }

        while (!snapshot.IsTerminal)
        {
            if (_options.Clock.UtcNow >= deadline)
            {
                // Timed out: treat as heard (STRUCTURE.md §3.1). Never resend.
                return snapshot;
            }

            try
            {
                await Task.Delay(interval, budgetCts.Token).ConfigureAwait(false);
                snapshot = await GetChatTurnAsync(turnId, budgetCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Budget exhausted mid-wait: last snapshot stands, treated as heard.
                return snapshot;
            }
        }

        return snapshot;
    }

    private async Task<T> ReadAsync<T>(string path, Func<JsonElement, T> map, CancellationToken cancellationToken)
    {
        var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = path,
            Mode = PayloadMode.Empty,
        }, cancellationToken).ConfigureAwait(false));
        return map(data);
    }

    public void Dispose() => _transport.Dispose();
}
