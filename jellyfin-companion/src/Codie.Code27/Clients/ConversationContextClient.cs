using System.Text;
using System.Text.Json.Nodes;
using Codie.Code27.Http;

namespace Codie.Code27.Clients;

/// <summary>One conversation-context feed frame (F19): a frame + a now-playing line with a TTL.</summary>
public sealed record ConversationContext
{
    /// <summary>Source image bytes (JPEG/PNG). Kept ≤ ~700 KiB so base64 fits the ~1 MiB JSON cap.</summary>
    public byte[]? Image { get; init; }

    public string? Text { get; init; }

    public long TtlMs { get; init; } = 20_000;

    /// <summary>Source-byte cap before base64 inflation (~700 KiB keeps the JSON body under ~1 MiB).</summary>
    public const int MaxImageBytes = 700 * 1024;

    public void Validate()
    {
        if (Image is { Length: > MaxImageBytes })
        {
            throw new Code27ApiException(
                $"context image must not exceed {MaxImageBytes} bytes (base64 must fit the ~1 MiB JSON cap); got {Image.Length}",
                413, "IMAGE_TOO_LARGE", Code27ErrorKind.ImageTooLarge);
        }
    }
}

/// <summary>
/// Conversation-context feed (F19 / STRUCTURE.md §3.5): PUT/DELETE /data/user/conversation/context.
/// Gives the Codie live "sight" with zero history pollution (TTL expiry).
/// </summary>
public interface IConversationContextClient
{
    Task SetContextAsync(ConversationContext context, CancellationToken cancellationToken = default);

    Task ClearContextAsync(CancellationToken cancellationToken = default);
}

public sealed class ConversationContextClient : IConversationContextClient, IDisposable
{
    private const string ContextPath = "/v1/api/data/user/conversation/context";

    private readonly Code27Transport _transport;

    public ConversationContextClient(Code27ClientOptions options, HttpMessageHandler? handler = null, Func<Code27Credentials?>? credentialProvider = null)
    {
        _transport = new Code27Transport(options, handler, credentialProvider);
    }

    public async Task SetContextAsync(ConversationContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();
        var body = new JsonObject
        {
            ["image_base64"] = context.Image is null ? null : Convert.ToBase64String(context.Image),
            ["text"] = context.Text,
            ["ttl_ms"] = context.TtlMs,
        };
        await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Put,
            PathAndQuery = ContextPath,
            Mode = PayloadMode.Json,
            Body = Encoding.UTF8.GetBytes(body.ToJsonString()),
            ContentType = "application/json",
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearContextAsync(CancellationToken cancellationToken = default)
    {
        await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Delete,
            PathAndQuery = ContextPath,
            Mode = PayloadMode.Empty,
        }, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _transport.Dispose();
}
