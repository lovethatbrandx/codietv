using System.Text.Json;
using Codie.Code27.Models;
using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Reactions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.CodieCompanion.Device
{
    /// <summary>
    /// The three recall tools (STRUCTURE §3.4): text JSON results only — handlers never
    /// call <c>chat/turns</c> (nested turns fail on current firmware:
    /// EXTERNAL_TOOL_RESULT_UNKNOWN). Reads resolve to the reaction-owning session's log
    /// (first-wins, Q5 — no interleaving) and every served line runs through
    /// <see cref="IFilterPipeline"/> (F10 filter-at-read is the enforcement point).
    /// Identical invokes inside one turn are deduplicated (Q17(b): the model repeats).
    /// </summary>
    public sealed class ToolHandlers
    {
        /// <summary>Recall-dialog supply: subtitle lines around a playback timestamp (the full parsed cache, beyond the log's look-back — F4).</summary>
        public delegate Task<IReadOnlyList<DialogLine>> RecallDialogFunc(TimeSpan at, CancellationToken cancellationToken);

        private static readonly TimeSpan DedupeWindow = TimeSpan.FromSeconds(60);

        private readonly WatchLogRegistry _registry;
        private readonly IConfigSource _config;
        private readonly RecallDialogFunc _recallDialog;
        private readonly IClock _clock;
        private readonly ILogger<ToolHandlers> _log;
        private readonly object _sync = new();
        private readonly Dictionary<string, (JsonElement? Data, DateTimeOffset At)> _seen = new(StringComparer.Ordinal);

        public ToolHandlers(
            WatchLogRegistry registry,
            IConfigSource config,
            RecallDialogFunc recallDialog,
            IClock? clock = null,
            ILogger<ToolHandlers>? log = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _recallDialog = recallDialog ?? throw new ArgumentNullException(nameof(recallDialog));
            _clock = clock ?? SystemClock.Instance;
            _log = log ?? NullLogger<ToolHandlers>.Instance;
        }

        /// <summary>Catalog for the current EnabledTools set (Q15: registered at setup/config-save, never mid-movie).</summary>
        public static ToolCatalog BuildCatalog(IEnumerable<string> enabledTools)
        {
            var tools = new List<ToolDefinition>();
            foreach (string name in enabledTools)
            {
                ToolDefinition? definition = name switch
                {
                    "get_now_watching" => NowWatchingDefinition,
                    "recall_recent_moments" => RecentMomentsDefinition,
                    "recall_dialog" => DialogDefinition,
                    _ => null,
                };
                if (definition is not null)
                {
                    tools.Add(definition);
                }
            }

            return new ToolCatalog
            {
                Name = "Codie Jellyfin Companion",
                Enabled = true,
                Tools = tools,
            };
        }

        public async Task<ToolResult> HandleAsync(ToolInvocation invocation, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(invocation);
            DateTimeOffset now = _clock.UtcNow;
            try
            {
                if (TryDedupe(invocation, now, out JsonElement? cachedData))
                {
                    return Success(invocation, cachedData);
                }

                JsonElement? data = invocation.Name switch
                {
                    "get_now_watching" => NowWatching(now),
                    "recall_recent_moments" => RecentMoments(invocation, now),
                    "recall_dialog" => await DialogAsync(invocation, cancellationToken).ConfigureAwait(false),
                    _ => null,
                };

                // The three handler arms never return null, so null data ⇔ unknown tool.
                if (data is null)
                {
                    return new ToolResult
                    {
                        InvocationId = invocation.InvocationId,
                        Status = ToolResultStatus.Failed,
                        Code = "TOOL_UNKNOWN",
                        Message = $"unknown tool '{invocation.Name}'",
                    };
                }

                Remember(invocation, now, data);
                return Success(invocation, data);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "tool {Name} failed", invocation.Name);
                return new ToolResult
                {
                    InvocationId = invocation.InvocationId,
                    Status = ToolResultStatus.Failed,
                    Code = "TOOL_HANDLER_ERROR",
                    Message = ex.Message,
                };
            }
        }

        /* ---------------- tools ---------------- */

        private JsonElement NowWatching(DateTimeOffset now)
        {
            IWatchLog? log = _registry.GetReactionOwnerLog(now);
            WatchSnapshot? snapshot = log?.GetSnapshot(now);
            if (snapshot is null)
            {
                return Serialize(new { watching = false });
            }

            MediaItemInfo item = snapshot.Item;
            return Serialize(new
            {
                watching = true,
                title = item.Title,
                series = item.SeriesTitle,
                season = item.Season,
                episode = item.Episode,
                year = item.Year,
                positionSeconds = snapshot.Position is TimeSpan p ? Math.Round(p.TotalSeconds, 1) : (double?)null,
                synopsis = item.Synopsis,
                who = snapshot.Who,
                itemId = item.Id,
            });
        }

        private JsonElement RecentMoments(ToolInvocation invocation, DateTimeOffset now)
        {
            double lookbackSeconds = ReadNumber(invocation, "lookback_seconds") ?? 120;
            lookbackSeconds = Math.Clamp(lookbackSeconds, 1, 86_400);
            var lookback = TimeSpan.FromSeconds(lookbackSeconds);

            IWatchLog? log = _registry.GetReactionOwnerLog(now);
            if (log is null)
            {
                return Serialize(new { lookbackSeconds, watching = false, positionJumped = false, moments = Array.Empty<object>(), dialog = Array.Empty<object>() });
            }

            var filter = new FilterPipeline(FilterFromConfig(_config.Current));

            var moments = new List<object>();
            foreach (WatchMoment moment in log.RecentMoments(lookback, now))
            {
                // Filter-at-read (F10): the Codie's own line and every dialog line the tool
                // serves are re-checked against the CURRENT blocked-words config.
                string? codieLine = moment.CodieLine;
                if (codieLine is not null && !LineAllowed(filter, codieLine))
                {
                    codieLine = null;
                }

                var dialog = new List<string>();
                foreach (DialogLine line in moment.Dialog)
                {
                    if (LineAllowed(filter, line.Text))
                    {
                        dialog.Add(line.Text);
                    }
                }

                moments.Add(new
                {
                    atSeconds = Math.Round(moment.Position.TotalSeconds, 1),
                    timestamp = moment.Timestamp,
                    kind = moment.Kind == WatchMomentKind.Seek ? "seek" : "reaction",
                    codieLine,
                    angle = moment.Angle?.ToString().ToLowerInvariant(),
                    dialog,
                });
            }

            var windows = new List<object>();
            foreach (WatchDialogEntry entry in log.RecentDialog(lookback, now))
            {
                var lines = new List<object>();
                foreach (DialogLine line in entry.Lines)
                {
                    if (LineAllowed(filter, line.Text))
                    {
                        lines.Add(new
                        {
                            startSeconds = Math.Round(line.Start.TotalSeconds, 1),
                            endSeconds = Math.Round(line.End.TotalSeconds, 1),
                            text = line.Text,
                        });
                    }
                }

                if (lines.Count > 0)
                {
                    windows.Add(new { atSeconds = Math.Round(entry.Position.TotalSeconds, 1), timestamp = entry.Timestamp, lines });
                }
            }

            bool jumped = log.RecentPositions(lookback, now).Any(p => p.PositionJumped);
            return Serialize(new { lookbackSeconds, positionJumped = jumped, moments, dialog = windows });
        }

        private async Task<JsonElement> DialogAsync(ToolInvocation invocation, CancellationToken cancellationToken)
        {
            double atSeconds = ReadNumber(invocation, "at_seconds") ?? 0;
            atSeconds = Math.Clamp(atSeconds, 0, 86_400 * 12);
            IReadOnlyList<DialogLine> lines = await _recallDialog(TimeSpan.FromSeconds(atSeconds), cancellationToken).ConfigureAwait(false);

            var filter = new FilterPipeline(FilterFromConfig(_config.Current));
            var served = new List<object>();
            foreach (DialogLine line in lines)
            {
                if (LineAllowed(filter, line.Text))
                {
                    served.Add(new
                    {
                        startSeconds = Math.Round(line.Start.TotalSeconds, 1),
                        endSeconds = Math.Round(line.End.TotalSeconds, 1),
                        text = line.Text,
                    });
                }
            }

            return Serialize(new { atSeconds, lines = served });
        }

        /* ---------------- helpers ---------------- */

        private static bool LineAllowed(FilterPipeline filter, string text)
        {
            var line = new DialogLine { Start = TimeSpan.Zero, End = TimeSpan.Zero, Text = text };
            return filter.Filter(new DialogWindow(new[] { line })).Allowed;
        }

        private static FilterOptions FilterFromConfig(PluginConfiguration cfg) => new()
        {
            BlockedWords = string.IsNullOrWhiteSpace(cfg.BlockedWords)
                ? Array.Empty<string>()
                : cfg.BlockedWords.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            MaxContextChars = Math.Max(1, cfg.MaxContextChars),
        };

        private static double? ReadNumber(ToolInvocation invocation, string field)
        {
            if (invocation.Arguments.ValueKind == JsonValueKind.Object
                && invocation.Arguments.TryGetProperty(field, out var value)
                && value.ValueKind == JsonValueKind.Number)
            {
                return value.GetDouble();
            }

            return null;
        }

        private static JsonElement Serialize(object payload)
            => JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            });

        private static ToolResult Success(ToolInvocation invocation, JsonElement? data) => new()
        {
            InvocationId = invocation.InvocationId,
            Status = ToolResultStatus.Succeeded,
            Data = data,
        };

        private bool TryDedupe(ToolInvocation invocation, DateTimeOffset now, out JsonElement? cachedData)
        {
            cachedData = null;
            string key = string.Join('|', invocation.TurnId, invocation.Name, invocation.Arguments.GetRawText());
            lock (_sync)
            {
                Prune(now);
                if (_seen.TryGetValue(key, out var entry) && now - entry.At < DedupeWindow)
                {
                    cachedData = entry.Data;
                    return true;
                }

                return false;
            }
        }

        private void Remember(ToolInvocation invocation, DateTimeOffset now, JsonElement? data)
        {
            string key = string.Join('|', invocation.TurnId, invocation.Name, invocation.Arguments.GetRawText());
            lock (_sync)
            {
                _seen[key] = (data, now);
            }
        }

        private void Prune(DateTimeOffset now)
        {
            List<string>? stale = null;
            foreach (KeyValuePair<string, (JsonElement? Data, DateTimeOffset At)> entry in _seen)
            {
                if (now - entry.Value.At >= DedupeWindow)
                {
                    (stale ??= new List<string>()).Add(entry.Key);
                }
            }

            if (stale is null)
            {
                return;
            }

            foreach (string key in stale)
            {
                _seen.Remove(key);
            }
        }

        /* ---------------- catalog definitions ---------------- */

        /// <summary>
        /// Result schema = what <see cref="NowWatching"/> actually returns: the
        /// not-watching branch sends only {watching:false} (superset schema, nothing
        /// required). Device rules (clt01 schema.go via catalog.mjs): an object schema
        /// declares properties AND additionalProperties:false; no type unions (nullable
        /// fields declare their non-null type — the schema is declarative for the model,
        /// instances are not strictly validated against it).
        /// </summary>
        private static readonly ToolDefinition NowWatchingDefinition = new()
        {
            Name = "get_now_watching",
            Version = "1.0.0",
            Description = "Returns what is playing right now: title, episode, year, position, short synopsis and who is watching. "
                + "Do NOT describe or guess what is playing without calling this tool — one call per question.",
            Parameters = Serialize(new
            {
                type = "object",
                properties = new { },
                additionalProperties = false,
            }),
            ResultSchema = Serialize(new
            {
                type = "object",
                properties = new
                {
                    watching = new { type = "boolean" },
                    title = new { type = "string" },
                    series = new { type = "string" },
                    season = new { type = "integer" },
                    episode = new { type = "integer" },
                    year = new { type = "integer" },
                    positionSeconds = new { type = "number" },
                    synopsis = new { type = "string" },
                    who = new { type = "string" },
                    itemId = new { type = "string" },
                },
                additionalProperties = false,
            }),
            Risk = ToolRisk.Read,
            Idempotent = true,
            TimeoutMs = 5_000,
        };

        private static readonly ToolDefinition RecentMomentsDefinition = new()
        {
            Name = "recall_recent_moments",
            Version = "1.0.0",
            Description = "Returns recent subtitle dialog and reaction moments with timestamps, plus a position_jumped flag. "
                + "Do NOT describe what just happened without calling this tool — one call per question.",
            Parameters = Serialize(new
            {
                type = "object",
                properties = new
                {
                    lookback_seconds = new { type = "number", description = "How many seconds of history to return (default 120)." },
                },
                additionalProperties = false,
            }),
            ResultSchema = Serialize(new
            {
                type = "object",
                properties = new
                {
                    lookbackSeconds = new { type = "number" },
                    watching = new { type = "boolean" }, // only the empty branch sends it — never required
                    positionJumped = new { type = "boolean" },
                    moments = new
                    {
                        type = "array",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                atSeconds = new { type = "number" },
                                timestamp = new { type = "string" },
                                kind = new { type = "string" },
                                codieLine = new { type = "string" },
                                angle = new { type = "string" },
                                dialog = new { type = "array", items = new { type = "string" } },
                            },
                            additionalProperties = false,
                        },
                    },
                    dialog = new
                    {
                        type = "array",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                atSeconds = new { type = "number" },
                                timestamp = new { type = "string" },
                                lines = new
                                {
                                    type = "array",
                                    items = new
                                    {
                                        type = "object",
                                        properties = new
                                        {
                                            startSeconds = new { type = "number" },
                                            endSeconds = new { type = "number" },
                                            text = new { type = "string" },
                                        },
                                        additionalProperties = false,
                                    },
                                },
                            },
                            additionalProperties = false,
                        },
                    },
                },
                additionalProperties = false,
            }),
            Risk = ToolRisk.Read,
            Idempotent = true,
            TimeoutMs = 5_000,
        };

        private static readonly ToolDefinition DialogDefinition = new()
        {
            Name = "recall_dialog",
            Version = "1.0.0",
            Description = "Returns the subtitle lines near a playback timestamp — use it for 'a minute ago' questions that reach "
                + "beyond recent history. Do NOT answer what was said without calling this tool — one call per question.",
            Parameters = Serialize(new
            {
                type = "object",
                properties = new
                {
                    at_seconds = new { type = "number", description = "Playback position (seconds) to look around." },
                },
                additionalProperties = false,
            }),
            ResultSchema = Serialize(new
            {
                type = "object",
                properties = new
                {
                    atSeconds = new { type = "number" },
                    lines = new
                    {
                        type = "array",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                startSeconds = new { type = "number" },
                                endSeconds = new { type = "number" },
                                text = new { type = "string" },
                            },
                            additionalProperties = false,
                        },
                    },
                },
                additionalProperties = false,
            }),
            Risk = ToolRisk.Read,
            Idempotent = true,
            TimeoutMs = 5_000,
        };
    }
}
