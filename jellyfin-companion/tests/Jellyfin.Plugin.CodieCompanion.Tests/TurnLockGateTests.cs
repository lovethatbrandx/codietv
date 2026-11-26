using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Device;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §2d: the device-global turn lock (ambient skips, diagnostic waits and
/// replaces the next ambient tick) and the gate where Busy ≠ Unavailable (F9/Q4) —
/// a held lock short-circuits with ZERO network calls, a dead device is Unavailable.
/// Also pins: the context-feed PUT is not subject to the lock (it never sees one).
/// </summary>
public class TurnLockGateTests
{
    private static (FakeConfigSource Config, CannedDeviceHandler Http, DeviceClientFactory Factory) PairedDevice()
    {
        var config = new FakeConfigSource
        {
            Current = new PluginConfiguration
            {
                DeviceBaseUrl = "http://127.0.0.1:8081",
                LocalSecret = "secret",
                UserId = "user-1",
            },
        };
        var http = new CannedDeviceHandler();
        var factory = new DeviceClientFactory(config, http);
        return (config, http, factory);
    }

    [Fact]
    public void Ambient_SkipsWhileHeld_NeverQueues()
    {
        using var turnLock = new TurnLock();

        Assert.True(turnLock.TryAcquireAmbient(out IDisposable? lease));
        Assert.NotNull(lease);
        Assert.True(turnLock.IsHeld);

        // F9/Q4: the ambient reaction skips immediately — it never waits its turn.
        Assert.False(turnLock.TryAcquireAmbient(out IDisposable? second));
        Assert.Null(second);

        lease!.Dispose();
        Assert.False(turnLock.IsHeld);
        Assert.True(turnLock.TryAcquireAmbient(out IDisposable? third));
        third!.Dispose();
    }

    [Fact]
    public async Task Diagnostic_WaitsForTheSlot_ThenTakesIt()
    {
        using var turnLock = new TurnLock();
        Assert.True(turnLock.TryAcquireAmbient(out IDisposable? ambient));
        Assert.NotNull(ambient);

        Task<IDisposable?> waiting = turnLock.AcquireDiagnosticAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(waiting.IsCompleted, "the diagnostic must wait while a turn is in flight");

        ambient!.Dispose(); // current turn finishes
        using IDisposable? lease = await waiting;
        Assert.NotNull(lease);
        Assert.True(turnLock.IsHeld);
        Assert.False(turnLock.TryAcquireAmbient(out _), "ambient skips while the diagnostic holds the slot");
    }

    [Fact]
    public async Task DiagnosticReplacesTheNextAmbientTick_WithoutQueueingIt()
    {
        using var turnLock = new TurnLock();
        Assert.True(turnLock.TryAcquireAmbient(out IDisposable? ambient));

        // Diagnostic waits for the slot; ambient still skips the whole time (never queues
        // behind the waiter — the diagnostic REPLACES the next ambient tick, §2d).
        Task<IDisposable?> diagnostic = turnLock.AcquireDiagnosticAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(turnLock.TryAcquireAmbient(out _));

        ambient!.Dispose();
        using IDisposable? lease = await diagnostic;
        Assert.NotNull(lease);
        Assert.False(turnLock.TryAcquireAmbient(out _));
    }

    [Fact]
    public async Task Gate_HeldLockReportsBusy_WithoutAnyDeviceCall()
    {
        (_, CannedDeviceHandler http, DeviceClientFactory factory) = PairedDevice();
        using (factory)
        using (var turnLock = new TurnLock())
        {
            var gate = new TurnLockDeviceGate(turnLock, factory);
            Assert.True(turnLock.TryAcquireAmbient(out IDisposable? ambient));

            DeviceGateVerdict verdict = await gate.EvaluateAsync(CancellationToken.None);

            Assert.Equal(DeviceGateVerdict.Busy, verdict);
            Assert.Equal(0, http.RequestCount); // Busy costs NOTHING (§3.3) — no probe at all
            ambient!.Dispose();
        }
    }

    [Fact]
    public async Task Gate_UnreachableDeviceIsUnavailable_NotBusy()
    {
        (_, CannedDeviceHandler http, DeviceClientFactory factory) = PairedDevice();
        http.Fail("GET", "/device/state");
        using (factory)
        using (var turnLock = new TurnLock())
        {
            var gate = new TurnLockDeviceGate(turnLock, factory);

            DeviceGateVerdict verdict = await gate.EvaluateAsync(CancellationToken.None);

            Assert.Equal(DeviceGateVerdict.Unavailable, verdict);
            Assert.NotEqual(DeviceGateVerdict.Busy, verdict); // F9/Q4: never conflated
        }
    }

    [Fact]
    public async Task Gate_ConversationBlockedIsUnavailable()
    {
        (_, CannedDeviceHandler http, DeviceClientFactory factory) = PairedDevice();
        http.Respond("GET", "/device/state", "{\"success\":true,\"data\":{\"conversation_blocked\":true}}");
        using (factory)
        using (var turnLock = new TurnLock())
        {
            var gate = new TurnLockDeviceGate(turnLock, factory);
            Assert.Equal(DeviceGateVerdict.Unavailable, await gate.EvaluateAsync(CancellationToken.None));
        }
    }

    [Fact]
    public async Task Gate_HealthyDeviceIsAvailable_AndProbesAreCached()
    {
        (_, CannedDeviceHandler http, DeviceClientFactory factory) = PairedDevice();
        http.Respond("GET", "/device/state", "{\"success\":true,\"data\":{\"conversation_blocked\":false}}");
        using (factory)
        using (var turnLock = new TurnLock())
        {
            var gate = new TurnLockDeviceGate(turnLock, factory);

            Assert.Equal(DeviceGateVerdict.Available, await gate.EvaluateAsync(CancellationToken.None));
            Assert.Equal(DeviceGateVerdict.Available, await gate.EvaluateAsync(CancellationToken.None));
            Assert.Equal(1, http.RequestCount); // one probe per cache window — a skipped reaction stays cheap
        }
    }

    [Fact]
    public void ContextFeed_TakesNoTurnLockDependency()
    {
        // §2d: "The context-feed PUT is NOT a chat turn and is NOT subject to the lock" —
        // pinned structurally: the feed's constructor has no TurnLock to consult.
        var ctor = typeof(ContextFeedService).GetConstructors().Single();
        Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType == typeof(TurnLock));
    }
}
