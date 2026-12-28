using Codie.Companion.Reactions;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using Codie.Companion.Core.Playback;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.6 / §2e / F20 / Q14: catalog reconciliation at startup, one supervised
/// executor cycle while watching, and the 15 s grace — the socket closes only when the
/// last session truly ends (closing on every stop would churn the WS at each episode
/// boundary). Reconnect policy always here; the bounded/never paths key off the same
/// Unreachable hook.
/// </summary>
public class ToolIntegrationHostTests
{
    // 2 s (was 150 ms — gate-blocker fix): the grace timer arms INSIDE OnPlaybackStop,
    // but the test measures from AFTER the call returns — under parallel load the stop
    // (observers, session end, registry) can take >100 ms, pushing the grace/3 assert
    // past the 150 ms expiry. 2 s keeps Grace/3 (667 ms) far below the expiry (fails
    // only if the stop itself takes >1.3 s) and stays well under every 4000 ms
    // EventuallyAsync that waits for the grace to expire.
    private static readonly TimeSpan TestGrace = TimeSpan.FromSeconds(2);

    private static (CoordinatorWorld World, ToolIntegrationHost Host) Build(Action<CodieSettings>? configure = null)
    {
        var world = new CoordinatorWorld(paired: true, configure: cfg =>
        {
            cfg.IntegrationId = "integration-1";
            configure?.Invoke(cfg);
        });
        var host = new ToolIntegrationHost(
            world.Config,
            world.Registry,
            world.Signal,
            world.Status,
            world.Factory,
            world.Coordinator,
            world.Clock,
            grace: TestGrace);
        return (world, host);
    }

    [Fact]
    public async Task Startup_ReconcilesTheDeviceSideCatalog()
    {
        (CoordinatorWorld world, ToolIntegrationHost host) = Build();
        using (world)
        {
            await host.StartAsync(CancellationToken.None);
            await CoordinatorWorld.EventuallyAsync(() => world.Http.Saw("GET", "/tool-integrations/integration-1"));
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task SessionStart_OpensTheCycle_LastStopClosesItOnlyAfterTheGrace()
    {
        (CoordinatorWorld world, ToolIntegrationHost host) = Build();
        using (world)
        {
            await host.StartAsync(CancellationToken.None);

            world.StartSession("s1", TimeSpan.FromMinutes(10));
            await CoordinatorWorld.EventuallyAsync(
                () => world.Status.Snapshot().Executor == "connecting",
                timeoutMs: 4000);

            world.Coordinator.OnPlaybackStop("s1", TimeSpan.FromMinutes(11));

            // Still open through the grace window (§2e)…
            await Task.Delay(TestGrace / 3);
            Assert.Equal("connecting", world.Status.Snapshot().Executor);

            // …then closed when the session truly ended.
            await CoordinatorWorld.EventuallyAsync(
                () => world.Status.Snapshot().Executor == "disconnected",
                timeoutMs: 4000);
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task AnotherSessionStillWatching_KeepsTheSocketOpenPastTheGrace()
    {
        (CoordinatorWorld world, ToolIntegrationHost host) = Build();
        using (world)
        {
            await host.StartAsync(CancellationToken.None);

            world.StartSession("s1", TimeSpan.FromMinutes(10));
            world.StartSession("s2", TimeSpan.FromMinutes(50));
            await CoordinatorWorld.EventuallyAsync(
                () => world.Status.Snapshot().Executor == "connecting",
                timeoutMs: 4000);

            world.Coordinator.OnPlaybackStop("s1", TimeSpan.FromMinutes(11)); // s2 still active

            await Task.Delay(TestGrace * 3);
            Assert.Equal("connecting", world.Status.Snapshot().Executor);

            world.Coordinator.OnPlaybackStop("s2", TimeSpan.FromMinutes(51));
            await CoordinatorWorld.EventuallyAsync(
                () => world.Status.Snapshot().Executor == "disconnected",
                timeoutMs: 4000);
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task DisabledTools_ReportsExecutorDisabled()
    {
        (CoordinatorWorld world, ToolIntegrationHost host) = Build();
        using (world)
        {
            world.Config.Current.ToolIntegrationEnabled = false;
            await host.StartAsync(CancellationToken.None);

            Assert.Equal("disabled", world.Status.Snapshot().Executor);
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ConcurrentEvaluateCycle_ExactlyOneExecutorCycleStarts()
    {
        // No IntegrationId → the startup reconcile skips (ReconcileAsync bails on an empty
        // id), so EVERY recorded request below belongs to a cycle's catalog-ensure attempt.
        (CoordinatorWorld world, ToolIntegrationHost host) = Build(cfg => cfg.IntegrationId = string.Empty);
        using (world)
        {
            await host.StartAsync(CancellationToken.None);

            // Four racers hit EvaluateCycle at the same instant — the config-save Changed vs
            // finished-cycle restart double-start (check-then-act across two locks).
            using var barrier = new Barrier(4);
            Thread[] racers = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
            {
                barrier.SignalAndWait();
                world.Signal.Publish(new SessionStateEvent(
                    SessionActivity.Started,
                    "s1",
                    "user-1",
                    "Alex",
                    new MediaItemInfo { Id = "item-1", Title = "Test Movie", Year = 1982 },
                    TimeSpan.Zero));
            })).ToArray();
            foreach (Thread racer in racers)
            {
                racer.Start();
            }

            foreach (Thread racer in racers)
            {
                racer.Join();
            }

            // ONE cycle = one verify-before-write (GET + PUT). Its next attempt rides the 1 s
            // reconnect backoff; four orphaned cycles would each have fired their own pair.
            await CoordinatorWorld.EventuallyAsync(() => world.Http.RequestCount >= 2);
            // Stop BEFORE sampling: StopAsync cancels the cycle token, so the healthy 1 s
            // retry ladder can never move the count again — the window below only has to
            // catch an orphaned racer cycle, and no slow tick can wait out the backoff into
            // cycle 2's pair.
            await host.StopAsync(CancellationToken.None);
            await Task.Delay(400);
            Assert.Equal(2, world.Http.RequestCount);
        }
    }

    [Fact]
    public async Task ZeroTools_IdlesTheExecutor_NoCycleAndNoCatalogPut()
    {
        // Unchecking every tool: an empty catalog is ILLEGAL device-side (catalog.mjs:
        // "tools must be a non-empty list"), so the executor must idle — no cycle, no
        // reconcile PUT, no backoff loop retrying a guaranteed-400 write forever
        // (bug 3 through a different door). "disabled", not a red "disconnected" row.
        (CoordinatorWorld world, ToolIntegrationHost host) = Build(cfg => cfg.EnabledTools = Array.Empty<string>());
        using (world)
        {
            await host.StartAsync(CancellationToken.None);
            Assert.Equal("disabled", world.Status.Snapshot().Executor);

            world.StartSession("s1", TimeSpan.FromMinutes(10));
            await Task.Delay(300); // give the startup reconcile and the session cycle their chance to (not) fire

            Assert.Equal(0, world.Http.RequestCount); // neither path touched the device
            Assert.Equal("disabled", world.Status.Snapshot().Executor);
            await host.StopAsync(CancellationToken.None);
        }
    }
}
