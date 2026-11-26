using System.Text;
using System.Text.Json;

namespace Codie.Code27.Http;

/// <summary>
/// Success envelope: {success, data, message?}. Device endpoints wrap payloads in "data";
/// some return success flags without data. Parsing is defensive: an unexpected shape is
/// a protocol error, not a crash.
/// </summary>
public static class ApiEnvelope
{
    public static JsonElement GetData(Code27Response response)
    {
        using var doc = ParseDocument(response);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
        {
            return data.Clone();
        }

        return root.Clone();
    }

    /// <summary>
    /// 2xx is not success until the envelope says so: the device answers failures as
    /// HTTP 200 {success:false, code} as well as non-2xx (clt01.test.mjs:66-72,
    /// device-client.mjs parse()). Empty and non-JSON 2xx bodies pass through (the
    /// reference tolerates them; callers that need data fail in GetData).
    /// </summary>
    public static void EnsureSuccess(Code27Response response)
    {
        if (response.BodyBytes.Length == 0)
        {
            return;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(response.BodyBytes);
        }
        catch (JsonException)
        {
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("success", out var success)
                || success.ValueKind != JsonValueKind.False)
            {
                return;
            }

            var envelope = DeviceErrorEnvelope.Parse(response.BodyBytes);
            throw new Code27ApiException(
                envelope.Message ?? "device reported success=false",
                response.StatusCode,
                envelope.Code,
                Code27ErrorClassifier.Classify(response.StatusCode, envelope.Code),
                envelope.Reason,
                envelope.Retryable,
                DeviceErrorEnvelope.Truncate(Encoding.UTF8.GetString(response.BodyBytes)));
        }
    }

    private static JsonDocument ParseDocument(Code27Response response)
    {
        try
        {
            return JsonDocument.Parse(response.BodyBytes);
        }
        catch (JsonException ex)
        {
            throw new Code27ApiException(
                $"unexpected non-JSON response (HTTP {response.StatusCode})",
                response.StatusCode,
                null,
                Code27ErrorKind.Unknown,
                responseBody: DeviceErrorEnvelope.Truncate(Encoding.UTF8.GetString(response.BodyBytes)),
                innerException: ex);
        }
    }

    // The 512-char body cap lives on DeviceErrorEnvelope — one implementation shared with
    // Code27Transport (ApiEnvelope used to carry a byte-identical private copy).
}
