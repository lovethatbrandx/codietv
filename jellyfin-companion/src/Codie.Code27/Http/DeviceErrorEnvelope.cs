using System.Text.Json;

namespace Codie.Code27.Http;

/// <summary>Device error envelope: {success:false, code?, message?, reason?, retryable?, error?}.</summary>
public sealed record DeviceErrorEnvelope(string? Code, string? Message, string? Reason, bool? Retryable, string? ErrorText)
{
    public static DeviceErrorEnvelope Parse(byte[] body)
    {
        if (body.Length == 0)
        {
            return new DeviceErrorEnvelope(null, null, null, null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new DeviceErrorEnvelope(null, Truncate(System.Text.Encoding.UTF8.GetString(body)), null, null, null);
            }

            string? code = JsonRead.GetString(root, "code");
            string? message = JsonRead.GetString(root, "message");
            string? reason = JsonRead.GetString(root, "reason");
            bool? retryable = root.TryGetProperty("retryable", out var r) && r.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? r.GetBoolean()
                : null;
            string? errorText = null;
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String)
                {
                    errorText = error.GetString();
                }
                else if (error.ValueKind == JsonValueKind.Object)
                {
                    code ??= JsonRead.GetString(error, "code");
                    message ??= JsonRead.GetString(error, "message");
                    reason ??= JsonRead.GetString(error, "reason");
                }
            }

            return new DeviceErrorEnvelope(code, message, reason, retryable, errorText);
        }
        catch (JsonException)
        {
            return new DeviceErrorEnvelope(null, Truncate(System.Text.Encoding.UTF8.GetString(body)), null, null, null);
        }
    }

    /// <summary>The one 512-char response-body cap (shared with ApiEnvelope/Code27Transport).</summary>
    internal static string Truncate(string text) => text.Length <= 512 ? text : text[..512];
}
