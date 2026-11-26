using System.Text.Json;

namespace Codie.Code27.Http;

/// <summary>
/// The one guarded JSON property reader (was copy-pasted ≥5× with divergent guards).
/// Strictest form: outer <c>ValueKind == Object</c> plus exact value-kind match — malformed
/// device JSON yields the default instead of throwing.
/// </summary>
internal static class JsonRead
{
    public static string? GetString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long? GetLong(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : null;
}
