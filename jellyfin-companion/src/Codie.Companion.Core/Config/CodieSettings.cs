using System.Text.Json.Serialization;

namespace Codie.Companion.Core.Config
{
    /// <summary>
    /// Shared configuration schema (STRUCTURE.md §5 — no field added or removed). This is
    /// the ONE host-agnostic shape: the Jellyfin wrapper (plugin
    /// <c>PluginConfiguration</c>) delegates every property to an instance of this class,
    /// and the Plex host persists it verbatim as its <c>codie</c> config section
    /// (PLEX-ARCHITECTURE §3.3/§3.8). Property names match the shipped config-ui payload
    /// exactly: Jellyfin serializes plugin configuration with a null naming policy
    /// (PascalCase, case-sensitive), so the one mismatch (the UI's lowercase
    /// <c>from</c>/<c>to</c> schedule keys) is pinned with
    /// <see cref="JsonPropertyNameAttribute"/> on <see cref="ScheduleHours"/>.
    /// </summary>
    public class CodieSettings
    {
        /* ---- Device ---- */

        public string DeviceBaseUrl { get; set; } = string.Empty;

        /// <summary>"permanent" (default) | "session" — written by the pairing panel (F11/Q7).</summary>
        public string AuthScope { get; set; } = "permanent";

        /// <summary>"forever" (default) | "bounded" (give up after <see cref="ReconnectGiveUpMinutes"/>).</summary>
        public string ReconnectPolicy { get; set; } = "forever";

        public int ReconnectGiveUpMinutes { get; set; } = 10;

        /* ---- Managed credential fields (never rendered — §9.3) ---- */

        public string LocalSecret { get; set; } = string.Empty;

        public string UserId { get; set; } = string.Empty;

        public string LocalSessionId { get; set; } = string.Empty;

        public long? LocalSessionExpiresAtMs { get; set; }

        /* ---- What it watches ---- */

        /// <summary>Virtual-folder ids. EMPTY = NONE (owner-ratified FIX-1011: react to nothing until picked).</summary>
        public string[] EnabledLibraries { get; set; } = Array.Empty<string>();

        /// <summary>User ids. EMPTY = NONE (owner-ratified FIX-1011: never react to a friend's playback by default).</summary>
        public string[] EnabledUsers { get; set; } = Array.Empty<string>();

        public string[] ItemTypes { get; set; } = new[] { "Movies", "Episodes" };

        public string[] EnabledDays { get; set; } =
            new[] { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };

        public ScheduleHours EnabledHours { get; set; } = new();

        /* ---- Cadence ---- */

        public bool AmbientEnabled { get; set; } = true;

        public int AmbientIntervalSeconds { get; set; } = 90;

        public int AmbientJitterSeconds { get; set; } = 30;

        public int MaxReactionsPerHour { get; set; } = 40;

        public bool SkipWhenDialogRecent { get; set; } = true;

        public int DialogQuietWindowSeconds { get; set; } = 15;

        public string CommentLanguage { get; set; } = "auto";

        /* ---- Comment policy ---- */

        public string AmbientRetention { get; set; } = "none";

        public string DiagnosticRetention { get; set; } = "none";

        public bool AmbientInterrupt { get; set; }

        public bool DiagnosticInterrupt { get; set; } = true;

        public string Tools { get; set; } = "none";

        public string ReactionStyleHints { get; set; } = string.Empty;

        /* ---- Subtitles & filters ---- */

        public bool IncludeSubtitleContext { get; set; } = true;

        public int SubtitleLookBehindSeconds { get; set; } = 30;

        public int SubtitleLookAheadSeconds { get; set; } = 5;

        public string SubtitleLanguagePreference { get; set; } = "auto";

        public double SubtitleOffsetSeconds { get; set; }

        public string BlockedWords { get; set; } = string.Empty;

        public int MaxContextChars { get; set; } = 4_000;

        /* ---- Tool integration ---- */

        public bool ToolIntegrationEnabled { get; set; } = true;

        /// <summary>Stable lowercase UUID, generated once at setup (§5).</summary>
        public string IntegrationId { get; set; } = string.Empty;

        public string[] EnabledTools { get; set; } =
            new[] { "get_now_watching", "recall_recent_moments", "recall_dialog" };

        public string ExecutorReconnectPolicy { get; set; } = "always";

        public int ExecutorReconnectMinutes { get; set; } = 10;

        /* ---- Watch-log ---- */

        public int WatchLogLookbackSeconds { get; set; } = 180;

        public int WatchLogMaxEntries { get; set; } = 50;

        public bool MemoryCardsEnabled { get; set; }

        /* ---- Conversation-context feed (F19) ---- */

        public bool ContextFeedEnabled { get; set; } = true;

        public int ContextFeedTtlMs { get; set; } = 20_000;

        /* ---- Frame capture ---- */

        public string FFmpegPathOverride { get; set; } = string.Empty;

        public int FrameMaxWidth { get; set; } = 640;

        public int JpegQuality { get; set; } = 80;

        public int FrameTimeoutSeconds { get; set; } = 15;

        public string CacheDirOverride { get; set; } = string.Empty;

        /// <summary>Credentials present = paired (F11). Never on the wire (JSON + XML both skip it).</summary>
        [JsonIgnore]
        public bool IsPaired => !string.IsNullOrEmpty(LocalSecret) && !string.IsNullOrEmpty(UserId);
    }

    /// <summary>
    /// Active-hours range. The shipped UI reads/writes lowercase <c>from</c>/<c>to</c>
    /// (app.js readHours / renderDayChecks) and Jellyfin's config JSON binding is
    /// case-sensitive, so the wire names are pinned explicitly.
    /// </summary>
    public class ScheduleHours
    {
        [JsonPropertyName("from")]
        public string From { get; set; } = "00:00";

        [JsonPropertyName("to")]
        public string To { get; set; } = "23:59";
    }
}
