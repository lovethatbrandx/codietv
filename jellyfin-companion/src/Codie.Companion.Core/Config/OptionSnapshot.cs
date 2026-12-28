using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Reactions;

namespace Codie.Companion.Core.Config
{
    /// <summary>
    /// Config → runtime options mapping (WAVE3-SPEC §2f / §3 "options mapping incl. §5
    /// fields"). Built ONCE per cadence tick from <see cref="IConfigSource.Current"/> and
    /// used for the whole tick — no mid-tick mutation; a Dashboard save takes effect on
    /// the NEXT tick.
    /// </summary>
    public sealed record OptionSnapshot
    {
        public required CodieSettings Config { get; init; }

        public required FilterOptions Filter { get; init; }

        public required ReactionEngineOptions Engine { get; init; }

        public required SubtitleWindowOptions Subtitles { get; init; }

        public required FrameOptions Frame { get; init; }

        public required WatchLogOptions WatchLog { get; init; }

        /// <summary>ContextFeedEnabled (F19).</summary>
        public required bool FeedEnabled { get; init; }

        /// <summary>ContextFeedTtlMs (default 20 000).</summary>
        public required long FeedTtlMs { get; init; }

        /// <summary>Feed refresh cadence: half the TTL, so one lost PUT still leaves the
        /// context fresh for half a TTL (F19 "refreshed on cadence ticks", TTL backstop).</summary>
        public TimeSpan FeedInterval => TimeSpan.FromMilliseconds(Math.Max(1_000, FeedTtlMs / 2));

        public required WatchFilter Filter_ { get; init; }

        public static OptionSnapshot From(CodieSettings config, string defaultLocale)
        {
            ArgumentNullException.ThrowIfNull(config);
            string locale = string.IsNullOrWhiteSpace(config.CommentLanguage) || config.CommentLanguage == "auto"
                ? defaultLocale
                : config.CommentLanguage;

            return new OptionSnapshot
            {
                Config = config,
                Filter = new FilterOptions
                {
                    BlockedWords = SplitLines(config.BlockedWords),
                    MaxContextChars = Math.Max(1, config.MaxContextChars),
                },
                Engine = new ReactionEngineOptions
                {
                    AmbientRetention = ToRetention(config.AmbientRetention),
                    DiagnosticRetention = ToRetention(config.DiagnosticRetention),
                    AmbientInterrupt = config.AmbientInterrupt,
                    DiagnosticInterrupt = config.DiagnosticInterrupt,
                    Tools = string.Equals(config.Tools, "all", StringComparison.OrdinalIgnoreCase)
                        ? ReactionTools.All
                        : ReactionTools.None,
                    Locale = locale,
                },
                Subtitles = new SubtitleWindowOptions
                {
                    LookBehind = TimeSpan.FromSeconds(Math.Max(0, config.SubtitleLookBehindSeconds)),
                    LookAhead = TimeSpan.FromSeconds(Math.Max(0, config.SubtitleLookAheadSeconds)),
                    OffsetSeconds = config.SubtitleOffsetSeconds,
                    LanguagePreference = string.IsNullOrWhiteSpace(config.SubtitleLanguagePreference)
                        || config.SubtitleLanguagePreference == "auto"
                        ? null
                        : config.SubtitleLanguagePreference,
                },
                Frame = new FrameOptions
                {
                    JpegQuality = Math.Clamp(config.JpegQuality, 1, 100),

                    // The config UI allows up to 1920, but the device's hard cap is
                    // DeviceImageMaxSide (1280): a FrameMaxWidth above the cap makes every
                    // ladder rung interpolate toward a target over 1280, so wide sources
                    // would Oversized on every tick — Codie permanently blind even though
                    // scale=1280 would fit. The cap wins over the config floor.
                    FrameMaxWidth = Math.Min(Math.Max(1, config.FrameMaxWidth), FrameOptions.DeviceImageMaxSide),
                    TimeoutSeconds = Math.Max(1, config.FrameTimeoutSeconds),
                },
                WatchLog = new WatchLogOptions
                {
                    LookbackSeconds = Math.Max(1, config.WatchLogLookbackSeconds),
                    MaxEntries = Math.Max(1, config.WatchLogMaxEntries),
                },
                FeedEnabled = config.ContextFeedEnabled,
                FeedTtlMs = Math.Max(1_000, config.ContextFeedTtlMs),
                Filter_ = new WatchFilter(
                    config.EnabledLibraries ?? Array.Empty<string>(),
                    config.EnabledUsers ?? Array.Empty<string>(),
                    config.ItemTypes ?? Array.Empty<string>(),
                    config.EnabledDays ?? Array.Empty<string>(),
                    config.EnabledHours),
            };
        }

        private static ReactionRetention ToRetention(string? value) => value?.ToLowerInvariant() switch
        {
            "chat" => ReactionRetention.Chat,
            "full" => ReactionRetention.Full,
            _ => ReactionRetention.None,
        };

        private static string[] SplitLines(string? text)
            => string.IsNullOrWhiteSpace(text)
                ? Array.Empty<string>()
                : text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// "What it watches" predicate (STRUCTURE §5 / CONFIG-UI-SPEC §4.1).
    /// <b>Empty-set semantics (owner-ratified FIX-1011 bounce): empty EnabledLibraries or
    /// EnabledUsers = NONE</b> — react to nothing until the owner explicitly picks (a
    /// shared server must never react to a friend's playback by default). The schedule
    /// (EnabledDays/Hours) is evaluated against local wall time; an empty day set means
    /// no day is selected (explicit "nothing"), while the shipped default lists every day.
    /// </summary>
    public sealed class WatchFilter
    {
        private static readonly string[] AllDays = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };

        private readonly HashSet<string> _libraries;
        private readonly HashSet<string> _users;
        private readonly HashSet<string> _itemTypes;
        private readonly HashSet<string> _days;
        private readonly ScheduleHours _hours;

        public WatchFilter(IEnumerable<string> libraries, IEnumerable<string> users, IEnumerable<string> itemTypes, IEnumerable<string> days, ScheduleHours? hours)
        {
            _libraries = new HashSet<string>(libraries, StringComparer.Ordinal);
            _users = new HashSet<string>(users, StringComparer.Ordinal);
            _itemTypes = new HashSet<string>(itemTypes, StringComparer.OrdinalIgnoreCase);
            _days = new HashSet<string>(days.Select(d => d.ToLowerInvariant()), StringComparer.Ordinal);
            _hours = hours ?? new ScheduleHours();
        }

        /// <summary>Empty library set matches NOTHING (owner-ratified FIX-1011: react to
        /// nothing until a library is picked); when a set IS picked, membership is STRICT
        /// and ANY-OF: a session passes when ANY of the item's collection-folder ids is
        /// picked. A null/empty/unresolvable id set is REJECTED (fail-closed) — an item
        /// outside every picked library never reacts (playlist-reached items are safe:
        /// GetCollectionFolders resolves through the media's own parent chain — playlists
        /// never reparent).</summary>
        public bool LibraryMatches(IReadOnlyCollection<string>? libraryIds)
        {
            if (libraryIds is null)
            {
                return false;
            }

            foreach (string libraryId in libraryIds)
            {
                if (_libraries.Contains(libraryId))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Empty user set matches NO ONE (owner-ratified FIX-1011: on a shared
        /// server, never react to a friend's playback by default).</summary>
        public bool UserMatches(string? userId) => userId is not null && _users.Contains(userId);

        public bool ItemTypeMatches(string? itemType)
            => _itemTypes.Count == 0 || (itemType is not null && _itemTypes.Contains(itemType));

        /// <summary>Day/hour schedule; empty day set = nothing scheduled.</summary>
        public bool ScheduleMatches(DateTimeOffset now)
        {
            string day = now.DayOfWeek switch
            {
                DayOfWeek.Monday => "mon",
                DayOfWeek.Tuesday => "tue",
                DayOfWeek.Wednesday => "wed",
                DayOfWeek.Thursday => "thu",
                DayOfWeek.Friday => "fri",
                DayOfWeek.Saturday => "sat",
                DayOfWeek.Sunday => "sun",
                _ => string.Empty,
            };

            if (!_days.Contains(day))
            {
                return false;
            }

            string from = _hours.From;
            string to = _hours.To;
            if (!TryParseHM(from, out int fromH, out int fromM) || !TryParseHM(to, out int toH, out int toM))
            {
                return true; // malformed range reads as "always" rather than never
            }

            int nowMinutes = (now.Hour * 60) + now.Minute;
            int fromMinutes = (fromH * 60) + fromM;
            int toMinutes = (toH * 60) + toM;
            if (fromMinutes <= toMinutes)
            {
                return nowMinutes >= fromMinutes && nowMinutes <= toMinutes;
            }

            // Range crosses midnight (22:00–02:00).
            return nowMinutes >= fromMinutes || nowMinutes <= toMinutes;
        }

        private static bool TryParseHM(string? value, out int hours, out int minutes)
        {
            hours = 0;
            minutes = 0;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string[] parts = value.Split(':');
            if (parts.Length != 2
                || !int.TryParse(parts[0], out hours)
                || !int.TryParse(parts[1], out minutes)
                || hours is < 0 or > 23
                || minutes is < 0 or > 59)
            {
                return false;
            }

            return true;
        }

        /// <summary>Test seam: the shipped default schedule is every day, 00:00–23:59.</summary>
        public static string[] DefaultDays => AllDays;
    }

    /// <summary>
    /// Single global <see cref="ICadencePolicy"/> adapter (WAVE3-SPEC §2a: per-hour cap and
    /// next-due are device-level state — one instance per server). Cadence settings are
    /// config-driven, so the adapter swaps the underlying <see cref="CadencePolicy"/> when
    /// the cadence-relevant config changes (any Dashboard save): the fresh policy schedules
    /// a new interval on its first tick — an accepted, user-visible-on-save cadence reset.
    /// </summary>
    public sealed class ConfigCadencePolicy : ICadencePolicy
    {
        private readonly object _sync = new();
        private readonly Func<CodieSettings> _config;
        private CadencePolicy? _inner;
        private string? _fingerprint;

        public ConfigCadencePolicy(Func<CodieSettings> config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            // Config is read LAZILY (first Evaluate/RecordAttempt): registration must not
            // touch configuration — a bare test container has no plugin instance, and a
            // corrupt/unreadable config must not take the DI root down (§2f re-reads anyway).
        }

        public CadenceVerdict Evaluate(PlaybackSignal signal, DialogWindow? window, DateTimeOffset now)
        {
            ICadencePolicy inner = Current();
            return inner.Evaluate(signal, window, now);
        }

        public DateTimeOffset RecordAttempt(DateTimeOffset now, bool success)
        {
            ICadencePolicy inner = Current();
            return inner.RecordAttempt(now, success);
        }

        public void OnResume(DateTimeOffset now, TimeSpan position)
        {
            ICadencePolicy inner = Current();
            inner.OnResume(now, position);
        }

        private ICadencePolicy Current()
        {
            lock (_sync)
            {
                CodieSettings config = _config();
                string fingerprint = Fingerprint(config);
                if (_inner is null || !string.Equals(fingerprint, _fingerprint, StringComparison.Ordinal))
                {
                    _fingerprint = fingerprint;
                    _inner = new CadencePolicy(ToOptions(config));
                }

                return _inner;
            }
        }

        private static string Fingerprint(CodieSettings c)
            => string.Join('|', c.AmbientIntervalSeconds, c.AmbientJitterSeconds, c.MaxReactionsPerHour,
                c.SkipWhenDialogRecent, c.DialogQuietWindowSeconds);

        private static CadenceOptions ToOptions(CodieSettings c) => new()
        {
            Interval = TimeSpan.FromSeconds(Math.Max(1, c.AmbientIntervalSeconds)),
            Jitter = TimeSpan.FromSeconds(Math.Max(0, c.AmbientJitterSeconds)),
            MaxReactionsPerHour = Math.Max(1, c.MaxReactionsPerHour),
            SkipWhenDialogRecent = c.SkipWhenDialogRecent,
            DialogQuietWindow = TimeSpan.FromSeconds(Math.Max(0, c.DialogQuietWindowSeconds)),
        };
    }
}
