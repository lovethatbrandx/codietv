using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Codie.Code27.Http;

namespace Codie.Code27.Clients;

/// <summary>Memory card as returned by the device (read shape; validity is a string).</summary>
public sealed record MemoryCard
{
    public string? Id { get; init; }

    public string? CharacterId { get; init; }

    public string? Content { get; init; }

    public string? Category { get; init; }

    /// <summary>"permanent" or "temporary" on read (device sends strings, not ints).</summary>
    public string? Validity { get; init; }

    public bool IsUserEdited { get; init; }

    public long? CreatedAt { get; init; }

    public long? UpdatedAt { get; init; }

    public static MemoryCard FromJson(JsonElement data) => new()
    {
        Id = JsonRead.GetString(data, "id"),
        CharacterId = JsonRead.GetString(data, "characterId"),
        Content = JsonRead.GetString(data, "content"),
        Category = JsonRead.GetString(data, "category"),
        Validity = JsonRead.GetString(data, "validity"),
        IsUserEdited = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("isUserEdited", out var e)
            && e.ValueKind == JsonValueKind.True,
        CreatedAt = JsonRead.GetLong(data, "createdAt"),
        UpdatedAt = JsonRead.GetLong(data, "updatedAt"),
    };
}

/// <summary>Memory card write payload. validity is an integer 0|1 on write (device quirk).</summary>
public sealed record MemoryCardWrite
{
    public required string CharacterId { get; init; }

    public string? Content { get; init; }

    public string? Category { get; init; }

    /// <summary>0 = permanent, 1 = temporary. Must be 0|1 (openapi validity range).</summary>
    public int? Validity { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(CharacterId))
        {
            throw new ArgumentException("memory card needs a characterId", nameof(CharacterId));
        }

        if (Validity is not (null or 0 or 1))
        {
            throw new ArgumentException($"validity must be 0 or 1, got {Validity}", nameof(Validity));
        }

        if (Content is not null && string.IsNullOrWhiteSpace(Content))
        {
            throw new ArgumentException("content must be non-blank when supplied", nameof(Content));
        }
    }

    public string ToJson()
    {
        Validate();
        var node = new JsonObject { ["characterId"] = CharacterId };
        if (Content is not null)
        {
            node["content"] = Content;
        }

        if (Category is not null)
        {
            node["category"] = Category;
        }

        if (Validity is not null)
        {
            node["validity"] = Validity;
        }

        return node.ToJsonString();
    }
}

public sealed record MemoryCardPage(IReadOnlyList<MemoryCard> Cards, long Total, long Page, long PageSize, long TotalPages);

/// <summary>CRUD over /data/user/memory/cards (STRUCTURE.md §3.1 IMemoryCardClient).</summary>
public interface IMemoryCardClient
{
    Task<MemoryCardPage> ListMemoryCardsAsync(string characterId, long page = 1, long pageSize = 20, CancellationToken cancellationToken = default);

    Task<MemoryCard> GetMemoryCardAsync(string cardId, string characterId, CancellationToken cancellationToken = default);

    Task UpsertMemoryCardAsync(string cardId, MemoryCardWrite write, CancellationToken cancellationToken = default);

    Task DeleteMemoryCardAsync(string cardId, string characterId, CancellationToken cancellationToken = default);
}

public sealed class MemoryCardClient : IMemoryCardClient, IDisposable
{
    private readonly Code27Transport _transport;

    public MemoryCardClient(Code27ClientOptions options, HttpMessageHandler? handler = null, Func<Code27Credentials?>? credentialProvider = null)
    {
        _transport = new Code27Transport(options, handler, credentialProvider);
    }

    public async Task<MemoryCardPage> ListMemoryCardsAsync(string characterId, long page = 1, long pageSize = 20, CancellationToken cancellationToken = default)
    {
        string query = "?characterId=" + Uri.EscapeDataString(characterId)
                       + "&page=" + page + "&pageSize=" + pageSize;
        var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = "/v1/api/data/user/memory/cards" + query,
            Mode = PayloadMode.Empty,
        }, cancellationToken).ConfigureAwait(false));

        var cards = new List<MemoryCard>();
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("cards", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                cards.Add(MemoryCard.FromJson(item));
            }
        }

        return new MemoryCardPage(
            cards,
            JsonRead.GetLong(data, "total") ?? 0,
            JsonRead.GetLong(data, "page") ?? page,
            JsonRead.GetLong(data, "page_size") ?? pageSize,
            JsonRead.GetLong(data, "total_pages") ?? 0);
    }

    public async Task<MemoryCard> GetMemoryCardAsync(string cardId, string characterId, CancellationToken cancellationToken = default)
    {
        var data = ApiEnvelope.GetData(await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Get,
            PathAndQuery = CardPath(cardId) + CharacterQuery(characterId),
            Mode = PayloadMode.Empty,
        }, cancellationToken).ConfigureAwait(false));
        return MemoryCard.FromJson(data);
    }

    public async Task UpsertMemoryCardAsync(string cardId, MemoryCardWrite write, CancellationToken cancellationToken = default)
    {
        await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Put,
            PathAndQuery = CardPath(cardId),
            Mode = PayloadMode.Json,
            Body = Encoding.UTF8.GetBytes(write.ToJson()),
            ContentType = "application/json",
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteMemoryCardAsync(string cardId, string characterId, CancellationToken cancellationToken = default)
    {
        await _transport.SendAsync(new Code27Request
        {
            Method = HttpMethod.Delete,
            PathAndQuery = CardPath(cardId) + CharacterQuery(characterId),
            Mode = PayloadMode.Empty,
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string CardPath(string cardId) => "/v1/api/data/user/memory/cards/" + Uri.EscapeDataString(cardId);

    /// <summary>GET and DELETE both carry the REQUIRED characterId query (device 400 without it).</summary>
    private static string CharacterQuery(string characterId)
    {
        if (string.IsNullOrWhiteSpace(characterId))
        {
            throw new ArgumentException("memory card needs a characterId", nameof(characterId));
        }

        return "?characterId=" + Uri.EscapeDataString(characterId);
    }

    public void Dispose() => _transport.Dispose();
}
