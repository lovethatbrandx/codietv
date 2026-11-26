using System.Text.Json;
using Codie.Code27.Http;

namespace Codie.Code27.Models;

public sealed record ChatTurnErrorInfo(string? Code, string? Message, string? Reason, bool? Retryable);

/// <summary>Turn snapshot (OpenAPI ChatTurnSnapshot) — the POST /chat/turns and GET /chat/turns/{id} payload.</summary>
public sealed record ChatTurnSnapshot
{
    public required string TurnId { get; init; }

    public required TurnState State { get; init; }

    public string AssistantText { get; init; } = string.Empty;

    public ChatTurnErrorInfo? Error { get; init; }

    public Guid? RequestId { get; init; }

    public string? InputType { get; init; }

    public int? Slot { get; init; }

    public bool InputComplete { get; init; }

    public string? Transcript { get; init; }

    public long? CreatedAtMs { get; init; }

    public long? UpdatedAtMs { get; init; }

    public bool IsTerminal => State.IsTerminal();

    public static ChatTurnSnapshot FromJson(JsonElement data)
    {
        string turnId = JsonRead.GetString(data, "turn_id")
            ?? throw new Code27ApiException("turn snapshot is missing turn_id", null, "INVALID_BODY", Code27ErrorKind.Unknown);
        var state = TurnStateExtensions.ParseTurnState(JsonRead.GetString(data, "state"));

        ChatTurnErrorInfo? error = null;
        if (data.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
        {
            error = new ChatTurnErrorInfo(
                JsonRead.GetString(err, "code"),
                JsonRead.GetString(err, "message"),
                JsonRead.GetString(err, "reason"),
                err.TryGetProperty("retryable", out var retryable) && retryable.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? retryable.GetBoolean()
                    : null);
        }

        Guid? requestId = null;
        if (Guid.TryParse(JsonRead.GetString(data, "request_id"), out var parsed))
        {
            requestId = parsed;
        }

        return new ChatTurnSnapshot
        {
            TurnId = turnId,
            State = state,
            AssistantText = JsonRead.GetString(data, "assistant_text") ?? string.Empty,
            Error = error,
            RequestId = requestId,
            InputType = JsonRead.GetString(data, "input_type"),
            Slot = data.TryGetProperty("slot", out var slot) && slot.ValueKind == JsonValueKind.Number ? slot.GetInt32() : null,
            InputComplete = data.TryGetProperty("input_complete", out var ic) && ic.ValueKind == JsonValueKind.True,
            Transcript = JsonRead.GetString(data, "transcript"),
            CreatedAtMs = JsonRead.GetLong(data, "created_at_ms"),
            UpdatedAtMs = JsonRead.GetLong(data, "updated_at_ms"),
        };
    }

    /// <summary>
    /// Throws a classified exception when the turn reached a non-success terminal state.
    /// A non-terminal snapshot means the wait budget ran out — that turn is TREATED AS HEARD
    /// (STRUCTURE.md §3.1: never resend) and must not be thrown as a failure.
    /// </summary>
    public ChatTurnSnapshot EnsureSuccess()
    {
        if (State == TurnState.Failed || State == TurnState.Cancelled)
        {
            throw Code27ApiException.FromTurnError(null, Error?.Code, Error?.Message, Error?.Reason, Error?.Retryable);
        }

        return this;
    }
}
