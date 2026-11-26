using Codie.Code27.Http;
using Codie.Code27.Models;

namespace Codie.Code27.Clients;

/// <summary>
/// Supervised executor connection: holds the /v1/ws/tool-integrations/{id}/executor socket open,
/// relays invoke→result, and reconnects with verify-before-reconnect (re-GET revision before any
/// re-PUT; never blindly re-PUT). Backoff 1s→30s, RESET to 1s when a session raises Ready
/// (tool-link.mjs:192 — a healthy session's later drop reconnects immediately, the ladder only
/// accumulates across consecutive failures). Dead-peer detection is the session watchdog's
/// 60 s silence window + HTTP liveness probe (ToolExecutorSession).
/// </summary>
public sealed class ToolExecutorClient : IAsyncDisposable
{
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    private readonly IToolIntegrationClient _tools;
    private readonly Code27ClientOptions _options;
    private readonly Func<Code27Credentials?> _credentials;
    private readonly Func<ToolInvocation, CancellationToken, Task<ToolResult>> _handler;
    private readonly Code27Transport _probeTransport;
    private readonly Func<Code27ClientOptions, string, string, CancellationToken, Task<IExecutorSocket>> _connect;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    // Written by the supervisor task and (on Ready) by the session's receive flow; sequenced
    // by the await of RunSessionAsync before the ladder next reads it — never concurrent.
    private TimeSpan _backoff = InitialBackoff;

    /// <param name="connect">Executor-socket dial seam (tests script drops/ready); defaults to the real signed WS dial.</param>
    /// <param name="delay">Reconnect-delay seam (tests record the ladder); defaults to Task.Delay.</param>
    public ToolExecutorClient(
        IToolIntegrationClient tools,
        Code27ClientOptions options,
        string integrationId,
        ToolCatalog catalog,
        Func<ToolInvocation, CancellationToken, Task<ToolResult>> handler,
        Func<Code27Credentials?>? credentialProvider = null,
        HttpMessageHandler? httpHandler = null,
        Func<Code27ClientOptions, string, string, CancellationToken, Task<IExecutorSocket>>? connect = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _tools = tools;
        _options = options;
        _credentials = credentialProvider ?? (() => options.Credentials);
        _handler = handler;
        _connect = connect ?? DefaultConnectAsync;
        _delay = delay ?? Task.Delay;
        IntegrationId = integrationId;
        Catalog = catalog;
        // One long-lived probe transport for the client's life: building an HttpClient per
        // probe churns a fresh SocketsHttpHandler every silence window.
        _probeTransport = new Code27Transport(
            new Code27ClientOptions
            {
                BaseAddress = options.BaseAddress,
                Clock = options.Clock,
                NonceSource = options.NonceSource,
                Retry = Retry.RetryPolicy.None,
                RequestTimeout = ProbeTimeout,
            },
            httpHandler,
            _credentials);
    }

    public string IntegrationId { get; }

    public ToolCatalog Catalog { get; }

    /// <summary>
    /// Raised when the device fails to prove identity or the address is unreachable.
    /// Raised for future subscribers (Wave 3 status panel); no in-repo subscriber yet.
    /// </summary>
    public event Action<Exception>? Unreachable;

    /// <summary>
    /// Raised on socket ready/disconnect transitions. Raised for future subscribers
    /// (Wave 3 status panel); no in-repo subscriber yet.
    /// </summary>
    public event Action<bool>? OnlineChanged;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        long? lastWrittenRevision = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                lastWrittenRevision = await _tools.EnsureCatalogAsync(IntegrationId, Catalog, lastWrittenRevision, cancellationToken)
                    .ConfigureAwait(false);
                await RunSessionAsync(cancellationToken).ConfigureAwait(false);
                _backoff = InitialBackoff;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Code27ApiException ex) when (ex.DeviceErrorCode == "DEVICE_PROOF_MISMATCH")
            {
                Unreachable?.Invoke(ex);
                OnlineChanged?.Invoke(false);
                break; // Do not hammer an impostor device.
            }
            catch (Exception ex)
            {
                Unreachable?.Invoke(ex);
                OnlineChanged?.Invoke(false);
                try
                {
                    await _delay(_backoff, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                _backoff = TimeSpan.FromMilliseconds(Math.Min(_backoff.TotalMilliseconds * 2, MaxBackoff.TotalMilliseconds));
            }
        }

        OnlineChanged?.Invoke(false);
    }

    private static async Task<IExecutorSocket> DefaultConnectAsync(
        Code27ClientOptions options, string integrationId, string challenge, CancellationToken cancellationToken)
        => await ClientExecutorSocket.ConnectAsync(options, integrationId, challenge, cancellationToken).ConfigureAwait(false);

    private async Task RunSessionAsync(CancellationToken cancellationToken)
    {
        var credentials = _credentials()
            ?? throw new InvalidOperationException("executor session requires credentials");
        string challenge = ClientExecutorSocket.NewChallenge();
        await using var socket = await _connect(_options, IntegrationId, challenge, cancellationToken)
            .ConfigureAwait(false);
        var watchdog = new DeadPeerWatchdog();
        var session = new ToolExecutorSession(_handler);
        session.Ready += _ =>
        {
            // Reset on ready (tool-link.mjs:192): a healthy session's later drop must
            // reconnect at InitialBackoff, not with the ladder accumulated before it.
            _backoff = InitialBackoff;
            OnlineChanged?.Invoke(true);
        };
        await session.RunAsync(socket, IntegrationId, credentials, challenge, watchdog, cancellationToken, ProbeDeviceAsync)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Liveness probe for the session watchdog: any HTTP answer from the device (even 4xx/5xx
    /// or success:false) proves it is reachable; only Network/Timeout means gone. Rides the
    /// client's single long-lived transport (no per-probe HttpClient churn) and is bounded by
    /// ProbeTimeout so a probe cannot stall detection.
    /// </summary>
    internal async Task<bool> ProbeDeviceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _probeTransport.SendAsync(new Code27Request
            {
                Method = HttpMethod.Get,
                PathAndQuery = "/v1/api/data/user/device/state",
                Mode = PayloadMode.Empty,
            }, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Code27ApiException ex)
        {
            return ex.Kind is not (Code27ErrorKind.Network or Code27ErrorKind.Timeout);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // No credentials, or the transport was disposed with the client: cannot prove liveness.
            return false;
        }
    }

    public ValueTask DisposeAsync()
    {
        _probeTransport.Dispose();
        return ValueTask.CompletedTask;
    }
}
