namespace Codie.Code27.Http;

/// <summary>X-Local-Payload-Mode vocabulary (local_api.py / media_session.py).</summary>
public enum PayloadMode
{
    /// <summary>No body (GET, DELETE, cancel): body hash is sha256("").</summary>
    Empty,

    /// <summary>JSON body: body hash is SHA-256 hex of the exact serialized bytes.</summary>
    Json,

    /// <summary>Multipart body: body hash is the literal UNSIGNED-PAYLOAD (media_session.py), or the real hash in Q1 fallback mode.</summary>
    Multipart,
}

/// <summary>
/// How a multipart body is signed. Q1: the official example signs multipart bodies as
/// UNSIGNED-PAYLOAD; the chat-turn spec doesn't restate it. Both modes ship so switching
/// after device verification is one line of configuration.
/// </summary>
public enum MultipartBodyHashMode
{
    /// <summary>Body hash is the literal "UNSIGNED-PAYLOAD" (media_session.py behavior). Default.</summary>
    UnsignedPayload,

    /// <summary>Body hash is SHA-256 hex of the exact multipart bytes (fallback if the device demands a real hash).</summary>
    Sha256,
}

public static class PayloadModeExtensions
{
    public static string ToWireValue(this PayloadMode mode) => mode switch
    {
        PayloadMode.Empty => RequestSigningStrings.Empty,
        PayloadMode.Json => RequestSigningStrings.Json,
        PayloadMode.Multipart => RequestSigningStrings.Multipart,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
}

internal static class RequestSigningStrings
{
    public const string Empty = "empty";
    public const string Json = "json";
    public const string Multipart = "multipart";
}
