using System.Security.Cryptography;
using System.Text;
using Codie.Code27.Http;

namespace Codie.Code27.Signing;

/// <summary>
/// The CODE27 LocalAuthGuard request signature, ported from local_api.py headers()
/// and media_session.py (multipart quirk) and verified against codie_host sign.mjs.
///
/// Canonical string: METHOD|PATH|TIMESTAMP|NONCE|PAYLOAD_MODE|BODY_HASH|USER_ID
///   - METHOD is upper-cased regardless of caller input (Go SDK does ToUpper explicitly).
///   - PATH is percent-DECODED and includes the /v1/api prefix; query and fragment are excluded.
///   - HMAC-SHA256 keyed by the RAW UTF-8 bytes of local_secret (never hex-decoded), lowercase hex.
/// </summary>
public static class RequestSigner
{
    /// <summary>Body-hash literal for multipart bodies (media_session.py / sign.mjs).</summary>
    public const string UnsignedPayload = "UNSIGNED-PAYLOAD";

    public const string EmptyMode = RequestSigningStrings.Empty;

    private const string DeviceProofPrefix = "codie-device-proof";

    public static string EmptyBodyHash { get; } = Sha256Hex(ReadOnlySpan<byte>.Empty);

    public static string Sha256Hex(ReadOnlySpan<byte> body) => HexLower(SHA256.HashData(body));

    /// <summary>Lowercase hex digest (Python .hexdigest() / JS .digest('hex') shape).</summary>
    public static string HexLower(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length * 2];
        const string alphabet = "0123456789abcdef";
        for (int i = 0; i < bytes.Length; i++)
        {
            chars[i * 2] = alphabet[bytes[i] >> 4];
            chars[(i * 2) + 1] = alphabet[bytes[i] & 0xF];
        }

        return new string(chars);
    }

    public static string CanonicalString(
        string method,
        string pathAndQuery,
        string timestamp,
        string nonce,
        string payloadMode,
        string bodyHash,
        string userId)
        => string.Join('|',
            method.ToUpperInvariant(),
            DecodePath(pathAndQuery),
            timestamp,
            nonce,
            payloadMode,
            bodyHash,
            userId);

    /// <summary>unquote(urlsplit(path).path): drop query/fragment, then percent-decode.</summary>
    public static string DecodePath(string pathAndQuery)
    {
        ReadOnlySpan<char> span = pathAndQuery;
        int cut = span.IndexOfAny('?', '#');
        string path = cut >= 0 ? pathAndQuery[..cut] : pathAndQuery;
        return Uri.UnescapeDataString(path);
    }

    public static string SignHex(string canonical, string localSecret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(localSecret));
        return HexLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical)));
    }

    public static SignedHeaders Sign(
        string method,
        string pathAndQuery,
        string payloadMode,
        string bodyHash,
        Code27Credentials credentials,
        string timestamp,
        string nonce)
    {
        string userId = credentials.UserId ?? string.Empty;
        string canonical = CanonicalString(method, pathAndQuery, timestamp, nonce, payloadMode, bodyHash, userId);
        return new SignedHeaders(
            Signature: SignHex(canonical, credentials.LocalSecret),
            Timestamp: timestamp,
            Nonce: nonce,
            PayloadMode: payloadMode,
            BodyHash: bodyHash,
            UserId: userId,
            SessionId: credentials.HasSession ? credentials.LocalSessionId : null,
            Canonical: canonical);
    }

    /// <summary>
    /// WebSocket URLs sign a GET and carry the header values as query params
    /// (local_api.py websocket_url / sign.mjs signedWsQuery): payload mode "empty",
    /// empty-body hash. The raw path is used as signed path (query excluded from the canonical).
    /// </summary>
    public static Uri BuildWebSocketUri(
        Uri baseAddress,
        string path,
        Code27Credentials credentials,
        string timestamp,
        string nonce,
        IEnumerable<KeyValuePair<string, string>>? extraQuery = null)
    {
        var signed = Sign("GET", path, EmptyMode, EmptyBodyHash, credentials, timestamp, nonce);
        var builder = new StringBuilder();
        builder.Append("sig=").Append(Uri.EscapeDataString(signed.Signature))
            .Append("&timestamp=").Append(Uri.EscapeDataString(signed.Timestamp))
            .Append("&nonce=").Append(Uri.EscapeDataString(signed.Nonce))
            .Append("&payload_mode=").Append(Uri.EscapeDataString(signed.PayloadMode))
            .Append("&body_hash=").Append(Uri.EscapeDataString(signed.BodyHash))
            .Append("&user_id=").Append(Uri.EscapeDataString(signed.UserId));
        if (signed.SessionId is not null)
        {
            builder.Append("&session_id=").Append(Uri.EscapeDataString(signed.SessionId));
        }

        if (extraQuery is not null)
        {
            foreach (var (key, value) in extraQuery)
            {
                builder.Append('&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
            }
        }

        string scheme = baseAddress.Scheme switch
        {
            "http" => "ws",
            "https" => "wss",
            "ws" => "ws",
            "wss" => "wss",
            _ => throw new ArgumentException($"unsupported scheme '{baseAddress.Scheme}'", nameof(baseAddress)),
        };
        var uriBuilder = new UriBuilder(baseAddress) { Scheme = scheme, Query = builder.ToString() };
        // UriBuilder.Path is the base path; the WS path is absolute on the device root.
        uriBuilder.Path = path;
        return uriBuilder.Uri;
    }

    /// <summary>
    /// Device-proof challenge-response (sign.mjs deviceProof): the device proves it holds
    /// the credential by answering a fresh challenge with
    /// HMAC-SHA256(secret, codie-device-proof|v1|&lt;context&gt;|&lt;challenge&gt;).
    /// Context is ws:&lt;integration id&gt; for an executor socket, "http" for the HTTP probe.
    /// </summary>
    public static string DeviceProof(string localSecret, string context, string challenge)
    {
        string canonical = string.Join('|', DeviceProofPrefix, "v1", context, challenge);
        return SignHex(canonical, localSecret);
    }

    /// <summary>Timing-safe proof comparison (length first, then fixed-time equals).</summary>
    public static bool ProofMatches(string localSecret, string context, string challenge, string? proof)
    {
        if (string.IsNullOrEmpty(proof))
        {
            return false;
        }

        byte[] want = Encoding.UTF8.GetBytes(DeviceProof(localSecret, context, challenge));
        byte[] got = Encoding.UTF8.GetBytes(proof);
        return want.Length == got.Length && CryptographicOperations.FixedTimeEquals(want, got);
    }

    public static string WsProofContext(string integrationId) => "ws:" + integrationId;

    public static string NewChallenge() => HexLower(RandomNumberGenerator.GetBytes(16));
}
