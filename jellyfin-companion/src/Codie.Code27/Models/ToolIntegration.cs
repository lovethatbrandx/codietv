using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codie.Code27.Models;

/// <summary>Tool risk class declared by the application (external_tools.py risk field).</summary>
public enum ToolRisk
{
    Read,
    Reversible,
    Consequential,
}

/// <summary>
/// One external tool declaration (catalog PUT items, external_tools.py + openapi).
/// Parameters and ResultSchema are JSON Schema object roots.
/// </summary>
public sealed record ToolDefinition
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    public required string Description { get; init; }

    /// <summary>JSON Schema for the arguments object.</summary>
    public required JsonElement Parameters { get; init; }

    /// <summary>JSON Schema for the result data object.</summary>
    public required JsonElement ResultSchema { get; init; }

    public ToolRisk Risk { get; init; } = ToolRisk.Read;

    public bool Idempotent { get; init; } = true;

    public bool ConfirmationRequired { get; init; }

    /// <summary>Device execution budget in ms (openapi range 100..20000, default 5000).</summary>
    public int TimeoutMs { get; init; } = 5000;

    // Device-side name/version rules (clt01 via agentd catalog.mjs — the mirror of
    // schema.go ValidateSchema and the external-tools field checks).
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{0,23}$", RegexOptions.CultureInvariant);

    private static readonly Regex VersionPattern = new("^[A-Za-z0-9_.-]{1,32}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Full device-side validation; messages carry the catalog index when available.
    /// </summary>
    public void Validate() => ValidateAt($"tool '{Name}'");

    /// <summary>
    /// Ports agentd's <c>validateTools</c> + <c>checkSchemaShape</c> (catalog.mjs, mirroring
    /// clt01 schema.go) PLUS the schema.go rules catalog.mjs leaves to the device (depth,
    /// keyword and size caps), so an illegal tool fails LOCALLY with a <c>tools[i].field…</c>
    /// message instead of the device answering 400 INVALID_ARGUMENT.
    /// </summary>
    internal void ValidateAt(string at)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new ArgumentException($"{at}.name is required");
        }

        if (!NamePattern.IsMatch(Name))
        {
            throw new ArgumentException($"{at}.name must match ^[a-z][a-z0-9_]{{0,23}}$");
        }

        if (Version is null || !VersionPattern.IsMatch(Version))
        {
            throw new ArgumentException($"{at}.version must match ^[A-Za-z0-9_.-]{{1,32}}$");
        }

        string description = (Description ?? string.Empty).Trim();
        if (description.Length == 0 || description.Length > 512)
        {
            throw new ArgumentException($"{at}.description must be 1-512 characters");
        }

        if (!IsObjectSchema(Parameters))
        {
            throw new ArgumentException($"{at}.parameters must be an object schema");
        }

        if (!IsObjectSchema(ResultSchema))
        {
            throw new ArgumentException($"{at}.result_schema must be an object schema");
        }

        CheckSchemaShape(Parameters, $"{at}.parameters");
        CheckSchemaShape(ResultSchema, $"{at}.result_schema");
        CheckSchemaSize(Parameters, $"{at}.parameters");
        CheckSchemaSize(ResultSchema, $"{at}.result_schema");

        if (!Enum.IsDefined(Risk))
        {
            throw new ArgumentException($"{at}.risk must be read, reversible or consequential");
        }

        if (TimeoutMs is < 100 or > 20000)
        {
            throw new ArgumentException($"{at}.timeout_ms must be 100-20000, got {TimeoutMs}");
        }

        // idempotent / confirmation_required are compile-time booleans in C# — the
        // device's typeof-boolean check cannot fail here.
    }

    private static bool IsObjectSchema(JsonElement schema)
        => schema.ValueKind == JsonValueKind.Object
           && schema.TryGetProperty("type", out var type)
           && type.ValueKind == JsonValueKind.String
           && type.GetString() == "object";

    // Device-side schema caps (clt01 schema.go, mirroring catalog.mjs's reference): a
    // schema beyond any of these is a device 400 INVALID_ARGUMENT — fail locally instead.
    private const int SchemaMaxDepth = 6;

    private const int SchemaMaxProperties = 64;

    private const int SchemaMaxBytes = 8 * 1024;

    /// <summary>
    /// clt01 schema.go ValidateSchema (via catalog.mjs checkSchemaShape, plus the schema.go
    /// rules catalog.mjs leaves to the device): every object schema declares
    /// <c>properties</c> (at most 64) AND <c>additionalProperties: false</c>, every array
    /// schema declares <c>items</c>, <c>required</c> is a list of distinct strings that all
    /// exist in <c>properties</c>, <c>type</c> is a single string (the device rejects
    /// unions like <c>["string","null"]</c>), no <c>$ref</c>/<c>pattern</c> keywords, and
    /// nesting is capped at depth 6 (root = 1). Each rule fails LOCALLY with the device's
    /// message instead of a device 400 INVALID_ARGUMENT (bug 3: fail at the door).
    /// </summary>
    private static void CheckSchemaShape(JsonElement schema, string at)
        => CheckSchemaShape(schema, at, depth: 1);

    private static void CheckSchemaShape(JsonElement schema, string at, int depth)
    {
        if (depth > SchemaMaxDepth)
        {
            throw new ArgumentException($"{at} exceeds the device's schema depth cap of {SchemaMaxDepth}");
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"{at} must be a schema object");
        }

        if (schema.TryGetProperty("$ref", out _))
        {
            throw new ArgumentException($"{at} must not use $ref (outside the device's schema subset)");
        }

        if (schema.TryGetProperty("pattern", out _))
        {
            throw new ArgumentException($"{at} must not use pattern (outside the device's schema subset)");
        }

        string? kind;
        if (schema.TryGetProperty("type", out JsonElement type))
        {
            if (type.ValueKind != JsonValueKind.String)
            {
                // e.g. ["string","null"]: previously kind resolved to null and the union
                // rode straight through to the device's 400.
                throw new ArgumentException($"{at}.type must be a single string — the device rejects type unions");
            }

            kind = type.GetString();
        }
        else
        {
            kind = null;
        }

        if (kind == "array")
        {
            if (!schema.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"{at} must declare items");
            }

            CheckSchemaShape(items, $"{at}.items", depth + 1);
            return;
        }

        if (kind != "object")
        {
            return;
        }

        if (!schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"{at} must declare properties");
        }

        if (!schema.TryGetProperty("additionalProperties", out var additional)
            || additional.ValueKind != JsonValueKind.False)
        {
            throw new ArgumentException($"{at} must set additionalProperties: false");
        }

        int propertyCount = 0;
        foreach (JsonProperty property in properties.EnumerateObject())
        {
            if (++propertyCount > SchemaMaxProperties)
            {
                throw new ArgumentException($"{at} exceeds the device's {SchemaMaxProperties}-property cap");
            }

            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"{at}.properties.{property.Name} must be a schema object");
            }

            CheckSchemaShape(property.Value, $"{at}.properties.{property.Name}", depth + 1);
        }

        if (!schema.TryGetProperty("required", out var required))
        {
            return;
        }

        if (required.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException($"{at}.required must be a list");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entry in required.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException($"{at}.required entries must be strings");
            }

            string key = entry.GetString()!;
            if (!seen.Add(key))
            {
                throw new ArgumentException($"{at}.required repeats {key}");
            }

            if (!properties.TryGetProperty(key, out _))
            {
                throw new ArgumentException($"{at}.required names {key}, which is not in properties");
            }
        }
    }

    /// <summary>clt01's 8 KiB cap, measured per schema (parameters and result_schema each).</summary>
    private static void CheckSchemaSize(JsonElement schema, string at)
    {
        if (Encoding.UTF8.GetByteCount(schema.GetRawText()) > SchemaMaxBytes)
        {
            throw new ArgumentException($"{at} exceeds the device's 8 KiB schema cap");
        }
    }
}

/// <summary>An external-tool catalog to register (PUT /data/user/tool-integrations/{id}).</summary>
public sealed record ToolCatalog
{
    public const int MaxTools = 16;

    public required string Name { get; init; }

    public bool Enabled { get; init; } = true;

    public IReadOnlyList<ToolDefinition> Tools { get; init; } = Array.Empty<ToolDefinition>();

    public void Validate()
    {
        if (Tools.Count == 0)
        {
            // catalog.mjs validateTools: "tools must be a non-empty list" — the device 400s
            // an empty catalog, and the executor's backoff loop would retry that guaranteed
            // failure forever (bug 3 through a different door). Fail at the door instead.
            throw new ArgumentException("catalog needs at least one tool", nameof(Tools));
        }

        if (Tools.Count > MaxTools)
        {
            throw new ArgumentException($"catalog holds {Tools.Count} tools; the device caps at {MaxTools}", nameof(Tools));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Tools.Count; i++)
        {
            ToolDefinition tool = Tools[i];
            string at = $"tools[{i}]";
            tool.ValidateAt(at);
            if (!seen.Add(tool.Name))
            {
                throw new ArgumentException($"{at}.name {tool.Name} is repeated");
            }
        }
    }
}

/// <summary>GET revision result: 404 on the device means "create at revision 0".</summary>
public sealed record ToolCatalogRevision(bool Exists, long Revision);

/// <summary>Serializes the catalog PUT body: {protocol_version, expected_revision, name, enabled, tools}.</summary>
public static class ToolCatalogJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    public static byte[] EncodeRegister(ToolCatalog catalog, long expectedRevision)
    {
        catalog.Validate();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("protocol_version", "v1");
            writer.WriteNumber("expected_revision", expectedRevision);
            writer.WriteString("name", catalog.Name);
            writer.WriteBoolean("enabled", catalog.Enabled);
            writer.WritePropertyName("tools");
            writer.WriteStartArray();
            foreach (var tool in catalog.Tools)
            {
                writer.WriteStartObject();
                writer.WriteString("name", tool.Name);
                writer.WriteString("version", tool.Version);
                writer.WriteString("description", tool.Description);
                writer.WritePropertyName("parameters");
                tool.Parameters.WriteTo(writer);
                writer.WritePropertyName("result_schema");
                tool.ResultSchema.WriteTo(writer);
                writer.WriteString("risk", tool.Risk switch
                {
                    ToolRisk.Read => "read",
                    ToolRisk.Reversible => "reversible",
                    ToolRisk.Consequential => "consequential",
                    _ => throw new ArgumentOutOfRangeException(nameof(tool)),
                });
                writer.WriteBoolean("idempotent", tool.Idempotent);
                writer.WriteBoolean("confirmation_required", tool.ConfirmationRequired);
                writer.WriteNumber("timeout_ms", tool.TimeoutMs);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
