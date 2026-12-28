using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.CodieCompanion.Api;
using Codie.Companion.Core.Api;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using Codie.Companion.Core.Playback;
using Codie.Companion.Core.Reactions;
using Codie.Companion.Core.Status;
using Jellyfin.Data.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §0b + CONFIG-UI-SPEC §11 controller contract, mirroring the shipped UI's
/// expectations: pairing failures are 200 { errCode }, TestReaction rejections and Unpair
/// failures are non-2xx JSON { errKind } / { errCode }, Status is the full object and never
/// errCode, Discover never returns [], and EVERY non-2xx body is JSON — never MVC
/// problem-details (the UI's unguarded <c>await r.json()</c> would throw first).
/// </summary>
public class ControllerContractTests
{
    private sealed class ThrowingConfigSource : IConfigSource
    {
        public CodieSettings Current => throw new InvalidOperationException("canned config failure");

        public void Save(CodieSettings configuration) => throw new NotSupportedException();

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    private sealed class ControllerWorld : IDisposable
    {
        public ControllerWorld(Action<CodieSettings>? configure = null, bool paired = false, IConfigSource? configOverride = null)
        {
            Config = new FakeConfigSource
            {
                Current = new CodieSettings
                {
                    DeviceBaseUrl = paired ? "http://127.0.0.1:8081" : string.Empty,
                    LocalSecret = paired ? "secret" : string.Empty,
                    UserId = paired ? "user-1" : string.Empty,
                    LocalSessionId = paired ? "session-1" : string.Empty,
                    IntegrationId = paired ? "integration-1" : string.Empty,
                },
            };
            configure?.Invoke(Config.Current);
            ActiveConfig = configOverride ?? Config;

            Http = new CannedDeviceHandler();
            Factory = new DeviceClientFactory(Config, Http);
            Status = new RuntimeStatusPublisher();
            Signal = new SessionStateSignal();
            Pairing = new DevicePairingService(ActiveConfig, Factory, Status, NullLogger<DevicePairingService>.Instance);

            Frames = new FakeFrameExtractor();
            Subtitles = new FakeSubtitleProvider();
            Sink = new RecordingSink();
            Feed = new RecordingFeed();
            Gate = new FakeGate();
            Resolver = new FakeResolver();
            Lock = new TurnLock();
            Clock = new FixedClock();
            Coordinator = new WatchCoordinator(
                new WatchLogRegistry(),
                Signal,
                Status,
                ActiveConfig,
                Subtitles,
                Frames,
                Sink,
                Feed,
                Gate,
                new ConfigCadencePolicy(() => ActiveConfig.Current),
                Registrator.DiagnosticPrompt,
                Lock,
                Factory,
                Clock);

            Library = Substitute.For<ILibraryManager>();
            Library.GetVirtualFolders().Returns(new List<VirtualFolderInfo>
            {
                new() { ItemId = "lib-1", Name = "Movies" },
                new() { ItemId = "lib-2", Name = "TV Shows" },
            });

            UserManager = Substitute.For<IUserManager>();
            UserManager.Users.Returns(new[] { new User("alice", "auth-provider", "password-reset-provider") });

            Localization = Substitute.For<ILocalizationManager>();
            Localization.GetCultures().Returns(new[]
            {
                new CultureDto("en-US", "English", "en", new[] { "eng" }),
                new CultureDto("es-ES", "Español", "es", new[] { "spa" }),
                new CultureDto("ja-JP", "Japanese", "ja", new[] { "jpn" }),
            });

            // §3.4: the controller is a pure translator over the SHARED services — the
            // same CompanionActions/OptionsService a Plex route would construct.
            Actions = new CompanionActions(
                Pairing,
                Status,
                ActiveConfig,
                Coordinator,
                NullLogger<CompanionActions>.Instance);
            Options = new OptionsService(
                new JellyfinOptionsCatalog(Library, UserManager, Localization),
                ActiveConfig,
                NullLogger<OptionsService>.Instance);
            Controller = new CodieApiController(Actions, Options);
        }

        public FakeConfigSource Config { get; }

        public IConfigSource ActiveConfig { get; }

        public CompanionActions Actions { get; }

        public OptionsService Options { get; }

        public CannedDeviceHandler Http { get; }

        public DeviceClientFactory Factory { get; }

        public RuntimeStatusPublisher Status { get; }

        public SessionStateSignal Signal { get; }

        public DevicePairingService Pairing { get; }

        public FakeFrameExtractor Frames { get; }

        public FakeSubtitleProvider Subtitles { get; }

        public RecordingSink Sink { get; }

        public RecordingFeed Feed { get; }

        public FakeGate Gate { get; }

        public FakeResolver Resolver { get; }

        public TurnLock Lock { get; }

        public FixedClock Clock { get; }

        public WatchCoordinator Coordinator { get; }

        public ILibraryManager Library { get; }

        public IUserManager UserManager { get; }

        public ILocalizationManager Localization { get; }

        public CodieApiController Controller { get; }

        public void Dispose() => Factory.Dispose();
    }

    private static readonly JsonSerializerOptions NullIgnoring = new()
    {
        // Test-local null-omitting projection for shape assertions — NOT a claim about the
        // host serializer's null handling (unverified; the wire may emit "key": null).
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static string JsonOf(object? value) => JsonSerializer.Serialize(value, NullIgnoring);

    private static object BodyOf(IActionResult result) => result switch
    {
        OkObjectResult ok => ok.Value!,
        ObjectResult obj => obj.Value!,
        _ => throw new InvalidOperationException($"unexpected result type {result.GetType().Name}"),
    };

    /* ---------------- Status ---------------- */

    [Fact]
    public async Task Status_IsTheFullObject_InCamelCase_NeverErrCode()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http.Respond("GET", "/data/user/system", "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"username\":\"alice\",\"capabilities\":{\"retention\":true,\"tool_integrations\":true},\"ai_language\":\"en\"}}");

        IActionResult result = await world.Controller.GetStatus(CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        string json = JsonOf(ok.Value);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Production omits null fields (JsonDefaults DefaultIgnoreCondition=WhenWritingNull);
        // the shipped UI reads every nullable row null-safely (undefined is falsy there).
        foreach (string key in new[]
        {
            "paired", "gate", "reachable", "reconnect", "reconnectGaveUp", "executor", "deadPeer",
        })
        {
            Assert.True(root.TryGetProperty(key, out _), $"Status is missing §11 field '{key}'");
        }

        foreach (string key in new[] { "nowWatching", "lastReaction", "lastTest", "lastError", "clockSkewSeconds" })
        {
            Assert.False(
                root.TryGetProperty(key, out var value) && value.ValueKind is not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined),
                $"'{key}' must be null/absent before anything happened, never a fabricated value");
        }

        Assert.False(root.TryGetProperty("errCode", out _), "Status never carries errCode (§0b)");
        Assert.True(root.GetProperty("paired").GetBoolean());
        Assert.Equal("Codie", root.GetProperty("device").GetProperty("name").GetString());
        Assert.Equal("ok", root.GetProperty("gate").GetString());
    }

    [Fact]
    public async Task Status_WhenItThrows_ReturnsJsonError_NotProblemDetails()
    {
        using var world = new ControllerWorld(configOverride: new ThrowingConfigSource());

        IActionResult result = await world.Controller.GetStatus(CancellationToken.None);

        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, obj.StatusCode);
        Assert.IsNotType<ProblemDetails>(obj.Value);
        string json = JsonOf(obj.Value);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("error", out _));
        Assert.False(doc.RootElement.TryGetProperty("errCode", out _)); // Status vocabulary
    }

    /* ---------------- Discover ---------------- */

    [Fact]
    public void Discover_IsAlways500WithError_NeverAnEmptyList()
    {
        using var world = new ControllerWorld();

        IActionResult result = world.Controller.Discover();

        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, obj.StatusCode);
        string json = JsonOf(obj.Value);
        Assert.StartsWith("{", json); // never [] — "No Codie found nearby" would be a lie (§0b)
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("error", out _));
    }

    /* ---------------- Pairing ---------------- */

    [Fact]
    public async Task PairBegin_WithoutAnAddress_Is200WithErrCodeUnreachable()
    {
        using var world = new ControllerWorld();

        IActionResult result = await world.Controller.PairBegin(new PairBeginRequest(), CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<PairResponse>(ok.Value);
        Assert.False(body.Ok);
        Assert.Equal("unreachable", body.ErrCode);
        Assert.DoesNotContain("errKind", JsonOf(body)); // two vocabularies, never merged
    }

    [Fact]
    public async Task PairBegin_WhenTheConfigReadThrows_IsJsonErrCodeNotProblemDetails()
    {
        using var world = new ControllerWorld(configOverride: new ThrowingConfigSource());

        IActionResult result = await world.Controller.PairBegin(new PairBeginRequest { BaseUrl = "http://x" }, CancellationToken.None);

        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, obj.StatusCode);
        Assert.IsNotType<ProblemDetails>(obj.Value);
        var body = Assert.IsType<ActionErrorResponse>(obj.Value);
        Assert.Equal("other", body.ErrCode);
    }

    [Fact]
    public async Task PairConfirm_WithAShortCode_Is200WithErrCodeWrongCode()
    {
        using var world = new ControllerWorld(paired: false);

        IActionResult result = await world.Controller.PairConfirm(new PairConfirmRequest { Code = "12" }, CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<PairResponse>(ok.Value);
        Assert.Equal("wrong-code", body.ErrCode);
    }

    [Fact]
    public async Task PairConfirm_WithoutAPendingChallenge_Is200WithErrCodeExpired()
    {
        using var world = new ControllerWorld();

        IActionResult result = await world.Controller.PairConfirm(new PairConfirmRequest { Code = "123456" }, CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<PairResponse>(ok.Value);
        Assert.Equal("code-expired", body.ErrCode);
    }

    [Fact]
    public async Task PairCancel_Is200Ok()
    {
        using var world = new ControllerWorld();

        IActionResult result = await world.Controller.PairCancel(CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Assert.True(Assert.IsType<OkResponse>(ok.Value).Ok);
    }

    /* ---------------- Unpair (F20) ---------------- */

    [Fact]
    public async Task Unpair_WhenNeverPaired_Is200Ok()
    {
        using var world = new ControllerWorld();

        IActionResult result = await world.Controller.Unpair(CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Assert.True(Assert.IsType<OkResponse>(ok.Value).Ok);
    }

    [Fact]
    public async Task Unpair_Success_DeletesTheCatalogAndManagedCards_ThenClearsCredentials()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("GET", "/data/user/character/list", "{\"success\":true,\"data\":[{\"slot_number\":1,\"cloud_id\":\"char-1\"}]}")
            .Respond("GET", "/memory/cards", "{\"success\":true,\"data\":{\"cards\":[{\"id\":\"codie-jf-watch\",\"category\":\"codie-jf\",\"characterId\":\"char-1\"},{\"id\":\"user-card\",\"characterId\":\"char-1\"}],\"total\":2,\"page\":1,\"total_pages\":1}}");

        IActionResult result = await world.Controller.Unpair(CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Assert.True(Assert.IsType<OkResponse>(ok.Value).Ok);

        Assert.True(world.Http.Saw("DELETE", "/tool-integrations/integration-1"), "F20: the catalog must be deleted");
        Assert.True(world.Http.Saw("DELETE", "/cards/codie-jf-watch"), "F20: managed memory cards must be deleted");
        Assert.False(world.Http.Saw("DELETE", "/cards/user-card"), "cards we do not own are never touched");

        Assert.False(world.Config.Current.IsPaired, "credentials are cleared only AFTER cleanup succeeded");
        Assert.Equal(1, world.Config.SaveCount);
    }

    [Fact]
    public async Task Unpair_WhenDeviceCleanupFails_IsNon2xx_AndKeepsThePairing()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http.Fail("DELETE", "/tool-integrations/");

        IActionResult result = await world.Controller.Unpair(CancellationToken.None);

        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.True(obj.StatusCode is >= 400, "a 200 here would report unpaired while the F20 catalog survives");
        var body = Assert.IsType<ActionErrorResponse>(obj.Value);
        Assert.Equal("unreachable", body.ErrCode);
        Assert.True(world.Config.Current.IsPaired, "pairing kept when cleanup failed");
        Assert.Equal(0, world.Config.SaveCount);
    }

    [Fact]
    public async Task Unpair_WhenCharacterResolutionFailsOnTheWire_IsNon2xx_AndKeepsThePairing()
    {
        // A transport failure during character resolution used to be swallowed as
        // "unresolvable character" → cleanup skipped → credentials cleared → 200 while
        // codie-jf-watch survived on the device. Unreachable is NOT "no character".
        using var world = new ControllerWorld(paired: true);
        world.Http.Fail("GET", "/data/user/slot");

        IActionResult result = await world.Controller.Unpair(CancellationToken.None);

        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.True(obj.StatusCode is >= 400, "a 200 here would report unpaired while the F20 cards survive");
        var body = Assert.IsType<ActionErrorResponse>(obj.Value);
        Assert.Equal("unreachable", body.ErrCode);
        Assert.True(world.Config.Current.IsPaired, "pairing kept when the device is unreachable");
        Assert.Equal(0, world.Config.SaveCount);
        Assert.False(world.Http.Saw("DELETE", "/cards/"), "no card delete can run without a resolved characterId");
    }

    /* ---------------- TestReaction (§0b) ---------------- */

    [Fact]
    public async Task TestReaction_WhenNotPaired_IsNon2xx_WithErrKindOnly()
    {
        using var world = new ControllerWorld();

        IActionResult result = await world.Controller.TestReaction(CancellationToken.None);

        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.True(obj.StatusCode is >= 400);
        var body = Assert.IsType<TestRejectionResponse>(obj.Value);
        Assert.Equal("other", body.ErrKind);
        string json = JsonOf(body);
        Assert.Contains("errKind", json);
        Assert.DoesNotContain("errCode", json); // two vocabularies, never merged
    }

    [Fact]
    public async Task TestReaction_WhenUnreachable_Is502WithErrKindNetwork()
    {
        using var world = new ControllerWorld(paired: true); // Reachable starts false

        IActionResult result = await world.Controller.TestReaction(CancellationToken.None);

        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(502, obj.StatusCode);
        var body = Assert.IsType<TestRejectionResponse>(obj.Value);
        Assert.Equal("network", body.ErrKind);
    }

    [Fact]
    public async Task TestReaction_WhenAccepted_Is200Ok_AndReportsPending()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("POST", "/data/user/chat/turns", "{\"success\":true,\"data\":{\"turn_id\":\"t-9\",\"state\":\"queued\"}}")
            .Respond("GET", "/data/user/chat/turns/t-9", "{\"success\":true,\"data\":{\"turn_id\":\"t-9\",\"state\":\"completed\",\"assistant_text\":\"hi there\"}}");
        world.Status.ReportReachability(true);
        world.Status.ReportPairing(true, null, "ok", null);

        IActionResult result = await world.Controller.TestReaction(CancellationToken.None);

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Assert.True(Assert.IsType<TestAcceptedResponse>(ok.Value).Ok);
        Assert.Equal("pending", world.Status.Snapshot().LastTest?.State);

        await CoordinatorWorld.EventuallyAsync(() => world.Status.Snapshot().LastTest?.State == "success");
        Assert.Equal("hi there", world.Status.Snapshot().LastTest?.Text);
    }

    /* ---------------- Options (§2g) ---------------- */

    [Fact]
    public void Options_ReturnsLibraryUserLanguageLists_AndIntegrationId()
    {
        using var world = new ControllerWorld(paired: true);

        IActionResult result = world.Controller.GetOptions();

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<OptionsResponse>(ok.Value);

        Assert.Equal(new[] { "lib-1", "lib-2" }, body.Libraries.Select(l => l.Id).ToArray());
        Assert.Equal(new[] { "Movies", "TV Shows" }, body.Libraries.Select(l => l.Name).ToArray());
        Assert.Equal("alice", Assert.Single(body.Users).Name);

        // TWO-letter ISO codes: LanguageCap switches on "ja"/"zh" and the subtitle
        // preference matches MediaStream.Language exactly — three-letter codes silently
        // fell back to English on every reaction.
        Assert.Equal(new[] { "en", "es", "ja" }, body.Languages.Select(l => l.Code).ToArray());
        Assert.Equal("integration-1", body.IntegrationId);
    }

    [Fact]
    public void Options_WithoutAPairingYet_ReturnsAnEmptyIntegrationId_WithoutWritingConfig()
    {
        using var world = new ControllerWorld(); // not paired: IntegrationId never generated at GET

        IActionResult result = world.Controller.GetOptions();

        var body = Assert.IsType<OptionsResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(string.Empty, body.IntegrationId);
        Assert.Equal(0, world.Config.SaveCount); // a read never writes config
    }

    /* ---------------- Options fail-loud (FIX-1011 R2) ---------------- */

    [Fact]
    public void Options_WhenTheUsersLeafFails_Is500WithErrCode_NeverAnEmptyList()
    {
        using var world = new ControllerWorld(paired: true);
        world.UserManager.Users.Returns(_ => throw new MissingMethodException("IUserManager.get_Users()"));

        IActionResult result = world.Controller.GetOptions();

        AssertOptionsUnavailable(result);
    }

    [Fact]
    public void Options_WhenTheLibrariesLeafFails_Is500WithErrCode_NeverAnEmptyList()
    {
        using var world = new ControllerWorld(paired: true);
        world.Library.GetVirtualFolders().Returns(_ => throw new MissingMethodException("ILibraryManager.GetVirtualFolders()"));

        IActionResult result = world.Controller.GetOptions();

        AssertOptionsUnavailable(result);
    }

    [Fact]
    public void Options_WhenTheLanguagesLeafFails_Is500WithErrCode_NeverAnEmptyList()
    {
        using var world = new ControllerWorld(paired: true);
        world.Localization.GetCultures().Returns(_ => throw new MissingMethodException("ILocalizationManager.GetCultures()"));

        IActionResult result = world.Controller.GetOptions();

        AssertOptionsUnavailable(result);
    }

    /// <summary>FIX-1011 fail-loud contract: any options leaf failure is
    /// 500 { errCode:"options-unavailable" } — never a 200 with partial/empty lists (which
    /// would silently re-anchor the UI's EnabledLibraries/EnabledUsers to blanks) and never
    /// a legacy error string VALUE / integrationId in the body (§0b vocabulary). The
    /// key-presence asserts below are scoped to the local WhenWritingNull projection; the
    /// serializer-independent contract is Assert.Null(body.Error) and the body type.</summary>
    private static void AssertOptionsUnavailable(IActionResult result)
    {
        Assert.IsNotType<OkObjectResult>(result);
        ObjectResult obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, obj.StatusCode);
        Assert.IsNotType<ProblemDetails>(obj.Value);
        var body = Assert.IsType<ActionErrorResponse>(obj.Value);
        Assert.Equal("options-unavailable", body.ErrCode);
        Assert.Null(body.Error);
        string json = JsonOf(body);
        Assert.Contains("errCode", json);
        Assert.DoesNotContain("error", json);
        Assert.DoesNotContain("integrationId", json);
    }

    /* ---------------- service level (PLEX-ARCHITECTURE §3.4) ----------------
     * The SAME assertions against CompanionActions directly — no controller in the
     * path — so the Plex routes inherit every pin for free. */

    [Fact]
    public void Service_Discover_IsAlways500Json_NeverAnEmptyList()
    {
        using var world = new ControllerWorld();

        ApiResult result = world.Actions.Discover();

        Assert.Equal(500, result.StatusCode);
        string json = JsonOf(result.Body);
        Assert.StartsWith("{", json); // never []
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Service_Status_Is200FullObject_NeverErrCode()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http.Respond("GET", "/data/user/system", "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"username\":\"alice\",\"capabilities\":{\"retention\":true,\"tool_integrations\":true},\"ai_language\":\"en\"}}");

        ApiResult result = await world.Actions.StatusAsync(CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        var body = Assert.IsType<StatusResponse>(result.Body);
        Assert.True(body.Paired);
        Assert.Equal("ok", body.Gate);
        Assert.DoesNotContain("errCode", JsonOf(result.Body));
    }

    [Fact]
    public async Task Service_Status_WhenItThrows_Is500JsonError()
    {
        using var world = new ControllerWorld(configOverride: new ThrowingConfigSource());

        ApiResult result = await world.Actions.StatusAsync(CancellationToken.None);

        Assert.Equal(500, result.StatusCode);
        var body = Assert.IsType<ActionErrorResponse>(result.Body);
        Assert.Equal("status unavailable", body.Error);
        Assert.Null(body.ErrCode);
    }

    [Fact]
    public async Task Service_Status_ACancelledRequest_Is499Json()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http.Respond("GET", "/data/user/system", "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"username\":\"alice\",\"capabilities\":{},\"ai_language\":\"en\"}}");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        ApiResult result = await world.Actions.StatusAsync(cancelled.Token);

        Assert.Equal(499, result.StatusCode);
        var body = Assert.IsType<ActionErrorResponse>(result.Body);
        Assert.Equal("request aborted", body.Error);
    }

    [Fact]
    public async Task Service_PairBegin_WithoutAnAddress_Is200WithErrCode()
    {
        using var world = new ControllerWorld();

        ApiResult result = await world.Actions.PairBeginAsync(null, CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        var body = Assert.IsType<PairResponse>(result.Body);
        Assert.False(body.Ok);
        Assert.Equal("unreachable", body.ErrCode);
        Assert.DoesNotContain("errKind", JsonOf(result.Body)); // two vocabularies, never merged
    }

    [Fact]
    public async Task Service_PairBegin_WhenTheConfigReadThrows_Is500JsonErrCode()
    {
        using var world = new ControllerWorld(configOverride: new ThrowingConfigSource());

        ApiResult result = await world.Actions.PairBeginAsync("http://x", CancellationToken.None);

        Assert.Equal(500, result.StatusCode);
        var body = Assert.IsType<ActionErrorResponse>(result.Body);
        Assert.Equal("other", body.ErrCode);
    }

    [Fact]
    public async Task Service_PairBegin_ACancelledRequest_Is499Json()
    {
        using var world = new ControllerWorld(paired: true);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        ApiResult result = await world.Actions.PairBeginAsync("http://codie.local:8081", cancelled.Token);

        Assert.Equal(499, result.StatusCode);
        var body = Assert.IsType<ActionErrorResponse>(result.Body);
        Assert.Equal("other", body.ErrCode);
    }

    [Fact]
    public async Task Service_Unpair_CleanupFailure_Is502WithErrCode()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http.Fail("DELETE", "/tool-integrations/");

        ApiResult result = await world.Actions.UnpairAsync(CancellationToken.None);

        Assert.Equal(502, result.StatusCode);
        var body = Assert.IsType<ActionErrorResponse>(result.Body);
        Assert.Equal("unreachable", body.ErrCode);
        Assert.True(world.Config.Current.IsPaired, "pairing kept when cleanup failed");
    }

    [Fact]
    public async Task Service_TestReaction_WhenNotPaired_Is400WithErrKindOnly()
    {
        using var world = new ControllerWorld();

        ApiResult result = await world.Actions.TestReactionAsync(CancellationToken.None);

        Assert.Equal(400, result.StatusCode); // ErrKindStatus default (§0b map)
        var body = Assert.IsType<TestRejectionResponse>(result.Body);
        Assert.Equal("other", body.ErrKind);
        string json = JsonOf(body);
        Assert.Contains("errKind", json);
        Assert.DoesNotContain("errCode", json);
    }

    [Fact]
    public async Task Service_TestReaction_WhenUnreachable_Is502WithErrKindNetwork()
    {
        using var world = new ControllerWorld(paired: true); // Reachable starts false

        ApiResult result = await world.Actions.TestReactionAsync(CancellationToken.None);

        Assert.Equal(502, result.StatusCode); // network → 502 (§0b map)
        var body = Assert.IsType<TestRejectionResponse>(result.Body);
        Assert.Equal("network", body.ErrKind);
    }

    [Fact]
    public async Task Service_TestReaction_WhenTheDeviceIsBusy_Is409WithErrKindDeviceBusy()
    {
        using var world = new ControllerWorld(paired: true, configure: cfg =>
        {
            cfg.AmbientIntervalSeconds = 600; // keep ambient out of the way
        });
        world.Http
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("POST", "/data/user/chat/turns", "{\"success\":true,\"data\":{\"turn_id\":\"t-9\",\"state\":\"queued\"}}")
            .Respond("GET", "/data/user/chat/turns/t-9", "{\"success\":true,\"data\":{\"turn_id\":\"t-9\",\"state\":\"completed\",\"assistant_text\":\"hi\"}}");
        world.Status.ReportReachability(true);
        world.Status.ReportPairing(true, null, "ok", null);
        world.Gate.Verdict = Codie.Companion.Reactions.DeviceGateVerdict.Busy; // engine pre-check (§3.3)

        // A tracked playback session (empty Enabled* = NONE, so pre-select first).
        world.Config.Current.EnabledUsers = new[] { "user-1" };
        world.Config.Current.EnabledLibraries = new[] { "lib-1" };
        world.Coordinator.OnPlaybackStart(
            new Codie.Companion.Reactions.MediaItemInfo { Id = "m1", Title = "Test Movie", Year = 1982 },
            "Movies",
            new[] { "lib-1" },
            "s1",
            "user-1",
            "Alex",
            new Codie.Companion.Capture.MediaSourceRef { Path = "/media/Test Movie.mkv", Container = "mkv" },
            TimeSpan.FromMinutes(10));

        ApiResult result = await world.Actions.TestReactionAsync(CancellationToken.None);

        Assert.Equal(409, result.StatusCode); // device-busy → 409 (§0b map)
        var body = Assert.IsType<TestRejectionResponse>(result.Body);
        Assert.Equal("device-busy", body.ErrKind);
    }

    [Fact]
    public async Task Service_TestReaction_WhenAccepted_Is200Ok()
    {
        using var world = new ControllerWorld(paired: true);
        world.Http
            .Respond("GET", "/data/user/slot", "{\"success\":true,\"data\":{\"slot_number\":1}}")
            .Respond("POST", "/data/user/chat/turns", "{\"success\":true,\"data\":{\"turn_id\":\"t-9\",\"state\":\"queued\"}}")
            .Respond("GET", "/data/user/chat/turns/t-9", "{\"success\":true,\"data\":{\"turn_id\":\"t-9\",\"state\":\"completed\",\"assistant_text\":\"hi there\"}}");
        world.Status.ReportReachability(true);
        world.Status.ReportPairing(true, null, "ok", null);

        ApiResult result = await world.Actions.TestReactionAsync(CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        Assert.True(Assert.IsType<TestAcceptedResponse>(result.Body).Ok);
        await CoordinatorWorld.EventuallyAsync(() => world.Status.Snapshot().LastTest?.State == "success");
    }
}
