using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codie.Code27;

/// <summary>
/// Reads/writes the credentials file shape used by the official Python example
/// (local_api.py): local_secret, user_id, local_session_id,
/// local_session_expires_at_ms, auth_scope. Null session fields are omitted.
/// </summary>
public static class Code27CredentialsJson
{
    public static string Write(Code27Credentials credentials)
    {
        var node = new JsonObject
        {
            ["local_secret"] = credentials.LocalSecret,
            ["user_id"] = credentials.UserId,
        };
        if (credentials.LocalSessionId is not null)
        {
            node["local_session_id"] = credentials.LocalSessionId;
        }

        if (credentials.LocalSessionExpiresAtMs is not null)
        {
            node["local_session_expires_at_ms"] = credentials.LocalSessionExpiresAtMs;
        }

        node["auth_scope"] = credentials.AuthScope.ToWireValue();
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static Code27Credentials Read(string json)
    {
        var node = JsonNode.Parse(json) as JsonObject
            ?? throw new JsonException("credentials file must contain a JSON object");
        return new Code27Credentials
        {
            LocalSecret = node["local_secret"]?.GetValue<string>()
                ?? throw new JsonException("credentials file is missing local_secret"),
            UserId = node["user_id"]?.GetValue<string>() ?? "",
            LocalSessionId = node["local_session_id"]?.GetValue<string>(),
            LocalSessionExpiresAtMs = node["local_session_expires_at_ms"]?.GetValue<long?>(),
            AuthScope = AuthScopeExtensions.ParseAuthScope(node["auth_scope"]?.GetValue<string>() ?? "permanent"),
        };
    }
}
