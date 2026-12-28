using System.Text;
using System.Text.Json;
using System.Xml.Serialization;
using Codie.Companion.Core.Config;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// PLEX-ARCHITECTURE §3.3/§6.2: the config split (flat PluginConfiguration → delegating
/// Jellyfin wrapper over the shared CodieSettings) must be BYTE-COMPATIBLE with the
/// pre-refactor model. The goldens under Fixtures/ were captured from the PRE-SPLIT build;
/// the wrapper reproduces both wires byte-for-byte and reads them back — the pins are
/// recorded, never assumed. Root element stays "PluginConfiguration" (the XML root is the
/// TYPE name, so existing installs' config.xml keeps loading).
/// </summary>
public class ConfigByteCompatTests
{
    /// <summary>Jellyfin's plugin-config JSON binding: PascalCase, case-sensitive.</summary>
    private static readonly JsonSerializerOptions JellyfinConfigJson = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = false,
    };

    /// <summary>The exact populated sample the goldens were captured from — keep in sync
    /// with Fixtures/ (a drift here is exactly what the byte pins exist to catch).</summary>
    private static PluginConfiguration Populated() => new()
    {
        DeviceBaseUrl = "http://192.168.1.253:8081",
        AuthScope = "session",
        ReconnectPolicy = "bounded",
        ReconnectGiveUpMinutes = 7,
        LocalSecret = "golden-secret",
        UserId = "golden-user",
        LocalSessionId = "golden-session",
        LocalSessionExpiresAtMs = 1_790_000_000_000,
        EnabledLibraries = new[] { "0f9c2f8a1b3d4e5a8b7c6d5e4f3a2b1c", "aa11bb22cc33dd44ee55ff6677889900" },
        EnabledUsers = new[] { "user-a", "user-b" },
        ItemTypes = new[] { "Movies" },
        EnabledDays = new[] { "mon", "tue", "wed", "thu", "fri" },
        EnabledHours = new ScheduleHours { From = "18:30", To = "23:15" },
        AmbientEnabled = false,
        AmbientIntervalSeconds = 45,
        AmbientJitterSeconds = 11,
        MaxReactionsPerHour = 12,
        SkipWhenDialogRecent = false,
        DialogQuietWindowSeconds = 9,
        CommentLanguage = "ja",
        AmbientRetention = "chat",
        DiagnosticRetention = "full",
        AmbientInterrupt = true,
        DiagnosticInterrupt = false,
        Tools = "all",
        ReactionStyleHints = "dry, terse",
        IncludeSubtitleContext = false,
        SubtitleLookBehindSeconds = 42,
        SubtitleLookAheadSeconds = 3,
        SubtitleLanguagePreference = "de",
        SubtitleOffsetSeconds = 1.5,
        BlockedWords = "alpha\r\nbeta",
        MaxContextChars = 2_500,
        ToolIntegrationEnabled = false,
        IntegrationId = "golden-integration",
        EnabledTools = new[] { "get_now_watching", "recall_dialog" },
        ExecutorReconnectPolicy = "never",
        ExecutorReconnectMinutes = 3,
        WatchLogLookbackSeconds = 300,
        WatchLogMaxEntries = 9,
        MemoryCardsEnabled = true,
        ContextFeedEnabled = false,
        ContextFeedTtlMs = 15_000,
        FFmpegPathOverride = @"C:\tools\ffmpeg.exe",
        FrameMaxWidth = 1280,
        JpegQuality = 66,
        FrameTimeoutSeconds = 9,
        CacheDirOverride = @"C:\cache\subs",
    };

    private static string GoldenPath(string name)
        => Path.Combine(RepoRoot.Value, "tests", "Jellyfin.Plugin.CodieCompanion.Tests", "Fixtures", name);

    private static byte[] SerializeXml(object config)
    {
        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var stream = new MemoryStream();
        serializer.Serialize(stream, config);
        return stream.ToArray();
    }

    [Fact]
    public void WrapperJson_ReproducesThePreSplitGolden_ByteForByte()
    {
        byte[] golden = File.ReadAllBytes(GoldenPath("PluginConfiguration.golden.json"));

        byte[] actual = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Populated(), JellyfinConfigJson));

        Assert.Equal(golden, actual);
    }

    [Fact]
    public void WrapperJson_ReadsTheGoldenBack()
    {
        string golden = File.ReadAllText(GoldenPath("PluginConfiguration.golden.json"));

        CodieSettings? shared = JsonSerializer.Deserialize<PluginConfiguration>(golden, JellyfinConfigJson)?.Settings;

        Assert.NotNull(shared);
        Assert.Equal("session", shared!.AuthScope);
        Assert.Equal("golden-secret", shared.LocalSecret);
        Assert.Equal(1_790_000_000_000, shared.LocalSessionExpiresAtMs);
        Assert.Equal(new[] { "user-a", "user-b" }, shared.EnabledUsers);
        Assert.Equal("18:30", shared.EnabledHours.From); // schedule wire keys stay lowercase
        Assert.Equal("23:15", shared.EnabledHours.To);
        Assert.Equal("alpha\r\nbeta", shared.BlockedWords);
        Assert.True(shared.IsPaired); // never on the wire, still derived correctly
    }

    [Fact]
    public void WrapperXml_ReproducesThePreSplitGolden_ByteForByte()
    {
        byte[] golden = File.ReadAllBytes(GoldenPath("PluginConfiguration.golden.xml"));

        byte[] actual = SerializeXml(Populated());

        Assert.Equal(golden, actual);
    }

    [Fact]
    public void WrapperXml_RootStaysTheTypeName_AndReadsTheGoldenBack()
    {
        byte[] golden = File.ReadAllBytes(GoldenPath("PluginConfiguration.golden.xml"));

        // The XML root element IS the type name (config.xml compat): "PluginConfiguration".
        string header = Encoding.UTF8.GetString(golden, 0, Math.Min(256, golden.Length));
        Assert.Contains("<PluginConfiguration ", header);

        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var stream = new MemoryStream(golden);
        var wrapper = (PluginConfiguration?)serializer.Deserialize(stream);

        Assert.NotNull(wrapper);
        CodieSettings shared = wrapper!.Settings;
        Assert.Equal("http://192.168.1.253:8081", shared.DeviceBaseUrl);
        Assert.Equal(new[] { "Movies" }, shared.ItemTypes);
        Assert.Equal(1280, shared.FrameMaxWidth);
        Assert.Equal("golden-integration", shared.IntegrationId);
        Assert.True(shared.IsPaired); // derived from credentials, never an XML element
    }

    [Fact]
    public void BridgeProperties_NeverReachEitherWire()
    {
        // Settings is the internal bridge: [JsonIgnore] + [XmlIgnore] — the flat
        // pre-split wire must not gain a nested object on either serializer.
        string json = JsonSerializer.Serialize(Populated(), JellyfinConfigJson);
        Assert.DoesNotContain("\"Settings\"", json, StringComparison.Ordinal);

        string xml = Encoding.UTF8.GetString(SerializeXml(Populated()));
        Assert.DoesNotContain("<Settings>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<IsPaired>", xml, StringComparison.Ordinal);
    }
}
