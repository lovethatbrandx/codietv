using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Codie.Companion.Core.Config;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.CodieCompanion
{
    /// <summary>
    /// Jellyfin's configuration model: a DELEGATING wrapper over the shared
    /// <see cref="CodieSettings"/> schema (PLEX-ARCHITECTURE §3.3). The class name and
    /// namespace are deliberately UNCHANGED — the XML config root element is the TYPE
    /// name, so an existing install's config.xml keeps deserializing exactly as before.
    /// Every property delegates to <see cref="Settings"/>.X, so Jellyfin's own config
    /// GET/POST (flat, PascalCase, case-sensitive — JsonDefaults with a null naming
    /// policy) stays byte-identical to the pre-split model; the bridge property is
    /// ignored by BOTH serializers so the wire never gains a nested object. Property
    /// declaration order is load-bearing: it is the XML/JSON member order the golden
    /// fixtures (tests/Fixtures) pin — keep it in sync with <see cref="CodieSettings"/>.
    /// </summary>
    public class PluginConfiguration : BasePluginConfiguration
    {
        private CodieSettings _settings = new();

        /// <summary>The shared schema instance every property delegates to (never on the wire).</summary>
        [JsonIgnore, XmlIgnore]
        public CodieSettings Settings
        {
            get => _settings;
            set => _settings = value ?? new CodieSettings();
        }

        /* ---- Device ---- */

        public string DeviceBaseUrl { get => Settings.DeviceBaseUrl; set => Settings.DeviceBaseUrl = value; }

        /// <summary>"permanent" (default) | "session" — written by the pairing panel (F11/Q7).</summary>
        public string AuthScope { get => Settings.AuthScope; set => Settings.AuthScope = value; }

        /// <summary>"forever" (default) | "bounded" (give up after <see cref="ReconnectGiveUpMinutes"/>).</summary>
        public string ReconnectPolicy { get => Settings.ReconnectPolicy; set => Settings.ReconnectPolicy = value; }

        public int ReconnectGiveUpMinutes { get => Settings.ReconnectGiveUpMinutes; set => Settings.ReconnectGiveUpMinutes = value; }

        /* ---- Managed credential fields (never rendered — §9.3) ---- */

        public string LocalSecret { get => Settings.LocalSecret; set => Settings.LocalSecret = value; }

        public string UserId { get => Settings.UserId; set => Settings.UserId = value; }

        public string LocalSessionId { get => Settings.LocalSessionId; set => Settings.LocalSessionId = value; }

        public long? LocalSessionExpiresAtMs { get => Settings.LocalSessionExpiresAtMs; set => Settings.LocalSessionExpiresAtMs = value; }

        /* ---- What it watches ---- */

        /// <summary>Virtual-folder ids. EMPTY = NONE (owner-ratified FIX-1011: react to nothing until picked).</summary>
        public string[] EnabledLibraries { get => Settings.EnabledLibraries; set => Settings.EnabledLibraries = value; }

        /// <summary>User ids. EMPTY = NONE (owner-ratified FIX-1011: never react to a friend's playback by default).</summary>
        public string[] EnabledUsers { get => Settings.EnabledUsers; set => Settings.EnabledUsers = value; }

        public string[] ItemTypes { get => Settings.ItemTypes; set => Settings.ItemTypes = value; }

        public string[] EnabledDays { get => Settings.EnabledDays; set => Settings.EnabledDays = value; }

        public ScheduleHours EnabledHours { get => Settings.EnabledHours; set => Settings.EnabledHours = value; }

        /* ---- Cadence ---- */

        public bool AmbientEnabled { get => Settings.AmbientEnabled; set => Settings.AmbientEnabled = value; }

        public int AmbientIntervalSeconds { get => Settings.AmbientIntervalSeconds; set => Settings.AmbientIntervalSeconds = value; }

        public int AmbientJitterSeconds { get => Settings.AmbientJitterSeconds; set => Settings.AmbientJitterSeconds = value; }

        public int MaxReactionsPerHour { get => Settings.MaxReactionsPerHour; set => Settings.MaxReactionsPerHour = value; }

        public bool SkipWhenDialogRecent { get => Settings.SkipWhenDialogRecent; set => Settings.SkipWhenDialogRecent = value; }

        public int DialogQuietWindowSeconds { get => Settings.DialogQuietWindowSeconds; set => Settings.DialogQuietWindowSeconds = value; }

        public string CommentLanguage { get => Settings.CommentLanguage; set => Settings.CommentLanguage = value; }

        /* ---- Comment policy ---- */

        public string AmbientRetention { get => Settings.AmbientRetention; set => Settings.AmbientRetention = value; }

        public string DiagnosticRetention { get => Settings.DiagnosticRetention; set => Settings.DiagnosticRetention = value; }

        public bool AmbientInterrupt { get => Settings.AmbientInterrupt; set => Settings.AmbientInterrupt = value; }

        public bool DiagnosticInterrupt { get => Settings.DiagnosticInterrupt; set => Settings.DiagnosticInterrupt = value; }

        public string Tools { get => Settings.Tools; set => Settings.Tools = value; }

        public string ReactionStyleHints { get => Settings.ReactionStyleHints; set => Settings.ReactionStyleHints = value; }

        /* ---- Subtitles & filters ---- */

        public bool IncludeSubtitleContext { get => Settings.IncludeSubtitleContext; set => Settings.IncludeSubtitleContext = value; }

        public int SubtitleLookBehindSeconds { get => Settings.SubtitleLookBehindSeconds; set => Settings.SubtitleLookBehindSeconds = value; }

        public int SubtitleLookAheadSeconds { get => Settings.SubtitleLookAheadSeconds; set => Settings.SubtitleLookAheadSeconds = value; }

        public string SubtitleLanguagePreference { get => Settings.SubtitleLanguagePreference; set => Settings.SubtitleLanguagePreference = value; }

        public double SubtitleOffsetSeconds { get => Settings.SubtitleOffsetSeconds; set => Settings.SubtitleOffsetSeconds = value; }

        public string BlockedWords { get => Settings.BlockedWords; set => Settings.BlockedWords = value; }

        public int MaxContextChars { get => Settings.MaxContextChars; set => Settings.MaxContextChars = value; }

        /* ---- Tool integration ---- */

        public bool ToolIntegrationEnabled { get => Settings.ToolIntegrationEnabled; set => Settings.ToolIntegrationEnabled = value; }

        /// <summary>Stable lowercase UUID, generated once at setup (§5).</summary>
        public string IntegrationId { get => Settings.IntegrationId; set => Settings.IntegrationId = value; }

        public string[] EnabledTools { get => Settings.EnabledTools; set => Settings.EnabledTools = value; }

        public string ExecutorReconnectPolicy { get => Settings.ExecutorReconnectPolicy; set => Settings.ExecutorReconnectPolicy = value; }

        public int ExecutorReconnectMinutes { get => Settings.ExecutorReconnectMinutes; set => Settings.ExecutorReconnectMinutes = value; }

        /* ---- Watch-log ---- */

        public int WatchLogLookbackSeconds { get => Settings.WatchLogLookbackSeconds; set => Settings.WatchLogLookbackSeconds = value; }

        public int WatchLogMaxEntries { get => Settings.WatchLogMaxEntries; set => Settings.WatchLogMaxEntries = value; }

        public bool MemoryCardsEnabled { get => Settings.MemoryCardsEnabled; set => Settings.MemoryCardsEnabled = value; }

        /* ---- Conversation-context feed (F19) ---- */

        public bool ContextFeedEnabled { get => Settings.ContextFeedEnabled; set => Settings.ContextFeedEnabled = value; }

        public int ContextFeedTtlMs { get => Settings.ContextFeedTtlMs; set => Settings.ContextFeedTtlMs = value; }

        /* ---- Frame capture ---- */

        public string FFmpegPathOverride { get => Settings.FFmpegPathOverride; set => Settings.FFmpegPathOverride = value; }

        public int FrameMaxWidth { get => Settings.FrameMaxWidth; set => Settings.FrameMaxWidth = value; }

        public int JpegQuality { get => Settings.JpegQuality; set => Settings.JpegQuality = value; }

        public int FrameTimeoutSeconds { get => Settings.FrameTimeoutSeconds; set => Settings.FrameTimeoutSeconds = value; }

        public string CacheDirOverride { get => Settings.CacheDirOverride; set => Settings.CacheDirOverride = value; }

        /// <summary>Credentials present = paired (F11) — read through the shared schema.</summary>
        [JsonIgnore]
        public bool IsPaired => Settings.IsPaired;
    }
}
