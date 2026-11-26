using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Codie.Code27.Models;

/// <summary>
/// Exact JSON bytes for chat turns. Two rules are contract law:
/// 1. Field omission (chat-turns.mjs / STRUCTURE.md §3.1): optional fields are sent ONLY
///    when non-default — interrupt only when false, retention only when not "full",
///    tools only when not "all". Older firmware rejects unknown fields with INVALID_INPUT.
/// 2. Deterministic bytes: compact separators, raw UTF-8 (Python ensure_ascii=False shape),
///    fixed property order — a retry must resend byte-identical content (Q12).
/// </summary>
public static class ChatTurnJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    /// <summary>JSON text-turn body (POST /v1/api/data/user/chat/turns).</summary>
    public static byte[] EncodeTextTurn(ChatTurnRequest request)
    {
        if (request.Input is not TextChatInput)
        {
            throw new ArgumentException("EncodeTextTurn requires a text input", nameof(request));
        }

        return Encode(request);
    }

    /// <summary>The multipart `request` part body for image_text turns.</summary>
    public static byte[] EncodeRequestPart(ChatTurnRequest request)
    {
        if (request.Input is not ImageTextChatInput)
        {
            throw new ArgumentException("EncodeRequestPart requires an image_text input", nameof(request));
        }

        return Encode(request);
    }

    private static byte[] Encode(ChatTurnRequest request)
    {
        request.Validate();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("request_id", request.RequestId);
            writer.WriteNumber("slot", request.Slot);

            writer.WritePropertyName("input");
            writer.WriteStartObject();
            switch (request.Input)
            {
                case TextChatInput text:
                    writer.WriteString("type", "text");
                    writer.WriteString("text", text.Text.Trim());
                    break;
                case ImageTextChatInput image:
                    writer.WriteString("type", "image_text");
                    // chat-turns.mjs:45 trims; whitespace-only text is omitted, not sent.
                    string imageText = image.Text?.Trim() ?? string.Empty;
                    if (imageText.Length > 0)
                    {
                        writer.WriteString("text", imageText);
                    }

                    break;
            }

            writer.WriteEndObject();

            writer.WritePropertyName("output");
            writer.WriteStartObject();
            writer.WriteString("speech", request.Output switch
            {
                SpeechOutput.None => "none",
                SpeechOutput.Device => "device",
                SpeechOutput.Client => "client",
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            });
            writer.WriteEndObject();

            if (!request.Interrupt)
            {
                writer.WriteBoolean("interrupt", false);
            }

            if (request.Retention != TurnRetention.Full)
            {
                writer.WriteString("retention", request.Retention switch
                {
                    TurnRetention.Chat => "chat",
                    TurnRetention.None => "none",
                    _ => throw new ArgumentOutOfRangeException(nameof(request)),
                });
            }

            if (request.Tools != TurnTools.All)
            {
                writer.WriteString("tools", "none");
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
