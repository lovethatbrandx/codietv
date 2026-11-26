namespace Codie.Code27;

/// <summary>Credential lifetime granted by the device at pairing (STRUCTURE.md §3.1 / F11).</summary>
public enum AuthScope
{
    /// <summary>Temporary pairing session; expires (see <see cref="Code27Credentials.LocalSessionExpiresAtMs"/>).</summary>
    Session,

    /// <summary>Persistent credential. Default for headless servers (Q7: nobody re-enters a code every 12 h).</summary>
    Permanent,
}

public static class AuthScopeExtensions
{
    public static string ToWireValue(this AuthScope scope) => scope == AuthScope.Session ? "session" : "permanent";

    public static AuthScope ParseAuthScope(string? value) => value switch
    {
        "session" => AuthScope.Session,
        "permanent" => AuthScope.Permanent,
        _ => throw new ArgumentException($"auth_scope must be session or permanent, got '{value}'.", nameof(value)),
    };
}
