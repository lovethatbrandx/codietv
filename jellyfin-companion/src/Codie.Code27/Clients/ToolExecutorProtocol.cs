using System.Text.Json;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Signing;

namespace Codie.Code27.Clients;

/// <summary>Typed inbound executor frames (external_tools.py: ready | invoke | error).</summary>
public abstract record ToolExecutorInbound;

public sealed record ToolExecutorReady(long? Revision, string? Proof) : ToolExecutorInbound;

public sealed record ToolExecutorInvoke(ToolInvocation Invocation) : ToolExecutorInbound;

public sealed record ToolExecutorError(string? Code, string? Message) : ToolExecutorInbound;

/// <summary>Parses executor inbound frames and verifies the device-proof challenge.</summary>
public static class ToolExecutorProtocol
{
    public static ToolExecutorInbound? ParseInbound(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            string? type = JsonRead.GetString(root, "type");
            var data = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) ? d : default;
            return type switch
            {
                "ready" => new ToolExecutorReady(
                    JsonRead.GetLong(data, "revision"),
                    JsonRead.GetString(data, "proof")),
                "invoke" => ParseInvoke(data),
                "error" => new ToolExecutorError(
                    JsonRead.GetString(data, "code"),
                    JsonRead.GetString(data, "message")),
                _ => null,
            };
        }
    }

    private static ToolExecutorInvoke ParseInvoke(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            throw new Code27ApiException("invoke frame missing data", null, "INVALID_BODY", Code27ErrorKind.Unknown);
        }

        // One guarded reader (JsonRead) for every field — required strings keep the
        // string.Empty default (nullability), optional strings take JsonRead's null.
        var arguments = data.TryGetProperty("arguments", out var args) ? args.Clone() : default(JsonElement);
        return new ToolExecutorInvoke(new ToolInvocation
        {
            InvocationId = JsonRead.GetString(data, "invocation_id") ?? string.Empty,
            IntegrationId = JsonRead.GetString(data, "integration_id") ?? string.Empty,
            Name = JsonRead.GetString(data, "name") ?? string.Empty,
            Arguments = arguments,
            Revision = JsonRead.GetLong(data, "revision"),
            SessionId = JsonRead.GetString(data, "session_id"),
            TurnId = JsonRead.GetString(data, "turn_id"),
            RoundId = JsonRead.GetString(data, "round_id"),
            CallId = JsonRead.GetString(data, "call_id"),
            Version = JsonRead.GetString(data, "version"),
            TimeoutMs = (int?)JsonRead.GetLong(data, "timeout_ms"),
            DeadlineUnixMs = JsonRead.GetLong(data, "deadline_unix_ms"),
        });
    }

    /// <summary>
    /// Verifies the device proved it holds our credential (sign.mjs proofMatches). The device
    /// answers the `challenge` query param with HMAC(secret, codie-device-proof|v1|ws:&lt;id&gt;|challenge)
    /// in the ready frame. Until it does, nothing on the socket is believed.
    /// </summary>
    public static bool VerifyReadyProof(Code27Credentials credentials, string integrationId, string challenge, string? proof)
        => RequestSigner.ProofMatches(credentials.LocalSecret, RequestSigner.WsProofContext(integrationId), challenge, proof);
}
