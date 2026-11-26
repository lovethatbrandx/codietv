using Codie.Code27.Signing;
using Xunit;

namespace Codie.Code27.Tests;

public class RequestSignerTests
{
    private const string Secret = "s3cr3t-key-ünïcode";
    private const string UserId = "user-1";

    private static Code27Credentials Creds(string? sessionId = null) => new()
    {
        LocalSecret = Secret,
        UserId = UserId,
        LocalSessionId = sessionId,
        AuthScope = AuthScope.Permanent,
    };

    // Golden vectors computed independently from local_api.py headers() via HMAC-SHA256.

    [Fact]
    public void CanonicalString_UppercasesMethod_ExcludesQuery_UsesRawUtf8Key()
    {
        // method deliberately lowercase; query deliberately present and must be excluded.
        string canonical = RequestSigner.CanonicalString(
            "post", "/v1/api/data/user/chat/turns?slot=1&x=%2F", "1700000000",
            "3c9d1f2a-4b5c-6d7e-8f90-123456789abc", "json",
            "57339791d1992c5c37718e5dfc6145742893592f6c12b71788b51bddfaa4c0ed", UserId);

        Assert.Equal(
            "POST|/v1/api/data/user/chat/turns|1700000000|3c9d1f2a-4b5c-6d7e-8f90-123456789abc|json|57339791d1992c5c37718e5dfc6145742893592f6c12b71788b51bddfaa4c0ed|user-1",
            canonical);

        Assert.Equal(
            "935dd429a4736310a9475fbfa3d62bafddfc621c00829474ab804498f3d43560",
            RequestSigner.SignHex(canonical, Secret));
    }

    [Fact]
    public void CanonicalString_DecodesPercentEncodedPath_EmptyBodyHash()
    {
        string bodyHash = RequestSigner.Sha256Hex(ReadOnlySpan<byte>.Empty);
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", bodyHash);

        // %2F -> '/', %20 -> ' ' (percent-decoded, query-free).
        string canonical = RequestSigner.CanonicalString(
            "GET", "/v1/api/data/user/memory/cards/a%2Fb%20c", "1700000001",
            "9a8b7c6d-5e4f-3a2b-1c0d-fedcba987654", "empty", bodyHash, UserId);

        Assert.Equal(
            "GET|/v1/api/data/user/memory/cards/a/b c|1700000001|9a8b7c6d-5e4f-3a2b-1c0d-fedcba987654|empty|e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855|user-1",
            canonical);

        Assert.Equal(
            "8c154414e4f1ccdf17b223f669cabc05d1aa9dc8a2790129b83807fd0b919c22",
            RequestSigner.SignHex(canonical, Secret));
    }

    [Fact]
    public void Multipart_UsesUnsignedPayloadLiteral()
    {
        string canonical = RequestSigner.CanonicalString(
            "POST", "/v1/api/data/user/chat/turns", "1700000002",
            "11112222-3333-4444-5555-666677778888", "multipart", "UNSIGNED-PAYLOAD", UserId);

        Assert.Equal(
            "POST|/v1/api/data/user/chat/turns|1700000002|11112222-3333-4444-5555-666677778888|multipart|UNSIGNED-PAYLOAD|user-1",
            canonical);
        Assert.Equal(RequestSigner.UnsignedPayload, "UNSIGNED-PAYLOAD");
        Assert.Equal(
            "89be7d0a71c47364d920e6e9535661b36600605cd4f8bcfb5c70c3b797d885e0",
            RequestSigner.SignHex(canonical, Secret));
    }

    [Fact]
    public void Sign_WithSessionCredential_CarriesSessionIdHeader_ButNotInCanonical()
    {
        var withSession = RequestSigner.Sign("GET", "/v1/api/data/user/slot", "empty",
            RequestSigner.EmptyBodyHash, Creds(sessionId: "sess-42"), "1700000003", "n-1");
        var withoutSession = RequestSigner.Sign("GET", "/v1/api/data/user/slot", "empty",
            RequestSigner.EmptyBodyHash, Creds(), "1700000003", "n-1");

        Assert.Equal("sess-42", withSession.SessionId);
        Assert.Null(withoutSession.SessionId);
        // The session id is a header, never part of the signed canonical string.
        Assert.DoesNotContain("sess-42", withSession.Canonical);
        Assert.Equal(withoutSession.Signature, withSession.Signature);
    }

    [Fact]
    public void EmptyBodyHash_IsSha256OfEmpty()
        => Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", RequestSigner.EmptyBodyHash);

    [Fact]
    public void DecodePath_DropsQueryAndFragment()
    {
        Assert.Equal("/v1/api/x", RequestSigner.DecodePath("/v1/api/x?a=1#frag"));
        Assert.Equal("/v1/api/a/b", RequestSigner.DecodePath("/v1/api/a%2Fb"));
    }

    [Fact]
    public void DeviceProof_MatchesChallengeResponse()
    {
        string proof = RequestSigner.DeviceProof(Secret, "ws:integ-1", "challenge-abc");
        Assert.True(RequestSigner.ProofMatches(Secret, "ws:integ-1", "challenge-abc", proof));
        Assert.False(RequestSigner.ProofMatches(Secret, "ws:integ-1", "challenge-abc", "deadbeef"));
        Assert.False(RequestSigner.ProofMatches(Secret, "ws:integ-2", "challenge-abc", proof));
        Assert.False(RequestSigner.ProofMatches(Secret, "ws:integ-1", "challenge-abc", null));
    }

    private static Dictionary<string, string> ParseQuery(Uri uri)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string query = uri.Query;
        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            result[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
        }

        return result;
    }

    [Fact]
    public void BuildWebSocketUri_SignedGet_HeaderValuesAsQueryParams()
    {
        var uri = RequestSigner.BuildWebSocketUri(
            new Uri("http://device:8081"),
            "/v1/ws/tool-integrations/integ-1/executor",
            Creds(sessionId: "sess-42"),
            "1700000000",
            "nonce-0001",
            new Dictionary<string, string> { ["challenge"] = "chal-9" });

        Assert.Equal("ws", uri.Scheme);
        Assert.Equal("/v1/ws/tool-integrations/integ-1/executor", uri.AbsolutePath);

        var query = ParseQuery(uri);
        Assert.Equal("1700000000", query["timestamp"]);
        Assert.Equal("nonce-0001", query["nonce"]);
        Assert.Equal(RequestSigner.EmptyMode, query["payload_mode"]);
        Assert.Equal(RequestSigner.EmptyBodyHash, query["body_hash"]);
        Assert.Equal(UserId, query["user_id"]);
        Assert.Equal("sess-42", query["session_id"]);
        Assert.Equal("chal-9", query["challenge"]); // appended after signing, like tool-link.mjs

        // Signature recomputed independently over the path the device verifies (URL.Path).
        string canonical = string.Join(
            '|',
            "GET",
            "/v1/ws/tool-integrations/integ-1/executor",
            "1700000000",
            "nonce-0001",
            RequestSigner.EmptyMode,
            RequestSigner.EmptyBodyHash,
            UserId);
        Assert.Equal(RequestSigner.SignHex(canonical, Secret), query["sig"]);
    }

    [Fact]
    public void BuildWebSocketUri_NoSession_OmitsSessionParam_AndUsesWssForHttps()
    {
        var uri = RequestSigner.BuildWebSocketUri(
            new Uri("https://device:8443"),
            "/v1/ws/tool-integrations/integ-1/executor",
            Creds(),
            "1700000000",
            "nonce-0001");

        Assert.Equal("wss", uri.Scheme);
        Assert.False(ParseQuery(uri).ContainsKey("session_id"));
        Assert.False(ParseQuery(uri).ContainsKey("challenge"));
    }
}
