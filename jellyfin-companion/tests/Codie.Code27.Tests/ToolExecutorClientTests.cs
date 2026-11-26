using System.Net;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Retry;
using Codie.Code27.Signing;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>
/// Residual 🟡 (Wave 1 verification): the session's liveness probe rides ONE long-lived
/// transport owned by the client — no fresh HttpClient/SocketsHttpHandler per silence
/// window — and dies with the client.
/// </summary>
public class ToolExecutorClientTests
{
    private static Code27ClientOptions Options() => new()
    {
        BaseAddress = new Uri("http://device:8081"),
        Credentials = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent },
        Clock = new TestClock(),
        NonceSource = new TestNonce(),
        Retry = RetryPolicy.None,
    };

    private static ToolExecutorClient Client(FakeHttpMessageHandler probeHandler)
    {
        var options = Options();
        return new ToolExecutorClient(
            new ToolIntegrationClient(options, new FakeHttpMessageHandler().Respond(HttpStatusCode.OK, "{}")),
            options,
            "integ-1",
            new ToolCatalog { Name = "catalog" },
            (_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded }),
            httpHandler: probeHandler);
    }

    [Fact]
    public async Task Probe_RidesOneLongLivedTransport_DisposedWithClient()
    {
        var probeHandler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
        var client = Client(probeHandler);

        Assert.True(await client.ProbeDeviceAsync(default));
        Assert.Single(probeHandler.Requests);

        await client.DisposeAsync();

        // A per-probe transport would build a fresh HttpClient here and still succeed;
        // the client-owned transport is disposed with the client and cannot prove liveness.
        Assert.False(await client.ProbeDeviceAsync(default));
        Assert.Single(probeHandler.Requests);
    }

    [Fact]
    public async Task Probe_TransportSurvivesAcrossProbes_SameHandlerConnection()
    {
        var probeHandler = new FakeHttpMessageHandler()
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}")
            .Respond(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
        var client = Client(probeHandler);

        Assert.True(await client.ProbeDeviceAsync(default));
        Assert.True(await client.ProbeDeviceAsync(default));
        Assert.Equal(2, probeHandler.Requests.Count);

        await client.DisposeAsync();
    }

    [Fact]
    public async Task Reconnect_BackoffResetsOnReady_HealthyDropRestartsAtInitialBackoff()
    {
        // REVIEW-LAURIE 🟡4: the ladder only reset when RunSessionAsync returned normally —
        // which never happens (the receive loop exits via exception) — so a healthy session's
        // later drop re-entered the catch with the accumulated delay (tool-link.mjs:192
        // resets on `ready`).
        var delays = new List<TimeSpan>();
        using var cts = new CancellationTokenSource();
        int connects = 0;
        var client = new ToolExecutorClient(
            new FakeTools(),
            Options(),
            "integ-1",
            new ToolCatalog { Name = "catalog" },
            (_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded }),
            connect: (_, integrationId, challenge, _) =>
            {
                // Session 3 is healthy (sends a verified ready), then drops like the others.
                var socket = new DropSocket();
                if (connects++ == 2)
                {
                    socket.Enqueue(ReadyFrame(integrationId, challenge));
                }

                return Task.FromResult<IExecutorSocket>(socket);
            },
            delay: (delay, _) =>
            {
                delays.Add(delay);
                if (delays.Count >= 3)
                {
                    cts.Cancel();
                }

                return Task.CompletedTask;
            });

        await client.RunAsync(cts.Token);
        await client.DisposeAsync();

        Assert.Equal(3, delays.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), delays[0]); // first blip: InitialBackoff
        Assert.Equal(TimeSpan.FromSeconds(2), delays[1]); // consecutive failure: ladder step
        Assert.Equal(TimeSpan.FromSeconds(1), delays[2]); // healthy session then drop: RESET (pre-fix: 4 s)
    }

    [Fact]
    public async Task Unreachable_RaisesOnSessionDrop()
    {
        using var cts = new CancellationTokenSource();
        Exception? raised = null;
        var client = new ToolExecutorClient(
            new FakeTools(),
            Options(),
            "integ-1",
            new ToolCatalog { Name = "catalog" },
            (_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded }),
            connect: (_, _, _, _) => Task.FromResult<IExecutorSocket>(new DropSocket()), // drops before ready
            delay: (_, _) => Task.CompletedTask);
        client.Unreachable += ex =>
        {
            raised = ex;
            cts.Cancel(); // first drop is enough evidence
        };

        await client.RunAsync(cts.Token);
        await client.DisposeAsync();

        Assert.NotNull(raised); // raised for future subscribers — proven alive on its trigger
        Assert.IsType<IOException>(raised);
    }

    [Fact]
    public async Task OnlineChanged_RaisesTrueOnReady_ThenFalseOnDrop()
    {
        var seen = new List<bool>();
        using var cts = new CancellationTokenSource();
        int connects = 0;
        var client = new ToolExecutorClient(
            new FakeTools(),
            Options(),
            "integ-1",
            new ToolCatalog { Name = "catalog" },
            (_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded }),
            connect: (_, integrationId, challenge, _) =>
            {
                var socket = new DropSocket();
                if (connects++ == 0)
                {
                    socket.Enqueue(ReadyFrame(integrationId, challenge)); // first session is healthy
                }

                return Task.FromResult<IExecutorSocket>(socket);
            },
            delay: (_, _) => Task.CompletedTask);
        client.OnlineChanged += online =>
        {
            seen.Add(online);
            if (!online)
            {
                cts.Cancel();
            }
        };

        await client.RunAsync(cts.Token);
        await client.DisposeAsync();

        Assert.True(seen.Count >= 2); // shutdown may append a final false — transitions are what count
        Assert.True(seen[0], "ready must raise OnlineChanged(true)");
        Assert.False(seen[1], "the drop after ready must raise OnlineChanged(false)");
    }

    private static string ReadyFrame(string integrationId, string challenge)
        => $"{{\"type\":\"ready\",\"data\":{{\"revision\":1,\"proof\":\"{RequestSigner.DeviceProof("secret", $"ws:{integrationId}", challenge)}\"}}}}";

    /// <summary>Socket that serves queued frames, then faults the receive (a dropped connection).</summary>
    private sealed class DropSocket : IExecutorSocket
    {
        private readonly Queue<string> _frames = new();

        public void Enqueue(string frame) => _frames.Enqueue(frame);

        public Task<string> ReceiveAsync(CancellationToken cancellationToken)
            => _frames.Count > 0
                ? Task.FromResult(_frames.Dequeue())
                : Task.FromException<string>(new IOException("connection reset"));

        public Task SendAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTools : IToolIntegrationClient
    {
        public Task<ToolCatalogRevision> GetCatalogRevisionAsync(string integrationId, CancellationToken cancellationToken = default)
            => Task.FromResult(new ToolCatalogRevision(Exists: false, Revision: 0));

        public Task<long> RegisterCatalogAsync(string integrationId, ToolCatalog catalog, long expectedRevision, CancellationToken cancellationToken = default)
            => Task.FromResult(1L);

        public Task<long> EnsureCatalogAsync(string integrationId, ToolCatalog catalog, long? lastWrittenRevision, CancellationToken cancellationToken = default)
            => Task.FromResult(lastWrittenRevision ?? 1L);

        public Task DeleteCatalogAsync(string integrationId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
