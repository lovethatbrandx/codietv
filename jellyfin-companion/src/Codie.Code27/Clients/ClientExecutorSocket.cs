using System.Net.WebSockets;
using System.Text;
using Codie.Code27.Http;
using Codie.Code27.Signing;

namespace Codie.Code27.Clients;

/// <summary>
/// Real executor socket over <see cref="ClientWebSocket"/>. The URL is a signed GET whose
/// signature travels as query params (local_api.py websocket_url / sign.mjs signedWsQuery).
/// Keep-alive pings every 20s are outbound only: the runtime sends them but never enforces
/// a pong deadline and never surfaces the device's pings to ReceiveAsync — dead-peer
/// detection is the ToolExecutorSession watchdog's HTTP liveness probe (see that class).
/// Frames are capped at 1 MiB (tool-link.mjs MAX_FRAME_BYTES).
/// </summary>
public sealed class ClientExecutorSocket : IExecutorSocket
{
    private const string ExecutorPathFormat = "/v1/ws/tool-integrations/{0}/executor";

    private readonly ClientWebSocket _socket;

    private ClientExecutorSocket(ClientWebSocket socket) => _socket = socket;

    /// <summary>The device answers the challenge in `ready`; pass this to the session for proof verification.</summary>
    public static string NewChallenge() => RequestSigner.NewChallenge();

    public static async Task<ClientExecutorSocket> ConnectAsync(
        Code27ClientOptions options,
        string integrationId,
        string challenge,
        CancellationToken cancellationToken)
    {
        var credentials = options.Credentials
            ?? throw new InvalidOperationException("executor socket requires credentials");
        string path = string.Format(ExecutorPathFormat, Uri.EscapeDataString(integrationId));
        var uri = RequestSigner.BuildWebSocketUri(
            options.BaseAddress, path, credentials,
            options.Clock.UtcNow.ToUnixTimeSeconds().ToString(),
            options.NonceSource.NextNonce(),
            new Dictionary<string, string> { ["challenge"] = challenge });

        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        try
        {
            await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new ClientExecutorSocket(socket);
    }

    public async Task<string> ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var assembler = new WsMessageAssembler();
        WebSocketReceiveResult result;
        do
        {
            result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new Code27ApiException("executor socket closed by device", null, "WS_CLOSED", Code27ErrorKind.Network);
            }

            assembler.Append(buffer.AsSpan(0, result.Count));
        }
        while (!result.EndOfMessage);

        return assembler.Complete();
    }

    public async Task SendAsync(string text, CancellationToken cancellationToken)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);
        await _socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Closing a socket that is already gone is not an error worth surfacing.
        }
        finally
        {
            _socket.Dispose();
        }
    }
}

/// <summary>
/// Assembles one text message across continuation chunks with a hard size cap
/// (tool-link.mjs MAX_FRAME_BYTES = 1 MiB): bytes accumulate raw and decode once, so a
/// multi-byte UTF-8 sequence split across chunk boundaries cannot corrupt the message.
/// </summary>
internal sealed class WsMessageAssembler
{
    internal const int MaxFrameBytes = 1024 * 1024;

    private readonly MemoryStream _bytes = new();

    public void Append(ReadOnlySpan<byte> chunk)
    {
        if (_bytes.Length + chunk.Length > MaxFrameBytes)
        {
            throw new Code27ApiException(
                $"executor frame exceeds {MaxFrameBytes / (1024 * 1024)} MiB", null, "FRAME_TOO_LARGE", Code27ErrorKind.Network);
        }

        _bytes.Write(chunk);
    }

    public string Complete()
    {
        byte[] message = _bytes.ToArray();
        _bytes.Dispose();
        return Encoding.UTF8.GetString(message);
    }
}
