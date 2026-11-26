using System.Text.Json;
using Codie.Code27.Models;
using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Device;
using Jellyfin.Plugin.CodieCompanion.Reactions;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// STRUCTURE §3.4 tool handlers: text-JSON results, first-wins owner reads (Q5),
/// filter-at-read enforcement (F10), the position_jumped flag, and per-turn dedupe (Q17b).
/// </summary>
public class ToolHandlersTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private sealed class World
    {
        public World(Action<PluginConfiguration>? configure = null)
        {
            Config = new FakeConfigSource();
            configure?.Invoke(Config.Current);
            Registry = new WatchLogRegistry();
            Clock = new FixedClock { UtcNow = T0 };
            RecallCalls = new List<TimeSpan>();
            RecallLines = new List<DialogLine>
            {
                new() { Start = TimeSpan.FromSeconds(58), End = TimeSpan.FromSeconds(60), Text = "near line" },
            };
            Handlers = new ToolHandlers(
                Registry,
                Config,
                (at, _) =>
                {
                    RecallCalls.Add(at);
                    return Task.FromResult<IReadOnlyList<DialogLine>>(RecallLines);
                },
                Clock);
        }

        public FakeConfigSource Config { get; }

        public WatchLogRegistry Registry { get; }

        public FixedClock Clock { get; }

        public List<TimeSpan> RecallCalls { get; }

        public List<DialogLine> RecallLines { get; }

        public ToolHandlers Handlers { get; }

        public void BeginSession(string sessionId = "s1")
            => Registry.TryBeginSession(new WatchSessionInfo
            {
                SessionId = sessionId,
                UserId = "user-1",
                UserName = "Alex",
                Item = new MediaItemInfo { Id = "item-1", Title = "Test Movie", Year = 1982, Synopsis = "A test." },
            }, T0);
    }

    private static ToolInvocation Invoke(string name, object? args = null, string turnId = "turn-1")
        => new()
        {
            InvocationId = Guid.NewGuid().ToString("N"),
            IntegrationId = "integration-1",
            Name = name,
            Arguments = JsonSerializer.SerializeToElement(args ?? new { }),
            TurnId = turnId,
        };

    private static string DataText(ToolResult result)
    {
        Assert.NotNull(result.Data);
        return result.Data!.Value.GetRawText();
    }

    [Fact]
    public async Task NowWatching_AnswersFromTheOwnerSession()
    {
        var world = new World();
        world.BeginSession();

        ToolResult result = await world.Handlers.HandleAsync(Invoke("get_now_watching"), CancellationToken.None);

        Assert.Equal(ToolResultStatus.Succeeded, result.Status);
        using var doc = JsonDocument.Parse(DataText(result));
        Assert.True(doc.RootElement.GetProperty("watching").GetBoolean());
        Assert.Equal("Test Movie", doc.RootElement.GetProperty("title").GetString());
        Assert.Equal(1982, doc.RootElement.GetProperty("year").GetInt32());
        Assert.Equal("Alex", doc.RootElement.GetProperty("who").GetString());
    }

    [Fact]
    public async Task NowWatching_WithoutSession_SaysNotWatching()
    {
        var world = new World();

        ToolResult result = await world.Handlers.HandleAsync(Invoke("get_now_watching"), CancellationToken.None);

        Assert.Equal(ToolResultStatus.Succeeded, result.Status);
        using var doc = JsonDocument.Parse(DataText(result));
        Assert.False(doc.RootElement.GetProperty("watching").GetBoolean());
    }

    [Fact]
    public async Task RecallMoments_FiltersAtRead_AndFlagsJumps()
    {
        var world = new World(cfg => cfg.BlockedWords = "spoilerword");
        world.BeginSession();
        IWatchLog log = world.Registry.GetReactionOwnerLog(T0)!;

        // A jump: position moves 60 s while only 10 s of wall clock pass.
        log.RecordPosition(TimeSpan.Zero, T0);
        log.RecordPosition(TimeSpan.FromSeconds(60), T0.AddSeconds(10));

        log.RecordMoment(
            T0.AddSeconds(10),
            TimeSpan.FromSeconds(60),
            "codie said a spoilerword line",
            ReactionAngle.Moment,
            new[]
            {
                new DialogLine { Start = TimeSpan.FromSeconds(58), End = TimeSpan.FromSeconds(60), Text = "clean line" },
                new DialogLine { Start = TimeSpan.FromSeconds(60), End = TimeSpan.FromSeconds(62), Text = "a spoilerword appears" },
            });

        world.Clock.UtcNow = T0.AddSeconds(11);
        ToolResult result = await world.Handlers.HandleAsync(
            Invoke("recall_recent_moments", new { lookback_seconds = 300 }),
            CancellationToken.None);

        Assert.Equal(ToolResultStatus.Succeeded, result.Status);
        using var doc = JsonDocument.Parse(DataText(result));
        Assert.True(doc.RootElement.GetProperty("positionJumped").GetBoolean());

        // The jump also auto-generates a seek moment (F4) — assert on OUR reaction moment.
        JsonElement moment = doc.RootElement.GetProperty("moments").EnumerateArray()
            .Single(m => m.GetProperty("kind").GetString() == "reaction");
        Assert.False(
            moment.TryGetProperty("codieLine", out _),
            "a blocked Codie line is filtered out at read (F10) — omitted from the payload");
        JsonElement dialog = moment.GetProperty("dialog");
        Assert.Equal(1, dialog.GetArrayLength());
        Assert.Equal("clean line", dialog[0].GetString());
    }

    [Fact]
    public async Task RecallDialog_FiltersAtRead_AndDedupesIdenticalInvokes()
    {
        var world = new World(cfg => cfg.BlockedWords = "blocked");
        world.RecallLines.Add(new DialogLine { Start = TimeSpan.FromSeconds(63), End = TimeSpan.FromSeconds(64), Text = "a blocked phrase" });
        world.BeginSession();

        var invocation = Invoke("recall_dialog", new { at_seconds = 60 });
        ToolResult first = await world.Handlers.HandleAsync(invocation, CancellationToken.None);
        ToolResult second = await world.Handlers.HandleAsync(
            invocation with { InvocationId = Guid.NewGuid().ToString("N") },
            CancellationToken.None);

        Assert.Equal(ToolResultStatus.Succeeded, first.Status);
        Assert.Equal(ToolResultStatus.Succeeded, second.Status);
        Assert.Single(world.RecallCalls); // identical invokes inside one turn dedupe (Q17b)

        using var doc = JsonDocument.Parse(DataText(first));
        JsonElement line = Assert.Single(doc.RootElement.GetProperty("lines").EnumerateArray());
        Assert.Equal("near line", line.GetProperty("text").GetString());
    }

    [Fact]
    public async Task UnknownTool_FailsWithAStableCode()
    {
        var world = new World();

        ToolResult result = await world.Handlers.HandleAsync(Invoke("make_coffee"), CancellationToken.None);

        Assert.Equal(ToolResultStatus.Failed, result.Status);
        Assert.Equal("TOOL_UNKNOWN", result.Code);
    }

    [Fact]
    public void Catalog_CarriesOnlyTheEnabledTools_AndTheNoGuessingPhrasing()
    {
        ToolCatalog catalog = ToolHandlers.BuildCatalog(new[] { "get_now_watching", "recall_dialog" });

        Assert.Equal(2, catalog.Tools.Count);
        Assert.DoesNotContain(catalog.Tools, t => t.Name == "recall_recent_moments");
        Assert.All(catalog.Tools, t => Assert.Contains("without calling this tool", t.Description));
        Assert.All(catalog.Tools, t => Assert.Equal(ToolRisk.Read, t.Risk));
        catalog.Validate();
    }

    [Fact]
    public void Catalog_AllThreeShippedTools_PassThePortedDeviceValidator()
    {
        // The ported catalog.mjs / clt01 schema.go rules: name/version regexes, description
        // length, risk/timeout, object-root parameters + result_schema, and the recursive
        // schema-shape rules (properties + additionalProperties:false, array items, required
        // ⊆ properties). This is the local stand-in for the device's 400 INVALID_ARGUMENT.
        ToolCatalog catalog = ToolHandlers.BuildCatalog(
            new[] { "get_now_watching", "recall_recent_moments", "recall_dialog" });

        Assert.Equal(3, catalog.Tools.Count);
        catalog.Validate();
    }

    [Fact]
    public void Catalog_EncodeRegister_RoundTrips_WithClosedResultSchemas()
    {
        ToolCatalog catalog = ToolHandlers.BuildCatalog(
            new[] { "get_now_watching", "recall_recent_moments", "recall_dialog" });

        byte[] body = ToolCatalogJson.EncodeRegister(catalog, expectedRevision: 5);

        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        Assert.Equal("v1", root.GetProperty("protocol_version").GetString());
        Assert.Equal(5, root.GetProperty("expected_revision").GetInt32());
        JsonElement tools = root.GetProperty("tools");
        Assert.Equal(3, tools.GetArrayLength());

        var rebuilt = new List<ToolDefinition>();
        foreach (JsonElement element in tools.EnumerateArray())
        {
            JsonElement resultSchema = element.GetProperty("result_schema");
            Assert.Equal("object", resultSchema.GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.False, resultSchema.GetProperty("additionalProperties").ValueKind);
            rebuilt.Add(new ToolDefinition
            {
                Name = element.GetProperty("name").GetString()!,
                Version = element.GetProperty("version").GetString()!,
                Description = element.GetProperty("description").GetString()!,
                Parameters = element.GetProperty("parameters").Clone(),
                ResultSchema = resultSchema.Clone(),
                TimeoutMs = element.GetProperty("timeout_ms").GetInt32(),
            });
        }

        // Round-trip: the decoded definitions re-validate — no shape violations were encoded.
        new ToolCatalog { Name = catalog.Name, Tools = rebuilt }.Validate();

        // The three result schemas describe what the handlers actually return.
        JsonElement nowWatching = tools.EnumerateArray().First(t => t.GetProperty("name").GetString() == "get_now_watching");
        Assert.True(nowWatching.GetProperty("result_schema").GetProperty("properties").TryGetProperty("watching", out _));

        JsonElement moments = tools.EnumerateArray().First(t => t.GetProperty("name").GetString() == "recall_recent_moments");
        JsonElement momentItems = moments.GetProperty("result_schema").GetProperty("properties").GetProperty("moments").GetProperty("items");
        Assert.Equal(JsonValueKind.False, momentItems.GetProperty("additionalProperties").ValueKind);
        Assert.Equal("array", momentItems.GetProperty("properties").GetProperty("dialog").GetProperty("type").GetString());

        JsonElement dialog = tools.EnumerateArray().First(t => t.GetProperty("name").GetString() == "recall_dialog");
        Assert.Equal(
            "array",
            dialog.GetProperty("result_schema").GetProperty("properties").GetProperty("lines").GetProperty("type").GetString());
    }
}
