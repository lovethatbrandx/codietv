using System.Text;

namespace Codie.Code27;

/// <summary>
/// Pairing result. <c>local_secret</c> is the raw HMAC key string — UTF-8 bytes, never hex-decoded.
/// </summary>
public sealed record Code27Credentials
{
    public required string LocalSecret { get; init; }

    public required string UserId { get; init; }

    public string? LocalSessionId { get; init; }

    public long? LocalSessionExpiresAtMs { get; init; }

    public AuthScope AuthScope { get; init; } = AuthScope.Permanent;

    public bool HasSession => !string.IsNullOrEmpty(LocalSessionId);

    /// <summary>Redacts LocalSecret: a record's synthesized ToString would otherwise log the HMAC key.</summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(nameof(UserId)).Append(" = ").Append(UserId);
        builder.Append(", ").Append(nameof(LocalSessionId)).Append(" = ").Append(LocalSessionId ?? "(none)");
        builder.Append(", ").Append(nameof(AuthScope)).Append(" = ").Append(AuthScope);
        builder.Append(", LocalSecret = <redacted>");
        return true;
    }
}
