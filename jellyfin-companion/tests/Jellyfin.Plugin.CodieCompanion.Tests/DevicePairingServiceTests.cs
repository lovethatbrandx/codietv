using System.Net;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Device;
using Jellyfin.Plugin.CodieCompanion.Status;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.3 / F14 / F18: a non-transport API error (5xx) must never un-prove the
/// firmware floor — the last proven Gate/Firmware survives exactly like ApplyUnreachable's
/// rule (no oscillating gate row) — and a floor failure logs the device's RAW capability
/// map (WAVE3-SPIKE's runbook one-line fix).
/// </summary>
public class DevicePairingServiceTests
{
    private const string GatedSystem =
        "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"username\":\"alice\",\"capabilities\":{\"retention\":true,\"chat\":true}}}";

    private const string HealthySystem =
        "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"username\":\"alice\",\"capabilities\":{\"retention\":true,\"tool_integrations\":true}}}";

    private const string Bootstrap = "{\"success\":true,\"data\":{\"user_id\":\"u1\"}}";

    /// <summary>What real firmware 1.6.0 sends: feature-policy flags, never our keys.</summary>
    private const string RealDeviceSystem =
        "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"username\":\"alice\",\"capabilities\":"
        + "{\"admin.system_settings\":false,\"lab.system\":false,\"voice.clone_record_debug\":false}}}";

    private const string KeyFalseSystem =
        "{\"success\":true,\"data\":{\"user_id\":\"u1\",\"capabilities\":{\"retention\":false,\"tool_integrations\":true}}}";

    private const string Challenge = "{\"success\":true,\"data\":{\"challenge_id\":\"ch-1\",\"expires_at_ms\":1}}";

    private const string ConfirmOk =
        "{\"success\":true,\"data\":{\"local_secret\":\"sec\",\"local_session_id\":\"sid\",\"local_session_expires_at_ms\":9,\"auth_scope\":\"permanent\"}}";

    private static readonly FirmwareStatusInfo ProvenFirmware =
        new("missing tool_integrations", "retention, tool_integrations");

    private static HttpResponseMessage ServiceUnavailable()
        => CannedDeviceHandler.Json(HttpStatusCode.ServiceUnavailable, "{\"code\":\"SERVICE_NOT_READY\"}");

    private sealed class Fixture : IDisposable
    {
        public Fixture(Func<int, HttpResponseMessage>? system = null, ILogger<DevicePairingService>? log = null)
        {
            Config = new FakeConfigSource
            {
                Current = new PluginConfiguration
                {
                    DeviceBaseUrl = "http://127.0.0.1:8081",
                    LocalSecret = "secret",
                    UserId = "user-1",
                },
            };
            Http = new CannedDeviceHandler();
            if (system is not null)
            {
                int calls = 0;
                Http.Respond("GET", "/data/user/system", _ => system(++calls));
            }

            Status = new RuntimeStatusPublisher();
            Factory = new DeviceClientFactory(Config, Http);
            Service = new DevicePairingService(Config, Factory, Status, log ?? NullLogger<DevicePairingService>.Instance);
        }

        public FakeConfigSource Config { get; }

        public CannedDeviceHandler Http { get; }

        public RuntimeStatusPublisher Status { get; }

        public DeviceClientFactory Factory { get; }

        public DevicePairingService Service { get; }

        public void Dispose() => Factory.Dispose();
    }

    private sealed class RecordingLogger : ILogger<DevicePairingService>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    [Fact]
    public async Task GatedDevice_A5xxOnTheNextPoll_KeepsTheProvenGateAndFirmware()
    {
        using Fixture fixture = new(system: call => call == 1
            ? CannedDeviceHandler.Json(HttpStatusCode.OK, GatedSystem)
            : ServiceUnavailable());

        await fixture.Service.RefreshStatusAsync(CancellationToken.None);
        StatusSnapshot gated = fixture.Status.Snapshot();
        Assert.Equal("firmware-too-old", gated.Gate);
        Assert.NotNull(gated.Firmware);

        await fixture.Service.RefreshStatusAsync(CancellationToken.None); // one 5xx on a Status poll

        StatusSnapshot after = fixture.Status.Snapshot();
        Assert.Equal("firmware-too-old", after.Gate); // never oscillates back to "ok"
        Assert.Equal(gated.Firmware, after.Firmware);
        Assert.True(after.Reachable); // the device DID answer — only the payload failed
    }

    [Fact]
    public async Task Confirm_WhenTheFloorCheckFailsWithA5xx_KeepsTheProvenGate()
    {
        using Fixture fixture = new(system: _ => ServiceUnavailable());
        fixture.Http
            .Respond("GET", "/auth/bootstrap", Bootstrap)
            .Respond("POST", "/pair/request", Challenge)
            .Respond("POST", "/pair/confirm", ConfirmOk);

        // The device was last proven F18-gated before this re-pair.
        fixture.Status.ReportPairing(true, null, "firmware-too-old", ProvenFirmware);

        PairResult begun = await fixture.Service.BeginAsync("http://127.0.0.1:8081", CancellationToken.None);
        Assert.True(begun.Ok);

        PairResult confirmed = await fixture.Service.ConfirmAsync("123456", "permanent", CancellationToken.None);

        Assert.True(confirmed.Ok); // credentials were minted; only the floor check failed
        StatusSnapshot after = fixture.Status.Snapshot();
        Assert.Equal("firmware-too-old", after.Gate); // a failed floor check never stamps "ok"
        Assert.Equal(ProvenFirmware, after.Firmware);
    }

    [Fact]
    public async Task FloorFailure_LogsTheDevicesRawCapabilityMap()
    {
        var log = new RecordingLogger();
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, GatedSystem), log: log);

        await fixture.Service.RefreshStatusAsync(CancellationToken.None);

        Assert.Equal("firmware-too-old", fixture.Status.Snapshot().Gate);

        // The runbook's one-line fix needs the device's OWN key names, not just the keys
        // we asked for — "chat" is a key RequiredCapabilities never mentions.
        string message = Assert.Single(log.Messages);
        Assert.Contains("retention=True", message);
        Assert.Contains("chat=True", message);
    }

    [Fact]
    public async Task FloorMet_LogsNothing()
    {
        var log = new RecordingLogger();
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, HealthySystem), log: log);

        await fixture.Service.RefreshStatusAsync(CancellationToken.None);

        Assert.Equal("ok", fixture.Status.Snapshot().Gate);
        Assert.Empty(log.Messages); // the raw map is logged only where the operator needs it
    }

    [Fact]
    public async Task RouteProbe_UnauthorizedOnARealDeviceCapabilityMap_FloorMet()
    {
        // The capability map decides nothing (feature-policy flags, no required keys) —
        // the route probe's 401 (auth wall in front of a1.6.0 route) is the verdict.
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, RealDeviceSystem));
        fixture.Http.Respond("GET", "/data/user/tool-integrations", string.Empty, HttpStatusCode.Unauthorized);

        await fixture.Service.RefreshStatusAsync(CancellationToken.None);

        StatusSnapshot after = fixture.Status.Snapshot();
        Assert.Equal("ok", after.Gate);
        Assert.Equal(
            new FirmwareStatusInfo("retention, tool_integrations", "retention, tool_integrations"),
            after.Firmware);
    }

    [Fact]
    public async Task RouteProbe_Router404WithEmptyBody_IsPre160_FirmwareTooOld_AndRawMapLogged()
    {
        var log = new RecordingLogger();
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, RealDeviceSystem), log: log);
        fixture.Http.Respond("GET", "/data/user/tool-integrations", string.Empty, HttpStatusCode.NotFound);

        await fixture.Service.RefreshStatusAsync(CancellationToken.None);

        StatusSnapshot after = fixture.Status.Snapshot();
        Assert.Equal("firmware-too-old", after.Gate);
        Assert.Equal(
            new FirmwareStatusInfo("missing retention, tool_integrations", "retention, tool_integrations"),
            after.Firmware);

        // REVIEW-WAVE3 #10: the runbook's one-line fix needs the device's OWN key names —
        // the raw map is logged on UNMET regardless of which signal decided.
        string message = Assert.Single(log.Messages);
        Assert.Contains("lab.system=False", message);
    }

    [Fact]
    public async Task ExplicitCapabilityKeyFalse_WinsOverARouteThatExists()
    {
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, KeyFalseSystem));
        fixture.Http.Respond("GET", "/data/user/tool-integrations", string.Empty, HttpStatusCode.Unauthorized);

        await fixture.Service.RefreshStatusAsync(CancellationToken.None);

        StatusSnapshot after = fixture.Status.Snapshot();
        Assert.Equal("firmware-too-old", after.Gate);
        Assert.Equal(new FirmwareStatusInfo("missing retention", "retention, tool_integrations"), after.Firmware);
    }

    [Fact]
    public async Task RouteProbeNetworkError_OnARealDeviceCapabilityMap_PreservesTheLastProvenGate()
    {
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, RealDeviceSystem));
        fixture.Http.Fail("GET", "/data/user/tool-integrations");
        fixture.Status.ReportPairing(true, null, "firmware-too-old", ProvenFirmware);

        await fixture.Service.RefreshStatusAsync(CancellationToken.None);

        StatusSnapshot after = fixture.Status.Snapshot();
        Assert.Equal("firmware-too-old", after.Gate); // inconclusive never stamps "ok" over a proven gate
        Assert.Equal(ProvenFirmware, after.Firmware);
        Assert.True(after.Reachable); // the system read succeeded — only the probe failed
    }

    [Fact]
    public async Task Confirm_WhenTheRouteProbeIsInconclusive_KeepsTheProvenGateAndReportsSuccess()
    {
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, RealDeviceSystem));
        fixture.Http
            .Respond("GET", "/auth/bootstrap", Bootstrap)
            .Respond("POST", "/pair/request", Challenge)
            .Respond("POST", "/pair/confirm", ConfirmOk);
        fixture.Http.Fail("GET", "/data/user/tool-integrations");
        fixture.Status.ReportPairing(true, null, "firmware-too-old", ProvenFirmware);

        PairResult begun = await fixture.Service.BeginAsync("http://127.0.0.1:8081", CancellationToken.None);
        Assert.True(begun.Ok);

        PairResult confirmed = await fixture.Service.ConfirmAsync("123456", "permanent", CancellationToken.None);

        Assert.True(confirmed.Ok); // credentials minted; the inconclusive floor re-runs next refresh
        StatusSnapshot after = fixture.Status.Snapshot();
        Assert.Equal("firmware-too-old", after.Gate);
        Assert.Equal(ProvenFirmware, after.Firmware);
    }

    [Fact]
    public async Task Confirm_WhenTheRouteIsAbsent_HardGatesFirmwareTooOld_AndHoldsPairing()
    {
        // The F18 hard gate's PRIMARY branch (DevicePairingService: Fail("firmware-too-old")
        // with pairing held): router 404 with an empty body = route absent = pre-1.6.0.
        // Deleting those lines kept the suite green — this pins them.
        using Fixture fixture = new(system: _ => CannedDeviceHandler.Json(HttpStatusCode.OK, RealDeviceSystem));
        fixture.Http
            .Respond("GET", "/auth/bootstrap", Bootstrap)
            .Respond("POST", "/pair/request", Challenge)
            .Respond("POST", "/pair/confirm", ConfirmOk);
        fixture.Http.Respond("GET", "/data/user/tool-integrations", string.Empty, HttpStatusCode.NotFound);

        PairResult begun = await fixture.Service.BeginAsync("http://127.0.0.1:8081", CancellationToken.None);
        Assert.True(begun.Ok);

        PairResult confirmed = await fixture.Service.ConfirmAsync("123456", "permanent", CancellationToken.None);

        Assert.False(confirmed.Ok);
        Assert.Equal("firmware-too-old", confirmed.ErrCode);
        Assert.True(fixture.Config.Current.IsPaired, "credentials are stored; pairing is HELD (§3.1)");
        Assert.Equal("firmware-too-old", fixture.Status.Snapshot().Gate);
    }
}
