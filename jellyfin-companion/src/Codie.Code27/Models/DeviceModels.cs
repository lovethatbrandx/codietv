using System.Text.Json;
using Codie.Code27.Http;

namespace Codie.Code27.Models;

/// <summary>GET /data/user/system — capability map gates the firmware floor (F18).</summary>
public sealed record SystemInfo
{
    public string? UserId { get; init; }

    public string? Username { get; init; }

    public IReadOnlyDictionary<string, bool> Capabilities { get; init; } = new Dictionary<string, bool>();

    public string? BuildType { get; init; }

    public string? FeatureTag { get; init; }

    public string? MachineId { get; init; }

    public string? AiLanguage { get; init; }

    public string? Language { get; init; }

    public string? LocalIp { get; init; }

    public string? Timezone { get; init; }

    public static SystemInfo FromJson(JsonElement data)
    {
        var capabilities = new Dictionary<string, bool>();
        if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("capabilities", out var caps)
            && caps.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in caps.EnumerateObject())
            {
                capabilities[property.Name] = property.Value.ValueKind == JsonValueKind.True;
            }
        }

        return new SystemInfo
        {
            UserId = JsonRead.GetString(data, "user_id"),
            Username = JsonRead.GetString(data, "username"),
            Capabilities = capabilities,
            BuildType = JsonRead.GetString(data, "build_type"),
            FeatureTag = JsonRead.GetString(data, "feature_tag"),
            MachineId = JsonRead.GetString(data, "machine_id"),
            AiLanguage = JsonRead.GetString(data, "ai_language"),
            Language = JsonRead.GetString(data, "language"),
            LocalIp = JsonRead.GetString(data, "local_ip"),
            Timezone = JsonRead.GetString(data, "timezone"),
        };
    }
}

/// <summary>GET /data/user/device/state — conversation_blocked is the cheap pre-check (IDeviceGate).</summary>
public sealed record DeviceState
{
    public required bool ConversationBlocked { get; init; }

    public string? BlockReason { get; init; }

    public bool? ScreenOn { get; init; }

    public bool? Locked { get; init; }

    public string? GameMode { get; init; }

    public string? SubMode { get; init; }

    public string? DisplayKey { get; init; }

    public static DeviceState FromJson(JsonElement data)
    {
        bool conversationBlocked = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("conversation_blocked", out var blocked)
            && blocked.ValueKind == JsonValueKind.True;
        return new DeviceState
        {
            ConversationBlocked = conversationBlocked,
            BlockReason = JsonRead.GetString(data, "block_reason"),
            ScreenOn = GetBool(data, "screen_on"),
            Locked = GetBool(data, "locked"),
            GameMode = JsonRead.GetString(data, "game_mode"),
            SubMode = JsonRead.GetString(data, "sub_mode"),
            DisplayKey = JsonRead.GetString(data, "display_key"),
        };
    }

    private static bool? GetBool(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}

/// <summary>GET /data/user/slot — the active character slot used by every turn submit.</summary>
public sealed record SlotInfo
{
    public required int SlotNumber { get; init; }

    public int? SelectedCloth { get; init; }

    public static SlotInfo FromJson(JsonElement data) => new()
    {
        // Number-kind guarded: a malformed device JSON (string slot_number) yields 0 instead
        // of InvalidOperationException (JsonRead's strictest-form rule, applied inline).
        SlotNumber = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("slot_number", out var slot)
            && slot.ValueKind == JsonValueKind.Number
            ? slot.GetInt32()
            : 0,
        SelectedCloth = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("selected_cloth", out var cloth)
            && cloth.ValueKind == JsonValueKind.Number
            ? cloth.GetInt32()
            : null,
    };
}

/// <summary>pair/request + bootstrap result consumed by pair/confirm.</summary>
public sealed record PairingChallenge
{
    public required string ChallengeId { get; init; }

    public long? ExpiresAtMs { get; init; }

    /// <summary>Bootstrap user_id; becomes Code27Credentials.UserId (local_api.py pair()).</summary>
    public string? UserId { get; init; }
}
